using HomeGuard.Core;

namespace HomeGuard.Reporting;

public enum ReportKind { Daily, Weekly, Monthly, DeviceInventory, NewDevices, OfflineDevices, Latency, Internet, SecurityAlerts, SmartHomeEvents, AutomationHistory }
public sealed record ReportTable(string Title, IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<string>> Rows, IReadOnlyList<double>? Widths = null);
/// <summary>Boş değer (null) ölçüm yapılamadığını gösterir ve grafikte boşluk olarak çizilir.</summary>
public sealed record ReportSeries(string Name, IReadOnlyList<(DateTime At, double? Value)> Points);
public sealed record ReportChart(string Title, string Unit, IReadOnlyList<ReportSeries> Series, bool Bars = false);
public sealed record ReportStat(string Label, string Value, string? Note = null);
public sealed record Report(ReportKind Kind, string Title, DateTime From, DateTime To, string Summary, IReadOnlyList<ReportStat> Stats, IReadOnlyList<ReportChart> Charts, IReadOnlyList<ReportTable> Tables, string? HomeName = null) { public DateTime CreatedAt { get; init; } = DateTime.UtcNow; }

public static class ReportNames
{
    public static string Of(ReportKind k) => L.T(k switch { ReportKind.Daily => "Günlük ağ raporu", ReportKind.Weekly => "Haftalık ağ raporu", ReportKind.Monthly => "Aylık ağ raporu", ReportKind.DeviceInventory => "Cihaz envanteri", ReportKind.NewDevices => "Yeni cihaz raporu", ReportKind.OfflineDevices => "Çevrimdışı cihaz raporu", ReportKind.Latency => "Gecikme raporu", ReportKind.Internet => "İnternet bağlantı raporu", ReportKind.SecurityAlerts => "Güvenlik uyarıları", ReportKind.SmartHomeEvents => "Akıllı ev olayları", _ => "Otomasyon geçmişi" });
    public static TimeSpan DefaultPeriod(ReportKind k) => k switch { ReportKind.Daily => TimeSpan.FromDays(1), ReportKind.Weekly or ReportKind.Latency or ReportKind.Internet => TimeSpan.FromDays(7), _ => TimeSpan.FromDays(30) };
}

/// <summary>Raporları yalnızca kayıtlı gerçek verilerden üretir. Demo kayıtları hiçbir rapora girmez.</summary>
public sealed class ReportBuilder(IDeviceStore devices, INetworkStore network, IHomeStore homes, IActivityStore activity, ISecurityStore security, IAutomationStore automation)
{
    private static string D(DateTime? utc) => utc?.ToLocalTime().ToString("dd.MM.yyyy HH:mm", L.Culture) ?? "—";
    private static string Dur(TimeSpan t) => t.TotalMinutes < 1 ? L.T("{0} sn", (int)t.TotalSeconds) : t.TotalHours < 1 ? L.T("{0} dk", (int)t.TotalMinutes) : L.T("{0} sa {1} dk", (int)t.TotalHours, t.Minutes);
    private static string Ms(double? v) => v is null ? "—" : $"{v.Value.ToString("0.#", L.Culture)} ms";

    public Report Build(ReportKind kind, long homeId, DateTime from, DateTime to)
    {
        var home = homes.Homes().FirstOrDefault(h => h.Id == homeId); var rooms = homes.Rooms(homeId).ToDictionary(r => r.Id, r => r.Name); var all = devices.All().Where(d => d.HomeId == homeId && !d.IsDemo).ToList();
        Report Make(string summary, IReadOnlyList<ReportStat> stats, IReadOnlyList<ReportChart> charts, params ReportTable[] tables) => new(kind, ReportNames.Of(kind), from, to, summary, stats, charts, tables, home?.Name);
        ReportTable DeviceTable(string title, IEnumerable<Device> d) => new(title, [L.T("Ad"), "IP", "MAC", L.T("Üretici / model"), L.T("Tür"), L.T("Oda"), L.T("İlk görülme"), L.T("Son görülme")], [.. d.Select(x => (IReadOnlyList<string>)[x.DisplayName, x.Ip ?? "—", x.Mac ?? "—", $"{x.Vendor} {x.Model}".Trim() is { Length: > 0 } v ? v : "—", Labels.Of(x.Kind) + (x.KindIsGuess ? " " + L.T("(tahmin)") : ""), x.RoomId is { } r && rooms.TryGetValue(r, out var n) ? n : "—", D(x.FirstSeen), D(x.LastSeen)])], [1.4, 1.05, 1.4, 1.25, 1, .75, .95, .95]);
        switch (kind)
        {
            case ReportKind.DeviceInventory: { var net = all.Where(d => !d.IsSmart).ToList(); var smart = all.Where(d => d.IsSmart).ToList(); return Make(L.T("{0} ağ cihazı ve {1} akıllı ev cihazı kayıtlı.", net.Count, smart.Count), [new(L.T("Ağ cihazı"), $"{net.Count}"), new(L.T("Akıllı cihaz"), $"{smart.Count}"), new(L.T("Çevrimiçi"), $"{all.Count(d => d.Status == DeviceStatus.Online)}"), new(L.T("Tanınmayan"), $"{net.Count(d => !d.Known)}")], [], DeviceTable(L.T("Ağ cihazları"), net), DeviceTable(L.T("Akıllı ev cihazları"), smart)); }
            case ReportKind.NewDevices: { var list = all.Where(d => d.FirstSeen >= from && d.FirstSeen <= to).OrderByDescending(d => d.FirstSeen).ToList(); return Make(L.T("Bu dönemde {0} yeni cihaz görüldü.", list.Count), [new(L.T("Yeni cihaz"), $"{list.Count}"), new(L.T("Tanınmayan"), $"{list.Count(d => !d.Known)}")], [], DeviceTable(L.T("Yeni cihazlar"), list)); }
            case ReportKind.OfflineDevices: { var list = all.Where(d => d.Status == DeviceStatus.Offline).OrderBy(d => d.LastSeen).ToList(); return Make(L.T("Rapor anında {0} cihaz çevrimdışı.", list.Count), [new(L.T("Çevrimdışı"), $"{list.Count}")], [], DeviceTable(L.T("Çevrimdışı cihazlar"), list)); }
            case ReportKind.SecurityAlerts: { var list = security.SecurityEvents(from, to); return Make(L.T("{0} güvenlik uyarısı kaydedildi.", list.Count), [new(L.T("Uyarı"), $"{list.Count}"), new(L.T("Açık"), $"{list.Count(e => !e.Resolved)}")], [], new ReportTable(L.T("Uyarılar"), [L.T("Tarih"), L.T("Önem"), L.T("Başlık"), L.T("Ayrıntı"), L.T("Durum")], [.. list.Select(e => (IReadOnlyList<string>)[D(e.At), Labels.Of(e.Severity), e.Title, e.Detail, e.Resolved ? L.T("Giderildi") : L.T("Açık")])], [1, .7, 1.4, 3, .7])); }
            case ReportKind.SmartHomeEvents: { var list = activity.Activity(from, to, EventCategory.SmartHome, 5000).Where(e => !e.IsDemo).ToList(); return Make(L.T("{0} akıllı ev olayı kaydedildi.", list.Count), [new(L.T("Olay"), $"{list.Count}"), new(L.T("Başarısız"), $"{list.Count(e => e.Severity != Severity.Info)}")], PerDay(L.T("Günlük olay sayısı"), list.Select(e => e.At), from, to), new ReportTable(L.T("Olaylar"), [L.T("Tarih"), L.T("Olay"), L.T("Ayrıntı")], [.. list.Select(e => (IReadOnlyList<string>)[D(e.At), e.Title, e.Detail])], [1, 2, 3])); }
            case ReportKind.AutomationHistory: { var demo = automation.Rules().Where(r => r.IsDemo).Select(r => r.Id).ToHashSet(); var list = automation.Runs(null, from, 5000).Where(r => r.At <= to && !demo.Contains(r.RuleId)).ToList(); return Make(L.T("Otomasyonlar {0} kez çalıştı.", list.Count), [new(L.T("Çalışma"), $"{list.Count}"), new(L.T("Başarılı"), $"{list.Count(r => r.Success)}"), new(L.T("Hatalı"), $"{list.Count(r => !r.Success)}")], PerDay(L.T("Günlük çalışma sayısı"), list.Select(e => e.At), from, to), new ReportTable(L.T("Çalışmalar"), [L.T("Tarih"), L.T("Otomasyon"), L.T("Tetikleyici"), L.T("Sonuç"), L.T("Ayrıntı")], [.. list.Select(r => (IReadOnlyList<string>)[D(r.At), r.RuleName, r.Trigger, r.Outcome, r.Detail.Replace('\n', ';')])], [1, 1.4, 1.4, .9, 2.6])); }
            default: return Network(kind, from, to, all, Make);
        }
    }

    private static IReadOnlyList<ReportChart> PerDay(string title, IEnumerable<DateTime> times, DateTime from, DateTime to)
    {
        var counts = times.GroupBy(t => t.ToLocalTime().Date).ToDictionary(g => g.Key, g => g.Count()); if (counts.Count == 0) return [];
        var points = new List<(DateTime, double?)>(); for (var d = from.ToLocalTime().Date; d <= to.ToLocalTime().Date; d = d.AddDays(1)) points.Add((d.ToUniversalTime(), counts.GetValueOrDefault(d))); return [new(title, "", [new(title, points)], true)];
    }

    private Report Network(ReportKind kind, DateTime from, DateTime to, List<Device> all, Func<string, IReadOnlyList<ReportStat>, IReadOnlyList<ReportChart>, ReportTable[], Report> make)
    {
        var targets = network.Targets().Where(t => kind != ReportKind.Internet || t.Role is TargetRole.Internet or TargetRole.Dns).ToList(); var data = targets.Select(t => (Target: t, Metrics: network.Metrics(t.Id, from, to))).Where(x => x.Metrics.Count > 0).ToList(); var outages = network.Outages(from, to).Where(o => kind != ReportKind.Internet || o.Role != TargetRole.Gateway).ToList(); var speeds = network.Speeds(from, to);
        var internet = data.Where(x => x.Target.Role == TargetRole.Internet).SelectMany(x => x.Metrics).ToList(); var down = outages.Where(o => o.Role == TargetRole.Internet).Aggregate(TimeSpan.Zero, (s, o) => s + (((o.EndedAt ?? to) < to ? o.EndedAt ?? to : to) - (o.StartedAt > from ? o.StartedAt : from)));
        var first = data.Count == 0 ? to : data.Min(x => x.Metrics[0].At); var watched = to - first; double? available = internet.Count == 0 || watched <= TimeSpan.Zero ? null : Math.Clamp(100 - down.TotalSeconds / watched.TotalSeconds * 100, 0, 100);
        static double? Average(IEnumerable<NetworkMetric> m) { double s = 0, n = 0; foreach (var x in m) if (x.LatencyMs is { } v) { s += v * x.Samples; n += x.Samples; } return n > 0 ? s / n : null; }
        var stats = new List<ReportStat> { new(L.T("İnternet erişilebilirliği"), available is null ? "—" : $"%{available.Value.ToString("0.00", L.Culture)}", available is null ? L.T("ölçüm yok") : L.T("izlenen süre: {0}", Dur(watched))), new(L.T("Ortalama gecikme"), Ms(Average(internet))), new(L.T("Kesinti"), $"{outages.Count(o => o.Role == TargetRole.Internet)}", Dur(down)) };
        if (kind is ReportKind.Daily or ReportKind.Weekly or ReportKind.Monthly) stats.Add(new(L.T("Yeni cihaz"), $"{all.Count(d => d.FirstSeen >= from && d.FirstSeen <= to)}"));
        var bucket = TimeSpan.FromTicks(Math.Max(TimeSpan.FromMinutes(2).Ticks, (to - from).Ticks / 120));
        var charts = new List<ReportChart>(); if (data.Count > 0) charts.Add(new(L.T("Gecikme"), "ms", [.. data.Where(x => x.Target.Probe != ProbeKind.Dns || kind == ReportKind.Latency).Take(4).Select(x => new ReportSeries(x.Target.Name, Buckets(x.Metrics, from, to, bucket, Average)))]));
        if (data.Any(x => x.Metrics.Any(m => m.LossPercent > 0)) && kind != ReportKind.Latency) charts.Add(new(L.T("Paket kaybı"), "%", [.. data.Where(x => x.Target.Role is TargetRole.Internet or TargetRole.Gateway).Take(3).Select(x => new ReportSeries(x.Target.Name, Buckets(x.Metrics, from, to, bucket, m => m.Sum(v => v.LossPercent * v.Samples) / m.Sum(v => v.Samples))))]));
        var tables = new List<ReportTable> { new(L.T("Hedeflere göre ölçümler"), [L.T("Hedef"), L.T("Yöntem"), L.T("Ölçüm"), L.T("Ortalama"), L.T("En düşük"), L.T("En yüksek"), L.T("Kayıp")], [.. data.Select(x => (IReadOnlyList<string>)[x.Target.Name, Labels.Of(x.Target.Probe), $"{x.Metrics.Sum(m => m.Samples)}", Ms(Average(x.Metrics)), Ms(x.Metrics.Min(m => m.LatencyMs)), Ms(x.Metrics.Max(m => m.LatencyMs)), $"%{(x.Metrics.Sum(m => m.LossPercent * m.Samples) / x.Metrics.Sum(m => m.Samples)).ToString("0.#", L.Culture)}"])], [2, 1.2, .8, .9, .9, .9, .8]) };
        if (kind != ReportKind.Latency) tables.Add(new(L.T("Kesintiler"), [L.T("Başlangıç"), L.T("Bitiş"), L.T("Bağlantı"), L.T("Süre")], [.. outages.Select(o => (IReadOnlyList<string>)[D(o.StartedAt), o.EndedAt is null ? L.T("sürüyor") : D(o.EndedAt), o.Name, Dur(o.Duration)])]));
        if (speeds.Count > 0 && kind != ReportKind.Latency) tables.Add(new(L.T("Hız testleri"), [L.T("Tarih"), L.T("İndirme"), L.T("Yükleme"), L.T("Gecikme"), L.T("Sunucu")], [.. speeds.Select(s => (IReadOnlyList<string>)[D(s.At), $"{s.DownloadMbps.ToString("0.#", L.Culture)} Mb/s", $"{s.UploadMbps.ToString("0.#", L.Culture)} Mb/s", Ms(s.LatencyMs), s.Server])]));
        return make(data.Count == 0 ? L.T("Bu dönemde kayıtlı ölçüm yok. HomeGuard açıkken ölçüm yapar.") : L.T("{0} hedef için {1} ölçüm değerlendirildi.", data.Count, data.Sum(x => x.Metrics.Sum(m => m.Samples))), stats, charts, [.. tables]);
    }

    public static IReadOnlyList<(DateTime, double?)> Buckets(IReadOnlyList<NetworkMetric> m, DateTime from, DateTime to, TimeSpan size, Func<IEnumerable<NetworkMetric>, double?> value)
    {
        var groups = m.GroupBy(x => (x.At - from).Ticks / size.Ticks).ToDictionary(g => g.Key, g => g.ToList()); var list = new List<(DateTime, double?)>();
        for (long i = 0; from + size * i < to; i++) list.Add((from + size * i, groups.TryGetValue(i, out var g) ? value(g) : null)); return list;
    }
}
