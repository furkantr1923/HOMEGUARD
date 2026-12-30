using System.Globalization;
using System.Net;
using System.Text.Json;
using HomeGuard.Core;

namespace HomeGuard.DeviceAdapters;

/// <summary>ESPHome web_server bileşeni: /events akışı ilk bağlantıda bütün varlıkların durumunu verir, REST adresleri kontrol sağlar.</summary>
public sealed class EspHomeIntegration(IntegrationRecord record, ISecretVault vault) : SmartIntegrationBase(record)
{
    private HttpClient? _http; private string? _title; private readonly Dictionary<string, double> _speeds = [];
    private IntegrationConfig Config => IntegrationConfig.Of(Record);

    protected override async Task OpenAsync(CancellationToken ct)
    {
        _http?.Dispose(); var password = vault.Get(Record.SecretKey("password")); var user = Config["username"]; var uri = Net.BaseUri(Config["url"]); var c = new NetworkCredential(user, password);
        _http = Net.Http(Config["url"], Config.Fingerprint, user.Length > 0 && password is not null ? new CredentialCache { { uri, "Digest", c }, { uri, "Basic", c } } : null);
        if ((await SnapshotAsync(ct)).Count == 0) throw new IntegrationException(L.T("Cihaz yanıt verdi ama varlık bildirmedi. YAML dosyasında web_server açık olmalı."));
    }

    /// <summary>Akışı kısa süre okur: ilk durum dökümü gelip akış sessizleşince durur.</summary>
    private async Task<List<JsonElement>> SnapshotAsync(CancellationToken ct)
    {
        var http = _http ?? throw new IntegrationException(L.T("Bağlı değil.")); var list = new Dictionary<string, JsonElement>();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct); limit.CancelAfter(6000);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "events"); request.Headers.Accept.ParseAdd("text/event-stream");
            using var r = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token); await r.EnsureOkAsync(ct);
            using var reader = new StreamReader(await r.Content.ReadAsStreamAsync(limit.Token)); var kind = "";
            while (true)
            {
                var read = reader.ReadLineAsync(limit.Token).AsTask();
                if (await Task.WhenAny(read, Task.Delay(list.Count > 0 ? 400 : 4000, limit.Token)) != read) { limit.Cancel(); try { await read; } catch (Exception e) when (e is OperationCanceledException or IOException) { } break; }
                if (await read is not { } line) break;
                if (line.StartsWith("event:")) kind = line[6..].Trim();
                else if (line.StartsWith("data:") && line[5..].Trim() is ['{', ..] json)
                {
                    using var doc = JsonDocument.Parse(json);
                    if (kind == "ping") _title = doc.RootElement.Get("title").Str() ?? _title;
                    else if (kind is "state" or "state_detail_all" && doc.RootElement.Get("id").Str() is { } id) list[id] = doc.RootElement.Clone();
                }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { if (list.Count == 0) throw new IntegrationException(L.T("Süre doldu; cihaz zamanında yanıt vermedi.")); }
        catch (Exception e) when (e is HttpRequestException or IOException or JsonException) { var x = Net.Explain(e); if (State == LinkState.Connected) SetState(LinkState.Disconnected, x.Message); throw x; }
        return [.. list.Values];
    }

    public override async Task<IReadOnlyList<RemoteEntity>> ListAsync(CancellationToken ct)
    {
        var list = new List<RemoteEntity>();
        foreach (var e in await SnapshotAsync(ct))
        {
            var id = e.Get("id").Str()!; var (domain, path) = Split(id); var name = e.Get("name").Str() ?? path;
            (DeviceKind, Capability)? m = domain switch
            {
                "light" => (DeviceKind.Light, Capability.OnOff | (e.Get("brightness") is null ? 0 : Capability.Brightness) | (e.Path("color.r") is null ? 0 : Capability.Color)), "switch" => (DeviceKind.Switch, Capability.OnOff), "fan" => (DeviceKind.Fan, Capability.OnOff | (e.Get("speed_count") is null ? 0 : Capability.FanSpeed)),
                "cover" => (DeviceKind.Cover, Capability.OpenClose | (e.Get("position") is null ? 0 : Capability.Position)), "sensor" => (DeviceKind.Sensor, Capability.ReadValue), "binary_sensor" => (DeviceKind.BinarySensor, Capability.ReadBinary), _ => null
            };
            if (m is not { } x) continue;
            if (e.Get("speed_count").Num() is { } speeds) _speeds[id] = speeds;
            list.Add(new(id, name, x.Item1, x.Item2, StateOf(domain, e)) { Ip = Net.BaseUri(Config["url"]).Host, Model = _title is null ? "ESPHome" : $"ESPHome · {_title}" });
        }
        return list;
    }

    /// <summary>Eski sürüm kimliği "light-salon", yenisi "light/Salon".</summary>
    private static (string Domain, string Path) Split(string id) { var i = id.IndexOf('/'); if (i < 0) i = id.IndexOf('-'); return i < 0 ? (id, "") : (id[..i], id[(i + 1)..]); }

    private static EntityState StateOf(string domain, JsonElement e)
    {
        var text = e.Get("state").Str(); var on = text?.ToUpperInvariant() switch { "ON" or "TRUE" => true, "OFF" or "FALSE" => false, _ => e.Get("value").Flag() };
        return domain switch
        {
            "light" => new() { On = on, Brightness = e.Get("brightness").Num() is { } b ? Math.Round(b / 2.55) : null, Color = e.Path("color.r").Num() is { } r ? Colors.Hex(r, e.Path("color.g").Num() ?? 0, e.Path("color.b").Num() ?? 0) : null, Raw = text ?? "" },
            "sensor" => new() { Value = e.Get("value").Num(), Unit = text is not null && text.LastIndexOf(' ') is > 0 and var i ? text[(i + 1)..] : null, Raw = text ?? "", Available = text is not ("NA" or "nan") },
            "cover" => new() { Position = e.Get("position").Num() is { } p ? Math.Round(p * 100) : null, On = text?.ToUpperInvariant() == "OPEN", Mode = text, Raw = text ?? "" },
            "fan" => new() { On = on, FanSpeed = e.Get("speed_level").Num() / e.Get("speed_count").Num() * 100, Raw = text ?? "" }, _ => new() { On = on, Raw = text ?? "" }
        };
    }

    public override async Task SendAsync(string externalId, DeviceCommand c, CancellationToken ct)
    {
        var (domain, name) = Split(externalId); var n = (c.Number ?? 0) / 100; var rgb = c.Kind == CommandKind.SetColor ? Colors.Parse(c.Text!) : default;
        var action = c.Kind switch
        {
            CommandKind.TurnOn => "turn_on", CommandKind.TurnOff => "turn_off", CommandKind.Toggle => "toggle", CommandKind.SetBrightness => n <= 0 ? "turn_off" : $"turn_on?brightness={Math.Round(n * 255)}", CommandKind.SetColor => $"turn_on?r={rgb.R}&g={rgb.G}&b={rgb.B}",
            CommandKind.Open => "open", CommandKind.Close => "close", CommandKind.Stop => "stop", CommandKind.SetPosition => $"set?position={n.ToString("0.##", CultureInfo.InvariantCulture)}", CommandKind.SetFanSpeed => $"turn_on?speed_level={Math.Max(1, Math.Round(n * _speeds.GetValueOrDefault(externalId, 3)))}", _ => throw new IntegrationException(L.T("Bu komut desteklenmiyor."), LinkState.Connected)
        };
        try { using var r = await _http!.PostAsync($"{domain}/{Uri.EscapeDataString(name)}/{action}", new ByteArrayContent([]), ct); await r.EnsureOkAsync(ct); }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested) { throw Net.Explain(e); }
    }
    public override ValueTask DisposeAsync() { _http?.Dispose(); _http = null; return base.DisposeAsync(); }
}
