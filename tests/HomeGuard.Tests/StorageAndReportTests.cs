using System.Text;
using HomeGuard.Reporting;
using HomeGuard.Security;

namespace HomeGuard.Tests;

public sealed class StorageAndReportTests
{
    [Fact(DisplayName = "38 Bildirim merkezi: tekrar birleşir, sessiz saat, tercih kapalıysa üretilmez")]
    public async Task Notify()
    {
        await using var k = new Kit(); var toasts = 0; k.Host.Bus.Subscribe<NotificationAdded>(e => { if (e.ShowToast) toasts++; }); var n = k.Host.Notifications; n.Notify(NotificationKind.HighLatency, Severity.Warning, "a", "b", "x"); n.Notify(NotificationKind.HighLatency, Severity.Warning, "a", "b", "x"); var one = Assert.Single(k.Host.Store.Notifications()); Assert.Equal((1, 1), (one.RepeatCount, toasts));
        var s = k.Host.Settings.Current; s.QuietHours = true; var m = k.Clock.Now.Hour * 60; s.QuietFrom = m; s.QuietTo = m + 60; n.Notify(NotificationKind.NewDevice, Severity.Info, "c", "", "y"); Assert.Equal(1, toasts); n.Notify(NotificationKind.InternetOutage, Severity.Critical, "d", "", "z"); Assert.Equal(2, toasts); s.For(NotificationKind.NewDevice).Enabled = false; n.Notify(NotificationKind.NewDevice, Severity.Info, "e", "", "q"); Assert.Equal(3, k.Host.Store.Notifications().Count); s.QuietFrom = 23 * 60; s.QuietTo = 7 * 60; Assert.True(n.Quiet(new DateTime(2026, 1, 1, 2, 0, 0))); Assert.False(n.Quiet(new DateTime(2026, 1, 1, 12, 0, 0)));
    }

    [Fact(DisplayName = "39-40, 51 PDF ve CSV raporları gerçek kayıtlardan; Türkçe karakterler")]
    public async Task Reports()
    {
        await using var k = new Kit(); var h = k.Home(); k.Host.Registry.Apply(h.Id, [k.Seen("192.168.50.10", "A4:C1:38:00:00:01", "Şömine-ığüöç"), k.Seen("192.168.50.11", "A4:C1:38:00:00:02", "=cmd|calc")], false); k.Host.Monitor.EnsureDefaults("192.168.50.254"); var rnd = new Random(3); var now = k.Clock.UtcNow;
        foreach (var t in k.Host.Store.Targets()) k.Host.Store.AddMetrics(Enumerable.Range(0, 2000).Where(i => i is < 900 or > 960).Select(i => new NetworkMetric { TargetId = t.Id, At = now.AddMinutes(-i * 5), Success = i % 97 != 0, LatencyMs = i % 97 == 0 ? null : 10 + rnd.NextDouble() * 15 + (t.Role == TargetRole.Gateway ? -8 : 0), LossPercent = i % 97 == 0 ? 100 : 0 })); k.Host.Store.SaveOutage(new Outage { Role = TargetRole.Internet, Name = "İnternet", StartedAt = now.AddDays(-2), EndedAt = now.AddDays(-2).AddMinutes(12) }); k.Host.Store.AddSpeed(new SpeedResult { At = now.AddHours(-3), DownloadMbps = 94.2, UploadMbps = 19.8, LatencyMs = 14, Server = "test" }); k.Host.CheckSecurity();
        var output = Environment.GetEnvironmentVariable("HG_REPORT_OUT"); foreach (var kind in Enum.GetValues<ReportKind>()) { var r = k.Host.Reports.Build(kind, h.Id, now - ReportNames.DefaultPeriod(kind), now); var pdf = k.Host.Reports.Export(r, "pdf", output is null ? Path.Combine(k.Folder, $"{kind}.pdf") : Path.Combine(output, $"{kind}.pdf")); var csv = k.Host.Reports.Export(r, "csv", Path.Combine(k.Folder, $"{kind}.csv")); Assert.StartsWith("%PDF", Encoding.ASCII.GetString(File.ReadAllBytes(pdf.FilePath)[..8])); Assert.Equal([0xEF, 0xBB, 0xBF], File.ReadAllBytes(csv.FilePath)[..3]); }
        var text = File.ReadAllText(Path.Combine(k.Folder, "DeviceInventory.csv")); Assert.Contains("Şömine-ığüöç", text); Assert.Contains("'=cmd|calc", text); Assert.DoesNotContain("\n=cmd", text); var week = k.Host.Reports.Build(ReportKind.Weekly, h.Id, now.AddDays(-7), now); Assert.Contains(week.Stats, s => s.Label == "Kesinti" && s.Value == "1" && s.Note == "12 dk"); Assert.Contains(week.Charts[0].Series[0].Points, p => p.Value is null); Assert.Equal(22, k.Host.Reports.History.Count);
    }

    [Fact(DisplayName = "41-42 Yedekleme ve geri yükleme; bozuk yedek veriye dokunmaz")]
    public async Task Backup()
    {
        await using var k = new Kit(); var h = k.Home(); k.Host.Vault.Set("a", "gizli"); var b = k.Host.Backups.Create(); k.Host.CreateHome("Sonradan"); k.Host.Vault.Set("a", "yeni"); var safety = await k.Host.RestoreAsync(b.Path); Assert.Equal(h.Id, Assert.Single(k.Host.Store.Homes()).Id); Assert.Equal("gizli", k.Host.Vault.Get("a")); Assert.True(File.Exists(safety));
        var bad = Path.Combine(k.Folder, "bozuk.hgbak"); var bytes = File.ReadAllBytes(b.Path); for (var i = 200; i < 260; i++) bytes[i] ^= 0x55; File.WriteAllBytes(bad, bytes); await Assert.ThrowsAnyAsync<Exception>(() => k.Host.RestoreAsync(bad)); File.WriteAllText(bad, "metin"); await Assert.ThrowsAsync<InvalidDataException>(() => k.Host.RestoreAsync(bad)); Assert.Single(k.Host.Store.Homes()); for (var i = 0; i < 4; i++) { k.Host.Backups.Create(Path.Combine(k.Host.Backups.Folder, $"HomeGuard-otomatik-{i}.hgbak"), true); } k.Host.Backups.Prune(2); Assert.Equal(2, k.Host.Backups.List().Count(x => x.Automatic));
    }

    [Fact(DisplayName = "43 Parola ve belirteç veritabanında, yedekte ve günlükte düz metin değildir")]
    public async Task Secrets()
    {
        const string secret = "S3cr3t-Tok3n-ÇĞ"; await using var k = new Kit(); k.Home(); k.Host.Vault.Set("integration:1:token", secret); k.Host.Log.Error($"token={secret} Authorization: Bearer {secret}abcdef rtsp://admin:{secret}@10.0.0.2/x"); k.Host.Backups.Create(); await k.RestartAsync(); Assert.Equal(secret, k.Host.Vault.Get("integration:1:token")); await k.Host.DisposeAsync();
        foreach (var f in Directory.GetFiles(k.Folder, "*", SearchOption.AllDirectories)) { var raw = File.ReadAllBytes(f); Assert.True(raw.AsSpan().IndexOf(Encoding.UTF8.GetBytes(secret)) < 0, f); } Assert.Equal("password=***", FileLog.Redact("password=abc123")); await k.RestartAsync(); k.Host.Vault.Remove("integration:1:"); Assert.Null(k.Host.Vault.Get("integration:1:token"));
    }

    [Fact(DisplayName = "Güvenlik puanı şeffaf: ölçülemeyen sayılmaz, tanınmayan cihaz 'sorun' değil 'uyarı'dır")]
    public void Score()
    {
        var d = new Device { Id = 1, Name = "x", Known = false, Status = DeviceStatus.Online }; SecurityContext C(params DeviceServicePort[] p) => new([d], p, [System.Net.IPAddress.Parse("1.1.1.1")], false, 0, null, "WPA2-Personal", false, null, [], 0, DateTime.UtcNow); var a = SecurityService.Evaluate(C(), DateTime.UtcNow); Assert.Equal(CheckState.Warning, a.Checks.First(c => c.Id == "unknown-devices").State); Assert.Equal((int)Math.Round((a.Possible - 7.5) / a.Possible * 100), a.Score);
        var b = SecurityService.Evaluate(C(new DeviceServicePort { DeviceId = 1, Port = 23, Service = "Telnet" }), DateTime.UtcNow); Assert.Equal(CheckState.Fail, b.Checks.First(c => c.Id == "telnet").State); Assert.True(b.Score < a.Score); var none = SecurityService.Evaluate(new([], [], [], null, null, null, null, false, null, [], 0, null), DateTime.UtcNow); Assert.Null(none.Score);
    }

    [Fact(DisplayName = "50 Yeniden başlatma: ayarlar ve kayıtlar korunur; bozuk ayar varsayılana döner")]
    public async Task Restart() { await using var k = new Kit(); var h = k.Home(); k.Host.Settings.Current.Theme = "light"; k.Host.Settings.Current.For(NotificationKind.NewDevice).Email = true; k.Host.Settings.Save(); await k.RestartAsync(); Assert.Equal("light", k.Host.Settings.Current.Theme); Assert.True(k.Host.Settings.Current.For(NotificationKind.NewDevice).Email); Assert.Equal(h.Id, k.Host.ActiveHome!.Id); k.Host.Store.Set("app", "{bozuk"); await k.RestartAsync(); Assert.Equal("dark", k.Host.Settings.Current.Theme); }

    [Fact(DisplayName = "49 Hızlandırılmış uzun çalışma: 30 günlük ölçüm, sınırlı veritabanı")]
    public async Task LongRun()
    {
        await using var k = new Kit(); k.Home(); k.Host.Monitor.EnsureDefaults("192.168.50.254"); k.Host.Settings.Current.MonitorSeconds = 300; for (var i = 0; i < 8640; i++) { if (i % 12 == 0) await k.Host.Monitor.RunOnceAsync(); k.Clock.Advance(TimeSpan.FromMinutes(5)); if (i % 1440 == 0) k.Host.Retention.Run(k.Host.Settings.Current, k.Clock.UtcNow); }
        Assert.True(new FileInfo(k.Host.Database.FilePath).Length < 5_000_000); Assert.True(k.Host.Monitor.InternetUp); Assert.Empty(k.Host.Store.Outages(DateTime.UnixEpoch, k.Clock.UtcNow));
    }
}
