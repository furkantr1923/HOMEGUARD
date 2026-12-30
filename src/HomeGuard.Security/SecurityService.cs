using System.Net;
using HomeGuard.Core;

namespace HomeGuard.Security;

public enum CheckState { Pass, Warning, Fail, Info, Unknown }
/// <param name="Weight">Puandaki ağırlık; 0 ise yalnızca bilgidir.</param>
public sealed record SecurityCheck(string Id, string Title, CheckState State, int Weight, string Finding, string Why, string Advice, IReadOnlyList<long>? DeviceIds = null)
{
    public double Earned => State switch { CheckState.Pass => Weight, CheckState.Warning => Weight / 2.0, _ => 0 };
    public bool Counts => Weight > 0 && State is CheckState.Pass or CheckState.Warning or CheckState.Fail;
}
public sealed record SecurityReport(IReadOnlyList<SecurityCheck> Checks, DateTime At)
{
    public double Possible => Checks.Where(c => c.Counts && c.Weight > 0).Sum(c => c.Weight);
    /// <summary>null: puan verecek kadar denetim yapılamadı.</summary>
    public int? Score => Possible < 30 ? null : (int)Math.Round(Checks.Where(c => c.Counts && c.Weight > 0).Sum(c => c.Earned) / Possible * 100);
    public string Formula => L.T("Puan = alınan ağırlık ({0:0.#}) ÷ değerlendirilebilen ağırlık ({1:0}) × 100. Uyarı yarım puan, sorun sıfır puan alır; ölçülemeyen denetim hesaba katılmaz.", Checks.Where(c => c.Counts && c.Weight > 0).Sum(c => c.Earned), Possible);
}

/// <summary>Denetimin baktığı, önceden toplanmış bilgiler. Bu modül ağa kendisi hiçbir istek göndermez.</summary>
public sealed record SecurityContext(IReadOnlyList<Device> Devices, IReadOnlyList<DeviceServicePort> Ports, IReadOnlyList<IPAddress> DnsServers, bool? RouterUpnp, int? PortForwards, string? RouterFirmware, string? WifiSecurity, bool WifiWeak, string? WifiReason, IReadOnlyList<IntegrationRecord> Integrations, int OutagesLastWeek, DateTime? LastScan);

public sealed class SecurityService(ISecurityStore store, INotifier notifier, IClock clock)
{
    private static readonly Dictionary<string, string> KnownDns = new() { ["1.1.1.1"] = "Cloudflare", ["1.0.0.1"] = "Cloudflare", ["8.8.8.8"] = "Google", ["8.8.4.4"] = "Google", ["9.9.9.9"] = "Quad9", ["149.112.112.112"] = "Quad9", ["208.67.222.222"] = "OpenDNS", ["208.67.220.220"] = "OpenDNS", ["94.140.14.14"] = "AdGuard", ["94.140.15.15"] = "AdGuard", ["195.175.39.39"] = "Türk Telekom", ["195.175.39.40"] = "Türk Telekom", ["77.88.8.8"] = "Yandex", ["77.88.8.1"] = "Yandex" };
    public SecurityReport? Last { get; private set; }

    public static SecurityReport Evaluate(SecurityContext c, DateTime now)
    {
        var list = new List<SecurityCheck>(); var devices = c.Devices.Where(d => !d.IsSmart && !d.IsDemo).ToList(); var scanned = c.LastScan is not null;
        string Names(IEnumerable<Device> d) { var l = d.Select(x => x.DisplayName).ToList(); return string.Join(", ", l.Take(4)) + (l.Count > 4 ? L.T(" ve {0} cihaz daha", l.Count - 4) : ""); }
        List<Device> With(params int[] ports) => [.. devices.Where(d => c.Ports.Any(p => p.DeviceId == d.Id && ports.Contains(p.Port)))];
        var notScanned = L.T("Henüz ağ taraması yapılmadı.");

        var unknown = devices.Where(d => !d.Known).ToList();
        list.Add(new("unknown-devices", L.T("Tanınmayan cihazlar"), !scanned ? CheckState.Unknown : unknown.Count == 0 ? CheckState.Pass : CheckState.Warning, 15, !scanned ? notScanned : unknown.Count == 0 ? L.T("Ağdaki bütün cihazları tanıdığınızı belirttiniz.") : L.T("{0} cihaz henüz tanınmıyor: {1}", unknown.Count, Names(unknown)), L.T("Tanınmayan cihaz zararlı demek değildir; çoğu telefon, TV veya akıllı priz çıkar. Yine de ağınızda kimin olduğunu bilmek en temel denetimdir."), L.T("Cihaz ayrıntısını açıp tanıdıklarınızı işaretleyin. Hiç tanıyamadığınız bir cihaz varsa Wi-Fi parolanızı değiştirin."), [.. unknown.Select(d => d.Id)]));
        void Port(string id, string title, int weight, CheckState bad, int[] ports, string why, string advice) { var hit = With(ports); var any = c.Ports.Count > 0 || scanned; list.Add(new(id, title, !any ? CheckState.Unknown : hit.Count == 0 ? CheckState.Pass : bad, weight, !any ? notScanned : hit.Count == 0 ? L.T("Bu servise açık cihaz bulunmadı.") : Names(hit), why, advice, [.. hit.Select(d => d.Id)])); }
        Port("telnet", L.T("Telnet servisi"), 20, CheckState.Fail, [23], L.T("Telnet parolayı şifrelemeden gönderir; ev cihazlarına bulaşan zararlı yazılımların en sık denediği kapıdır."), L.T("Cihazın ayarlarından Telnet'i kapatın ve varsayılan parolasını değiştirin."));
        Port("remote-desktop", L.T("Uzak masaüstü (RDP/VNC)"), 10, CheckState.Warning, [3389, 5900], L.T("Yerel ağda bilerek kullanıyorsanız sorun değildir; kullanmıyorsanız gereksiz bir giriş kapısıdır."), L.T("Kullanmıyorsanız kapatın; kullanıyorsanız güçlü parola koyun ve internete yönlendirmeyin."));
        Port("ftp", L.T("FTP servisi"), 5, CheckState.Warning, [21], L.T("FTP parolayı ve dosyaları şifrelemeden taşır."), L.T("Mümkünse SFTP ya da SMB kullanın."));
        list.Add(new("wifi", L.T("Wi-Fi şifrelemesi"), c.WifiSecurity is null ? CheckState.Unknown : c.WifiWeak ? CheckState.Fail : CheckState.Pass, 20, c.WifiSecurity ?? c.WifiReason ?? L.T("Bilgi alınamadı."), L.T("Açık, WEP veya eski WPA ağlarda trafik başkaları tarafından okunabilir."), L.T("Router ayarlarında WPA2 veya WPA3 seçin.")));
        list.Add(new("upnp", L.T("Router UPnP"), c.RouterUpnp is null ? CheckState.Unknown : c.RouterUpnp.Value ? CheckState.Warning : CheckState.Pass, 10, c.RouterUpnp is null ? L.T("Router bilgileri henüz okunmadı.") : c.RouterUpnp.Value ? L.T("Router UPnP isteklerine yanıt veriyor.") : L.T("Router UPnP isteğine yanıt vermedi."), L.T("UPnP açıkken ağdaki herhangi bir cihaz sizden izin almadan internete kapı açabilir. Oyun konsolları için kullanışlıdır."), L.T("İhtiyacınız yoksa router arayüzünden kapatın.")));
        list.Add(new("forwards", L.T("Port yönlendirmeleri"), c.PortForwards is null ? CheckState.Unknown : c.PortForwards == 0 ? CheckState.Pass : CheckState.Warning, 10, c.PortForwards is null ? L.T("Router yönlendirme listesini vermiyor.") : c.PortForwards == 0 ? L.T("Etkin yönlendirme yok.") : L.T("{0} etkin yönlendirme var.", c.PortForwards), L.T("Her yönlendirme, evdeki bir cihazı internetten erişilebilir yapar."), L.T("Router sayfasından listeyi inceleyin; tanımadığınızı kaldırın.")));
        var strange = c.DnsServers.Where(d => !Net.IsPrivate(d) && !KnownDns.ContainsKey(d.ToString()) && d.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork).ToList();
        list.Add(new("dns", L.T("DNS sunucuları"), c.DnsServers.Count == 0 ? CheckState.Unknown : strange.Count == 0 ? CheckState.Pass : CheckState.Warning, 10, c.DnsServers.Count == 0 ? L.T("DNS sunucusu okunamadı.") : string.Join(", ", c.DnsServers.Select(d => KnownDns.TryGetValue(d.ToString(), out var n) ? $"{d} ({n})" : Net.IsPrivate(d) ? $"{d} ({L.T("yerel ağ")})" : d.ToString())), L.T("DNS, yazdığınız adresi sunucuya çevirir. Değiştirilmiş bir DNS sizi sahte sitelere götürebilir. Listede olmayan bir sunucu internet sağlayıcınıza ait olabilir."), L.T("Tanımadığınız adresi internet sağlayıcınızla doğrulayın.")));
        var plain = c.Integrations.Where(i => i is { Enabled: true, IsDemo: false }).Where(i => { var cfg = IntegrationConfig.Of(i); return (i.Type == "home_assistant" && cfg["url"].StartsWith("http://", StringComparison.OrdinalIgnoreCase)) || (i.Type == "mqtt" && !cfg.Bool("tls")); }).ToList(); var relevant = c.Integrations.Any(i => i is { Enabled: true, IsDemo: false, Type: "home_assistant" or "mqtt" });
        if (relevant) list.Add(new("plain-integrations", L.T("Şifresiz entegrasyon bağlantıları"), plain.Count == 0 ? CheckState.Pass : CheckState.Warning, 5, plain.Count == 0 ? L.T("Entegrasyonlar şifreli bağlanıyor.") : string.Join(", ", plain.Select(p => p.Name)), L.T("Erişim belirteci yerel ağda şifrelenmeden taşınır. Yalnızca kendi ağınızdaysa risk düşüktür."), L.T("Sunucunuz destekliyorsa https veya TLS kullanın.")));
        var noAuth = c.Integrations.Where(i => i is { Enabled: true, IsDemo: false, Type: "mqtt" } && IntegrationConfig.Of(i)["username"].Length == 0).ToList();
        if (noAuth.Count > 0) list.Add(new("mqtt-anonymous", L.T("Parolasız MQTT sunucusu"), CheckState.Warning, 5, string.Join(", ", noAuth.Select(p => p.Name)), L.T("Ağınızdaki her cihaz bu sunucuya mesaj gönderip cihazlarınızı kontrol edebilir."), L.T("Sunucuda kullanıcı adı ve parola tanımlayın.")));
        list.Add(new("outages", L.T("Ağ bağlantı sorunları"), c.OutagesLastWeek <= 3 ? CheckState.Pass : CheckState.Warning, 5, c.OutagesLastWeek == 0 ? L.T("Son 7 günde kesinti kaydı yok.") : L.T("Son 7 günde {0} kesinti kaydedildi.", c.OutagesLastWeek), L.T("Sık kesinti güvenlik araçlarının ve kameraların haber vermesini engeller."), L.T("Ağ İzleme sayfasındaki kesinti saatlerini sağlayıcınızla paylaşın.")));
        list.Add(new("firmware", L.T("Router firmware sürümü"), CheckState.Info, 0, c.RouterFirmware ?? L.T("Router sürümünü bildirmiyor."), L.T("Güncel olup olmadığı HomeGuard tarafından bilinemez; bu yüzden puana katılmaz."), L.T("Router arayüzünden güncelleme denetimi yapın.")));
        var offline = devices.Where(d => d.Status == DeviceStatus.Offline).ToList(); list.Add(new("offline", L.T("Çevrimdışı cihazlar"), CheckState.Info, 0, offline.Count == 0 ? L.T("Kayıtlı cihazların tümü çevrimiçi.") : L.T("{0} cihaz çevrimdışı: {1}", offline.Count, Names(offline)), L.T("Kapalı cihazlar normaldir; beklemediğiniz bir cihazın kaybolması dikkat ister."), "", [.. offline.Select(d => d.Id)]));
        var services = c.Ports.Where(p => devices.Any(d => d.Id == p.DeviceId)).GroupBy(p => p.Service).OrderByDescending(g => g.Count()).ToList(); list.Add(new("services", L.T("Erişilebilir servis envanteri"), CheckState.Info, 0, services.Count == 0 ? L.T("Kayıtlı servis yok.") : string.Join(", ", services.Take(10).Select(g => $"{g.Key} ×{g.Count()}")), L.T("Yalnızca “bu porta bağlanılabiliyor mu?” sorusunun yanıtıdır; açıklık taraması yapılmaz."), ""));
        return new(list, now);
    }

    /// <summary>Değerlendirir; yeni bir sorun ortaya çıktıysa olay ve bildirim üretir.</summary>
    public SecurityReport Run(SecurityContext context)
    {
        var report = Evaluate(context, clock.UtcNow); var open = store.SecurityEvents(DateTime.UnixEpoch, clock.UtcNow.AddMinutes(1)).Where(e => !e.Resolved).Select(e => e.CheckId + e.Severity).ToHashSet();
        foreach (var c in report.Checks)
        {
            if (c.State is CheckState.Pass) { store.Resolve(c.Id); continue; }
            if (c.State is not (CheckState.Warning or CheckState.Fail)) continue;
            var severity = c.State == CheckState.Fail ? Severity.Critical : Severity.Warning; if (open.Contains(c.Id + severity)) continue;
            store.Resolve(c.Id); store.Add(new SecurityEvent { At = clock.UtcNow, CheckId = c.Id, Severity = severity, Title = c.Title, Detail = c.Finding });
            if (c.State == CheckState.Fail) notifier.Notify(NotificationKind.Security, severity, c.Title, $"{c.Finding}. {c.Advice}", $"security:{c.Id}");
        }
        return Last = report;
    }
}
