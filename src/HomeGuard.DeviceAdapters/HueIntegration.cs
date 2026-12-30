using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json;
using HomeGuard.Core;

namespace HomeGuard.DeviceAdapters;

/// <summary>Philips Hue Bridge yerel CLIP v2 API'si. Uygulama anahtarı köprü düğmesine basılarak alınır.</summary>
public sealed class HueIntegration(IntegrationRecord record, ISecretVault vault, IAppLog log) : SmartIntegrationBase(record)
{
    private HttpClient? _http; private CancellationTokenSource? _stream; private readonly ConcurrentDictionary<string, JsonElement> _lights = new();
    private IntegrationConfig Config => IntegrationConfig.Of(Record);
    public override bool PushesState => false; // the event stream only speeds updates up; polling stays the source of truth

    /// <summary>Köprü düğmesine basıldıktan sonra uygulama anahtarı ister ve kasaya yazar.</summary>
    public static async Task<string> PairAsync(string url, string? fingerprint, CancellationToken ct)
    {
        using var http = Net.Http(url, fingerprint);
        try
        {
            using var r = await http.PostAsJsonAsync("api", new { devicetype = "homeguard#windows", generateclientkey = true }, ct); await r.EnsureOkAsync(ct);
            var answer = await r.Content.ReadFromJsonAsync<JsonElement>(ct); var first = ((JsonElement?)answer).Items().FirstOrDefault();
            if (first.Path("success.username").Str() is { } key) return key;
            throw new IntegrationException(first.Path("error.type").Num() == 101 ? L.T("Köprünün üzerindeki yuvarlak düğmeye basın ve 30 saniye içinde yeniden deneyin.") : L.T("Köprü eşleştirmeyi reddetti: {0}", first.Path("error.description").Str() ?? "?"), LinkState.AuthenticationFailed);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested) { throw Net.Explain(e); }
    }

    protected override async Task OpenAsync(CancellationToken ct)
    {
        await StopStreamAsync(); _http?.Dispose();
        var key = vault.Get(Record.SecretKey("appkey")) ?? throw new IntegrationException(L.T("Köprüyle henüz eşleştirilmedi. Köprü düğmesine basıp eşleştirin."), LinkState.NotConfigured);
        _http = Net.Http(Config["url"], Config.Fingerprint); _http.DefaultRequestHeaders.Add("hue-application-key", key);
        await GetAsync("bridge", ct);
        _stream = new(); var token = _stream.Token; _ = Task.Run(() => ListenAsync(key, token), CancellationToken.None);
    }

    private async Task<List<JsonElement>> GetAsync(string resource, CancellationToken ct)
    {
        var http = _http ?? throw new IntegrationException(L.T("Bağlı değil."));
        try
        {
            using var r = await http.GetAsync($"clip/v2/resource/{resource}", ct);
            if (r.StatusCode is System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.Unauthorized) throw new IntegrationException(L.T("Köprü uygulama anahtarını kabul etmedi; yeniden eşleştirin."), LinkState.AuthenticationFailed);
            await r.EnsureOkAsync(ct);
            return [.. (await r.Content.ReadFromJsonAsync<JsonElement>(ct)).Get("data").Items().Select(e => e.Clone())];
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested) { throw Net.Explain(e); }
    }

    public override async Task<IReadOnlyList<RemoteEntity>> ListAsync(CancellationToken ct)
    {
        var lights = await GetAsync("light", ct); var devices = (await GetAsync("device", ct)).ToDictionary(d => d.Get("id").Str() ?? ""); var links = (await GetAsync("zigbee_connectivity", ct)).GroupBy(z => z.Path("owner.rid").Str() ?? "").ToDictionary(g => g.Key, g => g.First().Get("status").Str());
        var rooms = new Dictionary<string, string>(); foreach (var room in await GetAsync("room", ct)) foreach (var child in room.Get("children").Items()) rooms[child.Get("rid").Str() ?? ""] = room.Path("metadata.name").Str() ?? "";
        var list = new List<RemoteEntity>();
        foreach (var l in lights)
        {
            var id = l.Get("id").Str()!; _lights[id] = l; var owner = l.Path("owner.rid").Str() ?? ""; devices.TryGetValue(owner, out var device);
            var c = Capability.OnOff | (l.Get("dimming") is null ? 0 : Capability.Brightness) | (l.Get("color") is null ? 0 : Capability.Color) | (l.Get("color_temperature") is null ? 0 : Capability.ColorTemperature);
            var plug = (device.Path("product_data.product_name").Str() ?? "").Contains("plug", StringComparison.OrdinalIgnoreCase);
            list.Add(new($"light/{id}", l.Path("metadata.name").Str() ?? device.Path("metadata.name").Str() ?? "Hue", plug ? DeviceKind.Plug : DeviceKind.Light, c, LightState(l, links.GetValueOrDefault(owner) is null or "connected")) { Area = rooms.GetValueOrDefault(owner), Model = device.Path("product_data.product_name").Str(), Vendor = "Philips Hue" });
        }
        foreach (var (type, kind, cap) in new[] { ("motion", DeviceKind.BinarySensor, Capability.ReadBinary), ("temperature", DeviceKind.Sensor, Capability.ReadValue) })
            foreach (var s in await GetAsync(type, ct))
            {
                var owner = s.Path("owner.rid").Str() ?? ""; devices.TryGetValue(owner, out var device);
                var state = type == "motion" ? new EntityState { On = s.Path("motion.motion_report.motion").Flag() ?? s.Path("motion.motion").Flag(), Raw = "motion" } : new EntityState { Value = s.Path("temperature.temperature_report.temperature").Num() ?? s.Path("temperature.temperature").Num(), CurrentTemperature = s.Path("temperature.temperature").Num(), Unit = "°C" };
                list.Add(new($"{type}/{s.Get("id").Str()}", $"{device.Path("metadata.name").Str() ?? "Hue"} · {(type == "motion" ? L.T("hareket") : L.T("sıcaklık"))}", kind, cap, state with { Available = links.GetValueOrDefault(owner) is null or "connected" }) { Area = rooms.GetValueOrDefault(owner), Model = device.Path("product_data.product_name").Str(), Vendor = "Philips Hue" });
            }
        return list;
    }

    private static EntityState LightState(JsonElement l, bool reachable)
    {
        var mirek = l.Path("color_temperature.mirek").Num();
        return new() { Available = reachable, On = l.Path("on.on").Flag(), Brightness = l.Path("dimming.brightness").Num() is { } b ? Math.Round(b) : null, Color = mirek is null && l.Path("color.xy.x").Num() is { } x && l.Path("color.xy.y").Num() is { } y ? Colors.FromXy(x, y) : null, ColorTemperature = mirek is > 0 ? Math.Round(1e6 / mirek.Value) : null };
    }

    public override async Task<EntityState?> ReadAsync(string externalId, CancellationToken ct)
    {
        if (!externalId.StartsWith("light/")) return await base.ReadAsync(externalId, ct);
        var l = (await GetAsync(externalId, ct)).FirstOrDefault(); return l.ValueKind == JsonValueKind.Undefined ? null : LightState(l, true);
    }

    public override async Task SendAsync(string externalId, DeviceCommand c, CancellationToken ct)
    {
        if (!externalId.StartsWith("light/")) throw new IntegrationException(L.T("Bu cihaz yalnızca okunabilir."), LinkState.Connected);
        var (x, y) = c.Kind == CommandKind.SetColor ? Colors.ToXy(c.Text!) : default;
        object body = c.Kind switch
        {
            CommandKind.TurnOn => new { on = new { on = true } }, CommandKind.TurnOff => new { on = new { on = false } }, CommandKind.Toggle => new { on = new { on = (await ReadAsync(externalId, ct))?.On != true } },
            CommandKind.SetBrightness => c.Number <= 0 ? new { on = new { on = false } } : new { on = new { on = true }, dimming = new { brightness = c.Number } },
            CommandKind.SetColor => new { on = new { on = true }, color = new { xy = new { x, y } } }, CommandKind.SetColorTemperature => new { on = new { on = true }, color_temperature = new { mirek = (int)Math.Clamp(1e6 / c.Number!.Value, 153, 500) } },
            _ => throw new IntegrationException(L.T("Bu komut desteklenmiyor."), LinkState.Connected)
        };
        try
        {
            using var r = await _http!.PutAsJsonAsync($"clip/v2/resource/{externalId}", body, ct); await r.EnsureOkAsync(ct);
            var error = (await r.Content.ReadFromJsonAsync<JsonElement>(ct)).Get("errors").Items().FirstOrDefault().Get("description").Str();
            if (error is not null) throw new IntegrationException(L.T("Köprü komutu reddetti: {0}", error), LinkState.Connected);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested) { throw Net.Explain(e); }
    }

    private async Task ListenAsync(string key, CancellationToken ct)
    {
        try
        {
            using var http = Net.Http(Config["url"], Config.Fingerprint, timeout: Timeout.InfiniteTimeSpan); using var request = new HttpRequestMessage(HttpMethod.Get, "eventstream/clip/v2"); request.Headers.Add("hue-application-key", key); request.Headers.Accept.ParseAdd("text/event-stream");
            using var r = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct); if (!r.IsSuccessStatusCode) return;
            using var reader = new StreamReader(await r.Content.ReadAsStreamAsync(ct));
            while (await reader.ReadLineAsync(ct) is { } line)
                if (line.StartsWith("data:")) { using var doc = JsonDocument.Parse(line[5..]); foreach (var e in doc.RootElement.EnumerateArray()) foreach (var d in e.Get("data").Items()) if (d.Get("type").Str() == "light" && d.Get("id").Str() is { } id && await ReadAsync($"light/{id}", ct) is { } s) Push($"light/{id}", s); }
        }
        catch (Exception e) when (e is OperationCanceledException or HttpRequestException or IOException or JsonException or IntegrationException) { if (!ct.IsCancellationRequested) log.Warn("Hue olay akışı kapandı; durumlar düzenli sorgulanacak", e); }
    }
    private async Task StopStreamAsync() { if (_stream is null) return; await _stream.CancelAsync(); _stream.Dispose(); _stream = null; }
    public override async ValueTask DisposeAsync() { await StopStreamAsync(); _http?.Dispose(); _http = null; await base.DisposeAsync(); }
}
