using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using HomeGuard.Core;

namespace HomeGuard.DeviceAdapters;

/// <summary>Shelly yerel API'si. Nesil /shelly yanıtından anlaşılır: Gen1 REST, Gen2 ve sonrası RPC kullanır.</summary>
public sealed class ShellyIntegration(IntegrationRecord record, ISecretVault vault) : SmartIntegrationBase(record)
{
    private HttpClient? _http; private int _generation; private string? _model, _mac, _name; private JsonElement _config;
    private IntegrationConfig Config => IntegrationConfig.Of(Record);
    private HttpClient Http => _http ?? throw new IntegrationException(L.T("Bağlı değil."));

    protected override async Task OpenAsync(CancellationToken ct)
    {
        _http?.Dispose(); var password = vault.Get(Record.SecretKey("password")); var uri = Net.BaseUri(Config["url"]);
        using (var probe = Net.Http(Config["url"], Config.Fingerprint))
        {
            var info = await probe.GetFromJsonAsync<JsonElement>("shelly", ct);
            _generation = (int)(info.Get("gen").Num() ?? 1); _mac = info.Get("mac").Str(); _model = info.Get("app").Str() ?? info.Get("type").Str() ?? info.Get("model").Str(); _name = info.Get("name").Str();
            if (_model is null || _mac is null) throw new IntegrationException(L.T("Bu adresteki cihaz bir Shelly gibi yanıt vermiyor."));
        }
        var credentials = password is null ? null : new CredentialCache { { uri, "Digest", new NetworkCredential("admin", password) } };
        _http = Net.Http(Config["url"], Config.Fingerprint, _generation >= 2 ? credentials : null);
        if (_generation < 2 && password is not null) _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"admin:{password}")));
        _config = await GetAsync(_generation >= 2 ? "rpc/Shelly.GetConfig" : "settings", ct);
        if (_generation < 2) _name = _config.Get("name").Str() ?? _name;
    }

    private async Task<JsonElement> GetAsync(string path, CancellationToken ct)
    {
        try { using var r = await Http.GetAsync(path, ct); await r.EnsureOkAsync(ct); return await r.Content.ReadFromJsonAsync<JsonElement>(ct); }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested) { var x = Net.Explain(e); if (x.State == LinkState.Disconnected && State == LinkState.Connected) SetState(LinkState.Disconnected, x.Message); throw x; }
    }

    public override async Task<IReadOnlyList<RemoteEntity>> ListAsync(CancellationToken ct)
    {
        var list = new List<RemoteEntity>(); var title = _name ?? $"Shelly {_model}";
        var status = await GetAsync(_generation >= 2 ? "rpc/Shelly.GetStatus" : "status", ct);
        void Add(string id, string? name, string suffix, DeviceKind kind, Capability caps, EntityState state) => list.Add(new(id, name ?? (suffix.Length > 0 ? $"{title} {suffix}" : title), kind, caps, state) { Mac = _mac, Ip = Net.BaseUri(Config["url"]).Host, Model = $"Shelly {_model}", Vendor = "Shelly" });
        if (_generation >= 2)
        {
            var switches = status.EnumerateObject().Count(p => p.Name.StartsWith("switch:"));
            foreach (var p in status.EnumerateObject())
            {
                var kind = p.Name.Split(':')[0]; var index = p.Name.Contains(':') ? p.Name.Split(':')[1] : ""; var s = p.Value; var name = _config.Get(p.Name)?.Get("name").Str(); var number = switches > 1 ? (int.Parse(index) + 1).ToString() : "";
                switch (kind)
                {
                    case "switch": Add(p.Name, name, number, (_model ?? "").Contains("Plug", StringComparison.OrdinalIgnoreCase) ? DeviceKind.Plug : DeviceKind.Switch, Capability.OnOff | (s.Get("apower") is null ? 0 : Capability.Energy), Gen2(kind, s)); break;
                    case "light" or "cct" or "rgb" or "rgbw": Add(p.Name, name, "", DeviceKind.Light, Capability.OnOff | Capability.Brightness | (kind is "rgb" or "rgbw" ? Capability.Color : 0) | (kind == "cct" ? Capability.ColorTemperature : 0), Gen2(kind, s)); break;
                    case "cover": Add(p.Name, name, "", DeviceKind.Cover, Capability.OpenClose | (s.Get("pos_control").Flag() == true ? Capability.Position : 0), Gen2(kind, s)); break;
                    case "temperature": Add(p.Name, name, L.T("sıcaklık"), DeviceKind.Sensor, Capability.ReadValue, Gen2(kind, s)); break;
                    case "humidity": Add(p.Name, name, L.T("nem"), DeviceKind.Sensor, Capability.ReadValue, Gen2(kind, s)); break;
                    case "input" when s.Get("state").Flag() is not null: Add(p.Name, name, L.T("giriş {0}", index), DeviceKind.BinarySensor, Capability.ReadBinary, Gen2(kind, s)); break;
                }
            }
            return list;
        }
        var meters = status.Get("meters").Items().ToList(); var i = 0; var relays = status.Get("relays").Items().ToList(); var roller = _config.Get("mode").Str() == "roller";
        if (!roller) foreach (var r in relays) { var n = i++; Add($"relay/{n}", _config.Get("relays").Items().ElementAtOrDefault(n).Get("name").Str(), relays.Count > 1 ? $"{n + 1}" : "", (_model ?? "").StartsWith("SHPLG") ? DeviceKind.Plug : DeviceKind.Switch, Capability.OnOff | (meters.Count > n ? Capability.Energy : 0), Gen1Relay(r, meters.ElementAtOrDefault(n))); }
        i = 0; foreach (var l in status.Get("lights").Items()) { var n = i++; Add($"light/{n}", null, "", DeviceKind.Light, Capability.OnOff | Capability.Brightness | (l.Get("red") is null ? 0 : Capability.Color), Gen1Light(l)); }
        i = 0; if (roller) foreach (var r in status.Get("rollers").Items()) { var n = i++; Add($"roller/{n}", null, "", DeviceKind.Cover, Capability.OpenClose | (r.Get("positioning").Flag() == true ? Capability.Position : 0), Gen1Roller(r)); }
        if (status.Path("tmp.tC").Num() is { } t && status.Get("hum") is not null) Add("tmp", null, L.T("sıcaklık"), DeviceKind.Sensor, Capability.ReadValue, new() { Value = t, CurrentTemperature = t, Unit = "°C", Battery = status.Path("bat.value").Num() });
        if (status.Path("hum.value").Num() is { } h) Add("hum", null, L.T("nem"), DeviceKind.Sensor, Capability.ReadValue, new() { Value = h, Humidity = h, Unit = "%", Battery = status.Path("bat.value").Num() });
        return list;
    }

    private static EntityState Gen2(string kind, JsonElement s) => kind switch
    {
        "switch" => new() { On = s.Get("output").Flag(), PowerWatts = s.Get("apower").Num(), EnergyKwh = s.Path("aenergy.total").Num() / 1000 },
        "light" or "cct" or "rgb" or "rgbw" => new() { On = s.Get("output").Flag(), Brightness = s.Get("brightness").Num(), ColorTemperature = s.Get("ct").Num(), Color = s.Get("rgb").Items().Select(x => x.GetDouble()).ToArray() is { Length: 3 } c ? Colors.Hex(c[0], c[1], c[2]) : null, PowerWatts = s.Get("apower").Num() },
        "cover" => new() { Position = s.Get("current_pos").Num(), Mode = s.Get("state").Str(), On = s.Get("state").Str() is "open" or "opening" || s.Get("current_pos").Num() > 0, PowerWatts = s.Get("apower").Num() },
        "temperature" => new() { Value = s.Get("tC").Num(), CurrentTemperature = s.Get("tC").Num(), Unit = "°C" }, "humidity" => new() { Value = s.Get("rh").Num(), Humidity = s.Get("rh").Num(), Unit = "%" },
        _ => new() { On = s.Get("state").Flag() }
    };
    private static EntityState Gen1Relay(JsonElement r, JsonElement meter) => new() { On = r.Get("ison").Flag(), PowerWatts = meter.Get("power").Num(), EnergyKwh = meter.Get("total").Num() / 60000 }; // Gen1 counts watt-minutes
    private static EntityState Gen1Light(JsonElement l) => new() { On = l.Get("ison").Flag(), Brightness = l.Get("brightness").Num() ?? l.Get("gain").Num(), Color = l.Get("red").Num() is { } r ? Colors.Hex(r, l.Get("green").Num() ?? 0, l.Get("blue").Num() ?? 0) : null };
    private static EntityState Gen1Roller(JsonElement r) => new() { Position = r.Get("current_pos").Num() is >= 0 and var p ? p : null, Mode = r.Get("state").Str(), On = r.Get("current_pos").Num() > 0 || r.Get("state").Str() == "open" };

    public override async Task SendAsync(string externalId, DeviceCommand c, CancellationToken ct)
    {
        var n = c.Number ?? 0; var value = n.ToString("0", CultureInfo.InvariantCulture);
        IntegrationException Unsupported() => new(L.T("Bu komut desteklenmiyor."), LinkState.Connected);
        if (_generation >= 2)
        {
            var p = externalId.Split(':'); var id = p.Length > 1 ? p[1] : "0"; var component = p[0] switch { "switch" => "Switch", "light" => "Light", "cover" => "Cover", "cct" => "CCT", "rgb" => "RGB", "rgbw" => "RGBW", _ => throw new IntegrationException(L.T("Bu cihaz yalnızca okunabilir."), LinkState.Connected) };
            var rgb = c.Kind == CommandKind.SetColor ? Colors.Parse(c.Text!) : default;
            var path = c.Kind switch
            {
                CommandKind.TurnOn => $"{component}.Set?id={id}&on=true", CommandKind.TurnOff => $"{component}.Set?id={id}&on=false", CommandKind.Toggle => $"{component}.Toggle?id={id}",
                CommandKind.SetBrightness => n <= 0 ? $"{component}.Set?id={id}&on=false" : $"{component}.Set?id={id}&on=true&brightness={value}", CommandKind.SetColor => $"{component}.Set?id={id}&on=true&rgb=[{rgb.R},{rgb.G},{rgb.B}]", CommandKind.SetColorTemperature => $"{component}.Set?id={id}&on=true&ct={value}",
                CommandKind.Open => $"Cover.Open?id={id}", CommandKind.Close => $"Cover.Close?id={id}", CommandKind.Stop => $"Cover.Stop?id={id}", CommandKind.SetPosition => $"Cover.GoToPosition?id={id}&pos={value}", _ => throw Unsupported()
            };
            await GetAsync("rpc/" + path, ct); return;
        }
        var color = c.Kind == CommandKind.SetColor ? Colors.Parse(c.Text!) : default;
        await GetAsync($"{externalId}?" + c.Kind switch
        {
            CommandKind.TurnOn => "turn=on", CommandKind.TurnOff => "turn=off", CommandKind.Toggle => "turn=toggle", CommandKind.SetBrightness => n <= 0 ? "turn=off" : $"turn=on&brightness={value}", CommandKind.SetColor => $"turn=on&red={color.R}&green={color.G}&blue={color.B}",
            CommandKind.Open => "go=open", CommandKind.Close => "go=close", CommandKind.Stop => "go=stop", CommandKind.SetPosition => $"go=to_pos&roller_pos={value}", _ => throw Unsupported()
        }, ct);
    }
    public override ValueTask DisposeAsync() { _http?.Dispose(); _http = null; return base.DisposeAsync(); }
}
