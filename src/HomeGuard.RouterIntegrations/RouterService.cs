using System.Net;
using System.Security;
using System.Text;
using System.Xml.Linq;
using HomeGuard.Core;
using HomeGuard.NetworkDiscovery;

namespace HomeGuard.RouterIntegrations;

/// <summary>Herkese açık UPnP IGD sorguları (yalnızca okuma) ile varsa yetkili router entegrasyonunu birleştirir.</summary>
public sealed class RouterService(INetworkAdapters adapters, IArpSource arp, SettingsService settings, ISecretVault vault, ActivityLog activity, IAppLog log)
{
    public RouterSnapshot? Last { get; private set; }
    public bool HasIntegration => settings.Current.RouterType == "openwrt";

    public async Task<RouterSnapshot> ReadAsync(CancellationToken ct)
    {
        var a = adapters.Primary(); if (a?.Gateway is null) return Last = new RouterSnapshot { Warning = L.T("Etkin bir ağ geçidi bulunamadı."), Features = Unsupported(L.T("Ağ geçidi yok")) };
        var mac = arp.Resolve(a.Gateway, a.Ip) ?? arp.Table().GetValueOrDefault(a.Gateway);
        var basic = new RouterSnapshot { Gateway = a.Gateway.ToString(), Mac = mac, Manufacturer = OuiDatabase.Find(mac), ModelSource = mac is null ? null : L.T("MAC öneki (tahmin)"), ManagementUrl = $"http://{a.Gateway}/", Dhcp = a.DhcpEnabled is null ? null : a.DhcpEnabled.Value ? L.T("Açık · sunucu {0}", a.DhcpServer?.ToString() ?? "?") + (a.DhcpLease is { } l ? L.T(" · kira {0:0} sa", l.TotalHours) : "") : L.T("Bu bilgisayarda sabit IP kullanılıyor"), Dns = a.Dns.Count > 0 ? string.Join(", ", a.Dns) : null };
        var upnp = await UpnpAsync(a, ct);
        var reason = L.T("Bu router için yetkili bir entegrasyon tanımlı değil. Şu an OpenWrt destekleniyor; diğer modellerde router'ın kendi arayüzünü kullanın.");
        basic = basic with
        {
            Manufacturer = upnp.Description?.Manufacturer ?? basic.Manufacturer, Model = upnp.Description?.ModelName is { } m ? $"{m} {upnp.Description.ModelNumber}".Trim() : null, ModelSource = upnp.Description is null ? basic.ModelSource : L.T("UPnP bildirimi"), ExternalIp = upnp.ExternalIp, UpnpEnabled = upnp.Found, Forwards = upnp.Mappings,
            Features = [new(RouterFeatureId.Info, upnp.Description is not null, upnp.Description is not null ? L.T("UPnP bildirimi") : L.T("Router UPnP ile kendini tanıtmıyor; yalnızca MAC önekinden tahmin yapılabilir.")), .. new[] { RouterFeatureId.Firmware, RouterFeatureId.Clients, RouterFeatureId.Wifi, RouterFeatureId.GuestNetwork }.Select(f => new RouterFeature(f, false, reason)),
                new(RouterFeatureId.Dhcp, basic.Dhcp is not null, basic.Dhcp is not null ? L.T("Windows'un bildirdiği bilgi") : reason), new(RouterFeatureId.Dns, basic.Dns is not null, L.T("Windows'un bildirdiği bilgi")), new(RouterFeatureId.Upnp, true, upnp.Found ? L.T("Router UPnP isteğine yanıt verdi") : L.T("Router UPnP isteğine yanıt vermedi (kapalı olabilir)")),
                new(RouterFeatureId.PortForwards, upnp.Mappings is not null, upnp.Mappings is not null ? L.T("Yalnızca UPnP ile açılan yönlendirmeler") : L.T("UPnP kapalı ya da router listeyi vermiyor.")), new(RouterFeatureId.Reboot, false, reason)]
        };
        if (!HasIntegration) return Last = basic;
        try { using var r = Create(); await r.ConnectAsync(ct); return Last = await r.ReadAsync(basic with { ManagementUrl = settings.Current.RouterUrl ?? basic.ManagementUrl }, ct); }
        catch (IntegrationException e) { log.Warn("Router entegrasyonuna bağlanılamadı", e); return Last = basic with { Warning = e.Message }; }
    }
    private static RouterFeature[] Unsupported(string reason) => [.. Enum.GetValues<RouterFeatureId>().Select(f => new RouterFeature(f, false, reason))];

    private OpenWrtRouter Create() => new(settings.Current.RouterUrl ?? "", settings.Current.RouterUser ?? "root", vault.Get(AppSettings.RouterSecret) ?? "", settings.Current.RouterFingerprint);

    /// <summary>Bilgileri doğrular; giriş başarılıysa kaydeder.</summary>
    public async Task ConfigureAsync(string url, string user, string password, string? fingerprint, CancellationToken ct)
    {
        using (var r = new OpenWrtRouter(url, user, password, fingerprint)) await r.ConnectAsync(ct);
        settings.Current.RouterType = "openwrt"; settings.Current.RouterUrl = url; settings.Current.RouterUser = user; settings.Current.RouterFingerprint = fingerprint; vault.Set(AppSettings.RouterSecret, password); settings.Save();
        activity.Add(EventCategory.Network, L.T("Router entegrasyonu bağlandı"), "OpenWrt");
    }
    public void Forget() { settings.Current.RouterType = null; settings.Current.RouterUrl = settings.Current.RouterUser = settings.Current.RouterFingerprint = null; vault.Remove(AppSettings.RouterSecret); settings.Save(); }

    public async Task SetWifiAsync(WifiNetwork w, bool enabled, CancellationToken ct) { using var r = Create(); await r.ConnectAsync(ct); await r.SetWifiAsync(w.Id, enabled, ct); activity.Add(EventCategory.Network, enabled ? L.T("Wi-Fi ağı açıldı: {0}", w.Ssid) : L.T("Wi-Fi ağı kapatıldı: {0}", w.Ssid)); }
    public async Task RebootAsync(CancellationToken ct) { using var r = Create(); await r.ConnectAsync(ct); await r.RebootAsync(ct); activity.Add(EventCategory.Network, L.T("Router yeniden başlatıldı"), "", Severity.Warning); }

    // ---- UPnP IGD, read-only ----
    private async Task<(bool Found, UpnpDescription? Description, string? ExternalIp, IReadOnlyList<PortForward>? Mappings)> UpnpAsync(AdapterInfo a, CancellationToken ct)
    {
        Dictionary<IPAddress, SsdpAnswer> answers;
        try { answers = await Ssdp.SearchAsync(a.Ip, TimeSpan.FromSeconds(3), ct, "urn:schemas-upnp-org:device:InternetGatewayDevice:1"); } catch (System.Net.Sockets.SocketException e) { log.Warn("UPnP sorgusu yapılamadı", e); return default; }
        if (!answers.TryGetValue(a.Gateway!, out var gw) || gw.Locations.Count == 0) return default;
        using var http = Net.Http(null, timeout: TimeSpan.FromSeconds(4)); UpnpDescription? d = null;
        foreach (var l in gw.Locations) if ((d = await Ssdp.DescribeAsync(http, l, ct)) is not null) break;
        if (d is null) return (true, null, null, null);
        var wan = d.Services.FirstOrDefault(s => s.Type.Contains(":WANIPConnection:") || s.Type.Contains(":WANPPPConnection:")); if (wan is null) return (true, d, null, null);
        var ip = (await SoapAsync(http, wan, "GetExternalIPAddress", "", ct))?.Descendants().FirstOrDefault(e => e.Name.LocalName == "NewExternalIPAddress")?.Value; var maps = new List<PortForward>(); var answered = false;
        for (var i = 0; i < 64; i++)
        {
            var m = await SoapAsync(http, wan, "GetGenericPortMappingEntry", $"<NewPortMappingIndex>{i}</NewPortMappingIndex>", ct); if (m is null) { answered |= i > 0; break; }
            answered = true; string V(string n) => m.Descendants().FirstOrDefault(e => e.Name.LocalName == n)?.Value ?? "";
            maps.Add(new(V("NewPortMappingDescription"), V("NewProtocol"), V("NewExternalPort"), $"{V("NewInternalClient")}:{V("NewInternalPort")}", V("NewEnabled") != "0", "UPnP"));
        }
        return (true, d, ip, answered || ip is not null ? maps : null);
    }
    private static async Task<XDocument?> SoapAsync(HttpClient http, UpnpService s, string action, string args, CancellationToken ct)
    {
        try
        {
            using var content = new StringContent($"""<?xml version="1.0"?><s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/" s:encodingStyle="http://schemas.xmlsoap.org/soap/encoding/"><s:Body><u:{action} xmlns:u="{SecurityElement.Escape(s.Type)}">{args}</u:{action}></s:Body></s:Envelope>""", Encoding.UTF8, "text/xml"); content.Headers.Add("SOAPAction", $"\"{s.Type}#{action}\"");
            using var r = await http.PostAsync(s.ControlUrl, content, ct); return r.IsSuccessStatusCode ? XDocument.Parse(await r.Content.ReadAsStringAsync(ct)) : null;
        }
        catch (Exception e) when (e is HttpRequestException or System.Xml.XmlException || (e is OperationCanceledException && !ct.IsCancellationRequested)) { return null; }
    }
}
