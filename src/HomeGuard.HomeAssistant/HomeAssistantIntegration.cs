using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using HomeGuard.Core;

namespace HomeGuard.HomeAssistant;

/// <summary>Home Assistant'ın resmî WebSocket API'si: durumlar anlık gelir, komutlar servis çağrısıdır ve yanıtı beklenir.</summary>
public sealed class HomeAssistantIntegration(IntegrationRecord record, ISecretVault vault, IAppLog log) : SmartIntegrationBase(record), ISnapshotSource
{
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly ConcurrentDictionary<string, JsonElement> _states = new();
    private readonly SemaphoreSlim _write = new(1, 1);
    private ClientWebSocket? _socket; private CancellationTokenSource? _stop; private int _id;
    public string? Version { get; private set; }
    public override bool PushesState => true;

    private IntegrationConfig Config => IntegrationConfig.Of(Record);
    private string Token => vault.Get(Record.SecretKey("token")) ?? throw new IntegrationException(L.T("Erişim belirteci kayıtlı değil."), LinkState.NotConfigured);

    protected override async Task OpenAsync(CancellationToken ct)
    {
        await CloseAsync();
        var baseUri = Net.BaseUri(Config["url"]); var token = Token;
        CertificateNotTrustedException? untrusted = null;
        var ws = new ClientWebSocket(); ws.Options.Proxy = null; ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
        var validate = Net.Validator(Config.Fingerprint);
        ws.Options.RemoteCertificateValidationCallback = (s, c, ch, e) => { try { return validate(s, c, ch, e); } catch (CertificateNotTrustedException x) { untrusted = new(baseUri.Host, x.Subject, x.Fingerprint, x.Reason); return false; } };
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct); limit.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            await ws.ConnectAsync(new UriBuilder(new Uri(baseUri, "api/websocket")) { Scheme = baseUri.Scheme == "https" ? "wss" : "ws" }.Uri, limit.Token);
            var hello = await ReceiveAsync(ws, limit.Token);
            if (hello?.Get("type").Str() != "auth_required") throw new IntegrationException(L.T("Bu adreste Home Assistant yanıt vermiyor."));
            Version = hello?.Get("ha_version").Str();
            await SendRawAsync(ws, new { type = "auth", access_token = token }, limit.Token);
            var answer = await ReceiveAsync(ws, limit.Token);
            if (answer?.Get("type").Str() != "auth_ok") throw new IntegrationException(L.T("Home Assistant erişim belirtecini kabul etmedi. Belirteç yanlış ya da silinmiş olabilir."), LinkState.AuthenticationFailed);
        }
        catch (Exception e) { ws.Dispose(); if (untrusted is not null) throw untrusted; if (e is WebSocketException { InnerException: null } && !ct.IsCancellationRequested) throw new IntegrationException(L.T("Bu adreste Home Assistant yanıt vermiyor."), LinkState.Disconnected, e); throw; }
        _socket = ws; _stop = new();
        _ = Task.Run(() => PumpAsync(ws, _stop.Token));
        await CallAsync(new() { ["type"] = "subscribe_events", ["event_type"] = "state_changed" }, limit.Token);
        await LoadStatesAsync(limit.Token);
    }

    private async Task LoadStatesAsync(CancellationToken ct)
    {
        var all = await CallAsync(new() { ["type"] = "get_states" }, ct); var seen = new HashSet<string>();
        foreach (var s in ((JsonElement?)all).Items()) if (s.Get("entity_id").Str() is { } id) { _states[id] = s; seen.Add(id); }
        foreach (var gone in _states.Keys.Except(seen).ToList()) _states.TryRemove(gone, out _);
    }

    private async Task PumpAsync(ClientWebSocket ws, CancellationToken ct)
    {
        string? reason = null;
        try
        {
            while (await ReceiveAsync(ws, ct) is { } m)
                switch (m.Get("type").Str())
                {
                    case "result" when m.Get("id")?.GetInt32() is { } id && _pending.TryRemove(id, out var waiting):
                        if (m.Get("success").Flag() == true) waiting.TrySetResult(m.Get("result") ?? default);
                        else waiting.TrySetException(new IntegrationException(L.T("Home Assistant komutu reddetti: {0}", m.Path("error.message").Str() ?? m.Path("error.code").Str() ?? "?"), LinkState.Connected));
                        break;
                    case "pong" when m.Get("id")?.GetInt32() is { } id && _pending.TryRemove(id, out var ping): ping.TrySetResult(default); break;
                    case "event" when m.Path("event.data") is { } data && data.Get("entity_id").Str() is { } entity:
                        if (data.Get("new_state") is { } state) { _states[entity] = state; Push(entity, HaMapper.State(state)); } else { _states.TryRemove(entity, out _); Push(entity, EntityState.Unavailable(L.T("Home Assistant'tan kaldırıldı"))); }
                        break;
                }
        }
        catch (OperationCanceledException) { return; }
        catch (Exception e) when (e is WebSocketException or IOException or ObjectDisposedException or JsonException) { reason = e.Message; }
        if (ct.IsCancellationRequested) return;
        foreach (var p in _pending) if (_pending.TryRemove(p.Key, out var t)) t.TrySetException(new IntegrationException(L.T("Home Assistant bağlantısı koptu.")));
        log.Warn($"Home Assistant bağlantısı koptu: {reason}");
        SetState(LinkState.Disconnected, L.T("Home Assistant bağlantısı koptu."));
    }

    private static async Task<JsonElement?> ReceiveAsync(ClientWebSocket ws, CancellationToken ct)
    {
        var buffer = new byte[32 * 1024]; using var ms = new MemoryStream(); WebSocketReceiveResult r;
        do { r = await ws.ReceiveAsync(buffer, ct); if (r.MessageType == WebSocketMessageType.Close) return null; ms.Write(buffer, 0, r.Count); if (ms.Length > 64_000_000) throw new IOException("message too large"); } while (!r.EndOfMessage);
        using var doc = JsonDocument.Parse(ms.GetBuffer().AsMemory(0, (int)ms.Length));
        return doc.RootElement.Clone();
    }
    private async Task SendRawAsync(ClientWebSocket ws, object message, CancellationToken ct) { await _write.WaitAsync(ct); try { await ws.SendAsync(JsonSerializer.SerializeToUtf8Bytes(message), WebSocketMessageType.Text, true, ct); } finally { _write.Release(); } }

    private async Task<JsonElement> CallAsync(Dictionary<string, object?> message, CancellationToken ct)
    {
        if (_socket is not { State: WebSocketState.Open } ws) throw new IntegrationException(L.T("Home Assistant'a bağlı değil."));
        var id = Interlocked.Increment(ref _id); var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously); _pending[id] = tcs; message["id"] = id;
        try { await SendRawAsync(ws, message, ct); return await tcs.Task.WaitAsync(TimeSpan.FromSeconds(10), ct); }
        catch (TimeoutException) { throw new IntegrationException(L.T("Home Assistant zamanında yanıt vermedi."), LinkState.Connected); }
        finally { _pending.TryRemove(id, out _); }
    }

    public override async Task<IReadOnlyList<RemoteEntity>> ListAsync(CancellationToken ct)
    {
        await LoadStatesAsync(ct);
        var areas = new Dictionary<string, string>(); var devices = new Dictionary<string, JsonElement>(); var entries = new Dictionary<string, JsonElement>();
        try // registries need an administrator token; without them names and rooms are simply less detailed
        {
            foreach (var a in ((JsonElement?)await CallAsync(new() { ["type"] = "config/area_registry/list" }, ct)).Items()) areas[a.Get("area_id").Str() ?? ""] = a.Get("name").Str() ?? "";
            foreach (var d in ((JsonElement?)await CallAsync(new() { ["type"] = "config/device_registry/list" }, ct)).Items()) devices[d.Get("id").Str() ?? ""] = d;
            foreach (var e in ((JsonElement?)await CallAsync(new() { ["type"] = "config/entity_registry/list" }, ct)).Items()) entries[e.Get("entity_id").Str() ?? ""] = e;
        }
        catch (IntegrationException e) { log.Warn("Home Assistant kayıt defterleri okunamadı", e); }
        var list = new List<RemoteEntity>();
        foreach (var (id, state) in _states)
        {
            if (HaMapper.Describe(id, state) is not { } m) continue;
            entries.TryGetValue(id, out var entry); JsonElement? device = entry.Get("device_id").Str() is { } di && devices.TryGetValue(di, out var dv) ? dv : null;
            var area = entry.Get("area_id").Str() ?? device?.Get("area_id").Str();
            var mac = (device?.Get("connections")).Items().Where(c => c.ValueKind == JsonValueKind.Array && c.GetArrayLength() == 2 && c[0].GetString() == "mac").Select(c => c[1].GetString()).FirstOrDefault();
            var hidden = entry.Get("hidden_by") is not null || entry.Get("entity_category") is not null;
            list.Add(new RemoteEntity(id, state.Path("attributes.friendly_name").Str() ?? id, m.Kind, m.Capabilities, HaMapper.State(state)) { Area = area is not null && areas.TryGetValue(area, out var name) ? name : null, Mac = mac, Model = device?.Get("model").Str(), Vendor = device?.Get("manufacturer").Str(), Suggested = m.Suggested && !hidden });
        }
        return [.. list.OrderBy(e => e.Kind).ThenBy(e => e.Name)];
    }

    public override Task<EntityState?> ReadAsync(string externalId, CancellationToken ct) => Task.FromResult(_states.TryGetValue(externalId, out var s) ? HaMapper.State(s) : null);

    public override async Task SendAsync(string externalId, DeviceCommand command, CancellationToken ct)
    {
        var (domain, service, data) = HaMapper.Service(externalId, command, _states.TryGetValue(externalId, out var s) ? HaMapper.State(s) : null);
        await CallAsync(new() { ["type"] = "call_service", ["domain"] = domain, ["service"] = service, ["service_data"] = data, ["target"] = new { entity_id = externalId } }, ct);
    }

    public async Task<byte[]?> SnapshotAsync(string externalId, CancellationToken ct)
    {
        using var http = Net.Http(Config["url"], Config.Fingerprint); http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        using var r = await http.GetAsync($"api/camera_proxy/{externalId}", ct);
        return r.IsSuccessStatusCode ? await r.Content.ReadAsByteArrayAsync(ct) : null;
    }

    /// <summary>Kullanıcının otomasyonda tanımladığı servis çağrısı ("light.turn_on" + JSON veri).</summary>
    public async Task CallServiceAsync(string service, string json, CancellationToken ct)
    {
        var p = service.Split('.'); if (p.Length != 2 || p.Any(x => x.Length == 0)) throw new IntegrationException(L.T("Servis adı “alan.servis” biçiminde olmalı; örneğin light.turn_on."), LinkState.Connected);
        JsonElement data; try { data = JsonSerializer.Deserialize<JsonElement>(json.Trim().Length == 0 ? "{}" : json); } catch (JsonException e) { throw new IntegrationException(L.T("Servis verisi geçerli bir JSON değil."), LinkState.Connected, e); }
        await CallAsync(new() { ["type"] = "call_service", ["domain"] = p[0], ["service"] = p[1], ["service_data"] = data }, ct);
    }

    /// <summary>Kopuk bir TCP bağlantısını erken fark etmek için.</summary>
    public async Task PingAsync(CancellationToken ct) => await CallAsync(new() { ["type"] = "ping" }, ct);

    private async Task CloseAsync()
    {
        var ws = _socket; _socket = null;
        if (_stop is not null) await _stop.CancelAsync();
        if (ws is null) return;
        if (ws.State == WebSocketState.Open) try { using var limit = new CancellationTokenSource(1000); await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, limit.Token); } catch (Exception e) when (e is WebSocketException or OperationCanceledException or IOException) { }
        ws.Dispose();
    }
    public override async ValueTask DisposeAsync() { await CloseAsync(); await base.DisposeAsync(); }
}

/// <summary>Home Assistant durum sözlüğü ile HomeGuard modeli arasındaki çeviri.</summary>
public static class HaMapper
{
    private static readonly HashSet<string> UsefulSensors = ["temperature", "humidity", "power", "energy", "illuminance", "pm25", "carbon_dioxide", "moisture", "pressure"];
    private static readonly HashSet<string> UsefulBinary = ["motion", "occupancy", "door", "window", "opening", "garage_door", "moisture", "smoke", "gas", "presence", "vibration"];

    public static (DeviceKind Kind, Capability Capabilities, bool Suggested)? Describe(string id, JsonElement s)
    {
        var domain = id.Split('.')[0]; var attr = s.Get("attributes") ?? default; var features = (int)(attr.Get("supported_features").Num() ?? 0); var deviceClass = attr.Get("device_class").Str();
        switch (domain)
        {
            case "light":
                {
                    var modes = attr.Get("supported_color_modes").Items().Select(m => m.GetString()).ToHashSet(); var c = Capability.OnOff;
                    if (modes.Any(m => m is not (null or "onoff" or "unknown"))) c |= Capability.Brightness;
                    if (modes.Overlaps(["hs", "rgb", "rgbw", "rgbww", "xy"])) c |= Capability.Color;
                    if (modes.Contains("color_temp")) c |= Capability.ColorTemperature;
                    return (DeviceKind.Light, c, true);
                }
            case "switch" or "input_boolean": return (deviceClass == "outlet" ? DeviceKind.Plug : DeviceKind.Switch, Capability.OnOff, true);
            case "sensor": return (DeviceKind.Sensor, Capability.ReadValue | (deviceClass is "power" or "energy" ? Capability.Energy : 0), deviceClass is not null && UsefulSensors.Contains(deviceClass));
            case "binary_sensor": return (DeviceKind.BinarySensor, Capability.ReadBinary, deviceClass is not null && UsefulBinary.Contains(deviceClass));
            case "climate": return (DeviceKind.Climate, Capability.TargetTemperature | Capability.Mode | Capability.ReadValue, true);
            case "cover": return (DeviceKind.Cover, Capability.OpenClose | ((features & 4) != 0 ? Capability.Position : 0), true);
            case "fan": return (DeviceKind.Fan, Capability.OnOff | ((features & 1) != 0 ? Capability.FanSpeed : 0), true);
            case "media_player": return (deviceClass == "tv" ? DeviceKind.Tv : DeviceKind.MediaPlayer, ((features & (128 | 256)) != 0 ? Capability.OnOff : 0) | ((features & (1 | 16384)) != 0 ? Capability.MediaPlayback : 0) | ((features & 4) != 0 ? Capability.Volume : 0), true);
            case "lock": return (DeviceKind.Lock, Capability.Lock, true);
            case "camera": return (DeviceKind.Camera, Capability.Snapshot, true);
            default: return null;
        }
    }

    public static EntityState State(JsonElement s)
    {
        var id = s.Get("entity_id").Str() ?? ""; var domain = id.Split('.')[0]; var raw = s.Get("state").Str() ?? "unknown"; var a = s.Get("attributes") ?? default;
        var at = s.Get("last_updated").Str() is { } t && DateTime.TryParse(t, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var d) ? d : DateTime.UtcNow;
        var state = new EntityState { Raw = raw, At = at, Available = raw is not "unavailable", Unit = a.Get("unit_of_measurement").Str(), Battery = a.Get("battery_level").Num() };
        if (raw is "unavailable" or "unknown") return state;
        switch (domain)
        {
            case "light":
                var rgb = a.Get("rgb_color").Items().Select(x => x.GetDouble()).ToArray();
                return state with { On = raw == "on", Brightness = a.Get("brightness").Num() is { } b ? Math.Round(b / 2.55) : null, Color = rgb.Length == 3 ? Colors.Hex(rgb[0], rgb[1], rgb[2]) : null, ColorTemperature = a.Get("color_temp_kelvin").Num() };
            case "switch" or "input_boolean" or "binary_sensor": return state with { On = raw == "on" };
            case "fan": return state with { On = raw == "on", FanSpeed = a.Get("percentage").Num() };
            case "sensor":
                var v = double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : (double?)null; var cls = a.Get("device_class").Str();
                return state with { Value = v, CurrentTemperature = cls == "temperature" ? v : null, Humidity = cls == "humidity" ? v : null, PowerWatts = cls == "power" ? state.Unit == "kW" ? v * 1000 : v : null, EnergyKwh = cls == "energy" ? state.Unit == "Wh" ? v / 1000 : v : null };
            case "climate": return state with { Mode = raw, On = raw != "off", TargetTemperature = a.Get("temperature").Num(), CurrentTemperature = a.Get("current_temperature").Num(), Humidity = a.Get("current_humidity").Num(), Unit = "°C" };
            case "cover": return state with { On = raw is "open" or "opening", Position = a.Get("current_position").Num() ?? (raw == "open" ? 100 : raw == "closed" ? 0 : null), Mode = raw };
            case "media_player": return state with { On = raw is not ("off" or "standby"), Mode = raw, Volume = a.Get("volume_level").Num() is { } vol ? Math.Round(vol * 100) : null };
            case "lock": return state with { On = raw == "locked", Mode = raw };
            default: return state;
        }
    }

    public static (string Domain, string Service, Dictionary<string, object> Data) Service(string id, DeviceCommand c, EntityState? current)
    {
        var domain = id.Split('.')[0]; var n = c.Number ?? 0;
        return c.Kind switch
        {
            CommandKind.TurnOn => (domain, "turn_on", []), CommandKind.TurnOff => (domain, "turn_off", []), CommandKind.Toggle => (domain, "toggle", []),
            CommandKind.SetBrightness => n <= 0 ? ("light", "turn_off", []) : ("light", "turn_on", new() { ["brightness_pct"] = (int)Math.Round(n) }),
            CommandKind.SetColor => ("light", "turn_on", new() { ["rgb_color"] = Colors.Parse(c.Text!) is var (r, g, b) ? new[] { r, g, b } : [] }),
            CommandKind.SetColorTemperature => ("light", "turn_on", new() { ["color_temp_kelvin"] = (int)n }),
            CommandKind.SetTemperature => ("climate", "set_temperature", new() { ["temperature"] = n }), CommandKind.SetMode => ("climate", "set_hvac_mode", new() { ["hvac_mode"] = c.Text ?? "off" }),
            CommandKind.Open => ("cover", "open_cover", []), CommandKind.Close => ("cover", "close_cover", []), CommandKind.Stop => ("cover", "stop_cover", []), CommandKind.SetPosition => ("cover", "set_cover_position", new() { ["position"] = (int)n }),
            CommandKind.SetFanSpeed => ("fan", "set_percentage", new() { ["percentage"] = (int)n }), CommandKind.Lock => ("lock", "lock", []), CommandKind.Unlock => ("lock", "unlock", []),
            CommandKind.Play => ("media_player", "media_play", []), CommandKind.Pause => ("media_player", "media_pause", []), CommandKind.SetVolume => ("media_player", "volume_set", new() { ["volume_level"] = n / 100 }),
            _ => throw new IntegrationException(L.T("Bu komut desteklenmiyor."), LinkState.Connected)
        };
    }
}
