using System.Net.Http.Json;
using System.Text.Json;
using HomeGuard.Core;

namespace HomeGuard.RouterIntegrations;

/// <summary>OpenWrt'nin belgelenmiş ubus JSON-RPC arayüzü (rpcd + uhttpd-mod-ubus).</summary>
public sealed class OpenWrtRouter(string url, string user, string password, string? fingerprint) : IRouterIntegration
{
    private readonly HttpClient _http = Net.Http(url, fingerprint); private string _session = "00000000000000000000000000000000"; private int _id;
    public string Name => "OpenWrt (ubus)";

    private async Task<JsonElement> CallAsync(string service, string method, object? args, CancellationToken ct, bool optional = false)
    {
        try
        {
            using var r = await _http.PostAsJsonAsync("ubus", new { jsonrpc = "2.0", id = ++_id, method = "call", @params = new object[] { _session, service, method, args ?? new { } } }, ct);
            if (r.StatusCode == System.Net.HttpStatusCode.NotFound) throw new IntegrationException(L.T("Bu adreste OpenWrt ubus arayüzü yok. uhttpd-mod-ubus paketi kurulu olmalı."));
            await r.EnsureOkAsync(ct); var answer = await r.Content.ReadFromJsonAsync<JsonElement>(ct);
            if (answer.Path("error.code").Num() is -32002) { if (optional) return default; throw new IntegrationException(L.T("Router bu işlem için yetki vermiyor: {0}", $"{service}.{method}"), LinkState.Connected); }
            var result = answer.Get("result").Items().ToList(); var code = result.Count > 0 && result[0].ValueKind == JsonValueKind.Number ? result[0].GetInt32() : -1;
            if (code == 0) return result.Count > 1 ? result[1] : default;
            if (optional) return default;
            throw code == 6 ? new IntegrationException(service == "session" ? L.T("Router kullanıcı adını veya parolayı kabul etmedi.") : L.T("Router bu işlem için yetki vermiyor: {0}", $"{service}.{method}"), service == "session" ? LinkState.AuthenticationFailed : LinkState.Connected) : new IntegrationException(L.T("Router hata kodu bildirdi: {0}", code), LinkState.Connected);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested) { throw Net.Explain(e); }
    }

    public async Task ConnectAsync(CancellationToken ct) => _session = (await CallAsync("session", "login", new { username = user, password, timeout = 900 }, ct)).Get("ubus_rpc_session").Str() ?? throw new IntegrationException(L.T("Router kullanıcı adını veya parolayı kabul etmedi."), LinkState.AuthenticationFailed);

    public async Task<RouterSnapshot> ReadAsync(RouterSnapshot b, CancellationToken ct)
    {
        var board = await CallAsync("system", "board", null, ct); var info = await CallAsync("system", "info", null, ct, true);
        var leases = await CallAsync("luci-rpc", "getDHCPLeases", null, ct, true); var wireless = await CallAsync("uci", "get", new { config = "wireless" }, ct, true); var dhcp = await CallAsync("uci", "get", new { config = "dhcp" }, ct, true); var firewall = await CallAsync("uci", "get", new { config = "firewall" }, ct, true);
        IEnumerable<JsonElement> Sections(JsonElement e, string type) => e.Get("values") is { ValueKind: JsonValueKind.Object } v ? v.EnumerateObject().Select(p => p.Value).Where(x => x.Get(".type").Str() == type) : [];
        static string List(JsonElement? e) => e is { ValueKind: JsonValueKind.Array } a ? string.Join(", ", a.EnumerateArray().Select(x => x.GetString())) : e.Str() ?? "";
        var clients = leases.ValueKind == JsonValueKind.Object ? leases.Get("dhcp_leases").Items().Select(l => new RouterClient(l.Get("hostname").Str() ?? "—", l.Get("ipaddr").Str() ?? "", Mac.Normalize(l.Get("macaddr").Str()) ?? "", l.Get("expires").Num() is { } s ? L.T("kira {0} dk", (int)(s / 60)) : "")).ToList() : null;
        var wifi = wireless.ValueKind == JsonValueKind.Object ? Sections(wireless, "wifi-iface").Select(w => new WifiNetwork(w.Get(".name").Str() ?? "", w.Get("ssid").Str() ?? "?", w.Get("disabled").Str() != "1", w.Get("encryption").Str() switch { null or "none" => L.T("Açık (şifresiz)"), var x when x.StartsWith("sae") => "WPA3", var x when x.StartsWith("psk2") => "WPA2", var x => x }, w.Get("network").Str() ?? "", $"{w.Get("ssid").Str()} {w.Get("network").Str()}".Contains("guest", StringComparison.OrdinalIgnoreCase) || $"{w.Get("ssid").Str()}".Contains("misafir", StringComparison.OrdinalIgnoreCase))).ToList() : null;
        var lan = Sections(dhcp, "dhcp").FirstOrDefault(d => d.Get("interface").Str() == "lan"); var dns = Sections(dhcp, "dnsmasq").FirstOrDefault();
        var forwards = firewall.ValueKind == JsonValueKind.Object ? Sections(firewall, "redirect").Select(f => new PortForward(f.Get("name").Str() ?? "—", List(f.Get("proto")).ToUpperInvariant(), f.Get("src_dport").Str() ?? "", $"{f.Get("dest_ip").Str()}:{f.Get("dest_port").Str() ?? f.Get("src_dport").Str()}", f.Get("enabled").Str() != "0", "OpenWrt")).ToList() : null;
        string No(string x) => L.T("Router hesabının “{0}” iznine sahip olması gerekiyor (rpcd ACL).", x);
        return b with
        {
            Manufacturer = b.Manufacturer ?? "OpenWrt", Model = board.Get("model").Str(), ModelSource = "OpenWrt API", Firmware = board.Path("release.description").Str() ?? board.Path("release.version").Str(), Uptime = info.Get("uptime").Num() is { } up ? TimeSpan.FromSeconds(up) : null, Clients = clients, Wifi = wifi,
            Dhcp = lan.ValueKind == JsonValueKind.Object ? L.T("Başlangıç .{0}, {1} adres, kira {2}", lan.Get("start").Str() ?? "?", lan.Get("limit").Str() ?? "?", lan.Get("leasetime").Str() ?? "?") : b.Dhcp, Dns = List(dns.Get("server")) is { Length: > 0 } servers ? servers : b.Dns, Forwards = [.. forwards ?? [], .. b.Forwards ?? []],
            Features =
            [
                new(RouterFeatureId.Info, true, "OpenWrt API"), new(RouterFeatureId.Firmware, true, "OpenWrt API"), new(RouterFeatureId.Clients, clients is not null, clients is null ? No("luci-rpc getDHCPLeases") : "OpenWrt API"), new(RouterFeatureId.Wifi, wifi is not null, wifi is null ? No("uci wireless") : "OpenWrt API"),
                new(RouterFeatureId.GuestNetwork, wifi?.Any(w => w.LooksLikeGuest) == true, wifi?.Any(w => w.LooksLikeGuest) == true ? "OpenWrt API" : L.T("Router'da tanımlı bir misafir ağı bulunamadı.")), new(RouterFeatureId.Dhcp, lan.ValueKind == JsonValueKind.Object, lan.ValueKind == JsonValueKind.Object ? L.T("Yalnızca görüntüleme") : No("uci dhcp")), new(RouterFeatureId.Dns, true, L.T("Yalnızca görüntüleme")),
                b.Features.FirstOrDefault(f => f.Id == RouterFeatureId.Upnp) ?? new(RouterFeatureId.Upnp, false, L.T("UPnP yanıtı alınamadı")), new(RouterFeatureId.PortForwards, forwards is not null, forwards is null ? No("uci firewall") : L.T("Yalnızca görüntüleme")), new(RouterFeatureId.Reboot, true, "OpenWrt API")
            ]
        };
    }

    public async Task SetWifiAsync(string id, bool enabled, CancellationToken ct)
    {
        await CallAsync("uci", "set", new { config = "wireless", section = id, values = new { disabled = enabled ? "0" : "1" } }, ct); await CallAsync("uci", "commit", new { config = "wireless" }, ct); await CallAsync("network", "reload", null, ct, true);
        var after = await CallAsync("uci", "get", new { config = "wireless", section = id }, ct);
        if ((after.Path("values.disabled").Str() != "1") != enabled) throw new IntegrationException(L.T("Router ayarı kabul etti ancak değer değişmedi."), LinkState.Connected);
    }
    public async Task RebootAsync(CancellationToken ct) => await CallAsync("system", "reboot", null, ct);
    public void Dispose() => _http.Dispose();
}
