using System.Text.Json;
using HomeGuard.Automation;
using HomeGuard.Core;
using HomeGuard.DeviceAdapters;
using HomeGuard.DeviceRegistry;
using HomeGuard.HomeAssistant;
using HomeGuard.Mqtt;
using HomeGuard.NetworkDiscovery;
using HomeGuard.NetworkMonitoring;
using HomeGuard.Notifications;
using HomeGuard.Onvif;
using HomeGuard.Reporting;
using HomeGuard.RouterIntegrations;
using HomeGuard.Scheduler;
using HomeGuard.Security;
using HomeGuard.SmartHome;
using HomeGuard.Storage;

namespace HomeGuard.Runtime;

public sealed record HostOptions(string DataFolder)
{
    public required ISecretProtector Protector { get; init; } public string Executable { get; init; } = "HomeGuard.exe"; public IClock Clock { get; init; } = new SystemClock();
    public INetworkAdapters? Adapters { get; init; } public IArpSource? Arp { get; init; } public INetworkScanner? Scanner { get; init; } public IProber? Prober { get; init; } public IWindowsTasks? WindowsTasks { get; init; } public IMailer? Mailer { get; init; } public string? SpeedTestUrl { get; init; } public string? RecordingFolder { get; init; }
}

/// <summary>Zamanlanmış görevin ayrıntıları (JSON).</summary>
public sealed class TaskPayload { public long? DeviceId { get; set; } public long? GroupId { get; set; } public CommandKind Command { get; set; } public double? Number { get; set; } public string Text { get; set; } = ""; public long? RuleId { get; set; } public ReportKind Report { get; set; } public string Format { get; set; } = "pdf"; }

/// <summary>Bütün modülleri birbirine bağlayan bileşim kökü. Arayüzsüz de çalışır (testler ve arka plan görevleri).</summary>
public sealed class HomeGuardHost : IAsyncDisposable, IServiceCaller
{
    private readonly List<IDisposable> _subscriptions = []; private CancellationTokenSource? _stop; private readonly List<Task> _loops = []; private readonly SemaphoreSlim _scan = new(1, 1); private PresenceService? _presence;
    public string DataFolder { get; } public IClock Clock { get; } public FileLog Log { get; } public EventBus Bus { get; } public Database Database { get; } public Store Store { get; } public SettingsService Settings { get; } public SecretVault Vault { get; } public ActivityLog Activity { get; } public DeviceRegistryService Registry { get; }
    public INetworkAdapters Adapters { get; } public IArpSource Arp { get; } public INetworkScanner Scanner { get; } public MonitorService Monitor { get; } public Prober Prober { get; } = new(); public SpeedTest Speed { get; } public RouterService Router { get; } public SmartHomeService SmartHome { get; } public CameraService Cameras { get; }
    public NotificationService Notifications { get; } public IMailer Mailer { get; } public AutomationEngine Automation { get; } public SchedulerService Scheduler { get; } public SecurityService Security { get; } public ReportService Reports { get; } public BackupService Backups { get; } public Retention Retention { get; } public DemoHome Demo { get; }
    public bool IsScanning => _scan.CurrentCount == 0;

    public HomeGuardHost(HostOptions o)
    {
        DataFolder = o.DataFolder; Directory.CreateDirectory(DataFolder); Clock = o.Clock; Log = new FileLog(Path.Combine(DataFolder, "Gunlukler")); Bus = new EventBus(Log); Database = new Database(Path.Combine(DataFolder, "homeguard.db")); Store = new Store(Database); Settings = new SettingsService(Store); Vault = new SecretVault(Database, o.Protector, Log);
        Activity = new ActivityLog(Store, Bus, Clock); Registry = new DeviceRegistryService(Store, Bus, Activity, Clock); Adapters = o.Adapters ?? new SystemNetworkAdapters(); Arp = o.Arp ?? new SystemArp(); Scanner = o.Scanner ?? new NetworkScanner(Arp, Log);
        Monitor = new MonitorService(Store, o.Prober ?? Prober, Bus, Activity, Settings, Clock, Log); Speed = o.SpeedTestUrl is null ? new SpeedTest() : new SpeedTest(o.SpeedTestUrl, TimeSpan.FromSeconds(1.5)); Router = new RouterService(Adapters, Arp, Settings, Vault, Activity, Log);
        SmartHome = new SmartHomeService(Store, Store, Registry, Create, Vault, Bus, Activity, Settings, Clock, Log); Cameras = new CameraService(Store, Vault, Bus, Activity, Clock, Log, o.RecordingFolder ?? Path.Combine(DataFolder, "Kayitlar")); Mailer = o.Mailer ?? new SmtpMailer(); Notifications = new NotificationService(Store, Settings, Bus, Mailer, Vault, Clock, Log);
        Automation = new AutomationEngine(Store, Store, Registry.Find, SmartHome, Notifications, this, () => Monitor.InternetUp, Bus, Activity, Clock, Log); Scheduler = new SchedulerService(Store, ExecuteAsync, o.WindowsTasks ?? new WindowsTasks(o.Executable, Log), Activity, Clock, Log); Security = new SecurityService(Store, Notifications, Clock);
        Reports = new ReportService(new ReportBuilder(Store, Store, Store, Store, Store, Store), Store, Path.Combine(DataFolder, "Raporlar")); Backups = new BackupService(Database, Path.Combine(DataFolder, "Yedekler"), Log); Retention = new Retention(Database); Demo = new DemoHome(this);
    }

    /// <summary>Her entegrasyon türü kendi adaptörüne bağlanır; yeni bir marka eklemek burada tek satırdır.</summary>
    private ISmartIntegration Create(IntegrationRecord r) => r.Type switch
    {
        "home_assistant" => new HomeAssistantIntegration(r, Vault, Log), "mqtt" => new MqttIntegration(r, Vault, Store, Log), "hue" => new HueIntegration(r, Vault, Log), "shelly" => new ShellyIntegration(r, Vault), "esphome" => new EspHomeIntegration(r, Vault), DemoHome.IntegrationType => new DemoIntegration(r),
        _ => throw new IntegrationException(L.T("Bilinmeyen entegrasyon türü: {0}", r.Type), LinkState.NotConfigured)
    };

    // ---------- homes ----------
    public Home? ActiveHome => Store.Homes() is { Count: > 0 } all ? all.FirstOrDefault(h => h.Id == Settings.Current.ActiveHomeId) ?? all[0] : null;
    public Home CreateHome(string name, IEnumerable<(string Floor, int Level, string[] Rooms)>? floors = null)
    {
        var home = new Home { Name = name.Trim(), CreatedAt = Clock.UtcNow }; Store.Save(home); var order = 0;
        foreach (var (floor, level, rooms) in floors ?? [(L.T("Zemin kat"), 0, [])]) { var f = new Floor { HomeId = home.Id, Name = floor, Level = level }; Store.Save(f); foreach (var r in rooms) { var (icon, color) = RoomLook(r); Store.Save(new Room { FloorId = f.Id, Name = r, Icon = icon, Color = color, SortOrder = order++ }); } }
        Settings.Current.ActiveHomeId = home.Id; Settings.Save(); return home;
    }
    public static (string Icon, string Color) RoomLook(string name) => name.ToLower(L.Turkish) switch { "salon" or "oturma odası" => ("Sofa", "#8EA2FF"), "mutfak" => ("CookingPot", "#F2A65A"), "yatak odası" => ("BedDouble", "#B69CFF"), "banyo" => ("Bath", "#6CC5E8"), "çocuk odası" => ("Baby", "#FF9FB2"), "çalışma odası" => ("Monitor", "#7ED0A8"), "koridor" => ("DoorOpen", "#C9B79C"), "balkon" or "bahçe" => ("Trees", "#8FCB7E"), "garaj" => ("Car", "#A9B0C8"), _ => ("Square", "#8EA2FF") };

    // ---------- network scan ----------
    public bool IsApproved(Subnet range) => Settings.Current.ApprovedNetworks.Any(a => Subnet.TryParse(a.Range, out var s) && s.Contains(range));
    /// <summary>Kullanıcının "bu ağ bana ait ya da yönetme yetkim var" onayı.</summary>
    public void Approve(AdapterInfo adapter, Subnet range) { if (ScanScope.Validate(adapter, range) is { } refusal) throw new InvalidOperationException(refusal); if (IsApproved(range)) return; Settings.Current.ApprovedNetworks.Add(new ApprovedNetwork { Range = range.ToString(), GatewayMac = adapter.Gateway is null ? null : Arp.Table().GetValueOrDefault(adapter.Gateway), At = Clock.UtcNow }); Settings.Save(); Activity.Add(EventCategory.Network, L.T("Ağ taraması için onay verildi"), range.ToString()); }

    public async Task<(NetworkScan Scan, MergeSummary Merge)> ScanAsync(AdapterInfo adapter, Subnet range, IProgress<ScanProgress>? progress, CancellationToken ct, bool? ports = null)
    {
        if (ActiveHome is not { } home) throw new InvalidOperationException(L.T("Önce bir ev oluşturun.")); if (home.IsDemo) throw new InvalidOperationException(L.T("Demo evinde gerçek ağ taranmaz. Üstteki ev seçiciden kendi evinize geçin."));
        if (!IsApproved(range)) throw new InvalidOperationException(L.T("{0} aralığını taramak için önce onay vermelisiniz.", range)); if (!await _scan.WaitAsync(0, ct)) throw new InvalidOperationException(L.T("Zaten bir tarama sürüyor."));
        var scan = new NetworkScan { StartedAt = Clock.UtcNow, Range = range.ToString(), InterfaceName = adapter.Name, Outcome = L.T("Sürüyor") };
        try
        {
            Store.Save(scan); var first = !Registry.InHome(home.Id).Any(d => !d.IsSmart);
            var result = await Scanner.ScanAsync(new ScanOptions(adapter, range) { Concurrency = Settings.Current.ScanConcurrency, CheckPorts = ports ?? Settings.Current.ScanPorts }, progress, ct);
            var merge = Registry.Apply(home.Id, result.Hosts, announce: !first); if (first && merge.Added > 1) Notifications.Notify(NotificationKind.NewDevice, Severity.Info, L.T("İlk tarama tamamlandı"), L.T("{0} cihaz bulundu. Tanıdıklarınızı işaretleyin; sonraki taramalarda yalnızca yeni cihazlar bildirilir.", merge.Added), "first-scan");
            scan.HostsProbed = result.Probed; scan.DevicesFound = result.Hosts.Count; scan.NewDevices = merge.Added; scan.Methods = string.Join(", ", result.Methods); scan.Outcome = result.Cancelled ? L.T("İptal edildi") : L.T("Tamamlandı"); return (scan, merge);
        }
        catch (Exception e) { scan.Outcome = L.T("Başarısız"); Log.Error("Ağ taraması başarısız", e); throw; }
        finally { scan.FinishedAt = Clock.UtcNow; Store.Save(scan); _scan.Release(); Bus.Publish(new ScanFinished(scan)); Activity.Add(EventCategory.Network, L.T("Ağ taraması: {0}", scan.Outcome), L.T("{0} · {1} cihaz, {2} yeni", scan.Range, scan.DevicesFound, scan.NewDevices)); }
    }
    /// <summary>Otomatik ve zamanlanmış taramalar yalnızca daha önce onaylanmış ve şu anda bağlı olunan ağda çalışır.</summary>
    public async Task<string> ScanApprovedAsync(CancellationToken ct)
    {
        var a = Adapters.Primary() ?? throw new InvalidOperationException(L.T("Etkin ağ bağlantısı yok.")); var range = Settings.Current.ApprovedNetworks.Select(n => Subnet.TryParse(n.Range, out var s) ? s : default).FirstOrDefault(s => s.Prefix > 0 && a.Subnet.Contains(s));
        if (range.Prefix == 0) throw new InvalidOperationException(L.T("Bağlı olduğunuz {0} ağı için tarama onayı verilmemiş.", a.Subnet)); var (scan, merge) = await ScanAsync(a, range, null, ct); return L.T("{0} cihaz, {1} yeni", scan.DevicesFound, merge.Added);
    }

    // ---------- security ----------
    public SecurityReport CheckSecurity()
    {
        var a = Adapters.Primary(); var wifi = Wifi.Current(out var reason); var home = ActiveHome; var router = Router.Last;
        return Security.Run(new SecurityContext(home is null ? [] : Registry.InHome(home.Id), Store.Ports(), a?.Dns ?? [], router?.UpnpEnabled, router?.Forwards?.Count(f => f.Enabled), router?.Firmware, wifi?.Security, wifi?.SecurityIsWeak == true, reason, [.. Store.Integrations().Where(i => i.HomeId == home?.Id)], Store.Outages(Clock.UtcNow.AddDays(-7), Clock.UtcNow).Count, Store.Scans(1).FirstOrDefault(s => s.DevicesFound > 0)?.FinishedAt));
    }

    // ---------- tasks & service calls ----------
    public static TaskPayload Payload(ScheduledTask t) { try { return JsonSerializer.Deserialize<TaskPayload>(t.PayloadJson, SettingsService.Json) ?? new(); } catch (JsonException) { return new(); } }
    public async Task<string> ExecuteAsync(ScheduledTask t, CancellationToken ct)
    {
        var p = Payload(t); var source = L.T("Görev: {0}", t.Name);
        switch (t.Kind)
        {
            case TaskKind.NetworkScan: return await ScanApprovedAsync(ct);
            case TaskKind.Backup: { var b = Backups.Create(automatic: true); Backups.Prune(Settings.Current.BackupKeep); Settings.Current.LastBackupAt = Clock.UtcNow; Settings.Save(); return L.T("Yedek alındı: {0}", Path.GetFileName(b.Path)); }
            case TaskKind.Report: { if (ActiveHome is not { } home) throw new InvalidOperationException(L.T("Önce bir ev oluşturun.")); var now = Clock.UtcNow; var r = Reports.Export(Reports.Build(p.Report, home.Id, now - ReportNames.DefaultPeriod(p.Report), now), p.Format); return L.T("Rapor oluşturuldu: {0}", Path.GetFileName(r.FilePath)); }
            case TaskKind.SpeedTest: { if (!Settings.Current.SpeedTestConsent) throw new InvalidOperationException(L.T("Hız testi için önce Ağ İzleme sayfasında onay verin.")); var s = await Speed.RunAsync(null, ct); Store.AddSpeed(s); return $"↓ {s.DownloadMbps:0.#} / ↑ {s.UploadMbps:0.#} Mb/s"; }
            case TaskKind.RunAutomation: { var run = p.RuleId is { } id ? await Automation.RunNowAsync(id, source, ct: ct) : null; return run?.Outcome ?? throw new InvalidOperationException(L.T("Otomasyon bulunamadı.")); }
            case TaskKind.DeviceCommand: { var r = await SmartHome.SendAsync(p.DeviceId ?? 0, new(p.Command, p.Number, p.Text.Length > 0 ? p.Text : null), source, ct: ct); return r.Outcome == CommandOutcome.Failed ? throw new InvalidOperationException(r.Message) : Labels.Of(r.Outcome); }
            default: { var r = await SmartHome.SendGroupAsync(Store.GroupMembers().Where(m => m.GroupId == p.GroupId).Select(m => m.DeviceId), new(p.Command, p.Number, p.Text.Length > 0 ? p.Text : null), source, ct: ct); return r.Items.Count == 0 ? throw new InvalidOperationException(L.T("Grupta bu komutu destekleyen cihaz yok.")) : r.Summary; }
        }
    }
    public async Task CallAsync(long integrationId, string target, string payload, CancellationToken ct)
    {
        switch (SmartHome.Find(integrationId)) { case MqttIntegration m: await m.PublishAsync(target, payload, payload.TrimStart().StartsWith('{'), ct: ct); break; case HomeAssistantIntegration h: await h.CallServiceAsync(target, payload, ct); break; case null: throw new IntegrationException(L.T("Entegrasyon bağlı değil; komut gönderilmedi.")); default: throw new IntegrationException(L.T("Bu entegrasyon serbest servis çağrısını desteklemiyor."), LinkState.Connected); }
    }

    // ---------- life cycle ----------
    public void Start()
    {
        if (_stop is not null) return; _stop = new(); var ct = _stop.Token; Log.Info($"HomeGuard {AppInfo.Version} başladı (şema {Database.SchemaVersion})");
        Demo.Refresh(); var primary = Adapters.Primary(); Monitor.EnsureDefaults(primary?.Gateway?.ToString()); Monitor.Start(); SmartHome.Start(); Automation.Start(); Scheduler.Start(); Cameras.Start();
        _presence = new PresenceService(() => [.. Registry.All.Where(d => d is { IsSmart: false, IsDemo: false, Monitor: true, Ip: not null } && System.Net.IPAddress.TryParse(d.Ip, out var ip) && Adapters.Primary() is { } a && a.Subnet.Contains(ip) && IsApproved(Subnet.Of(ip, 32)))], IsThereAsync, (id, on) => Registry.ReportPresence(id, on), () => TimeSpan.FromSeconds(Math.Clamp(Settings.Current.DevicePollSeconds, 20, 3600)), Log); _presence.Start();
        _loops.Add(LoopAsync("Bakım", TimeSpan.FromMinutes(1), () => { Registry.CheckMissing(TimeSpan.FromMinutes(Math.Max(5, Settings.Current.OfflineAfterMinutes))); Housekeeping(); return Task.CompletedTask; }, ct));
        _loops.Add(LoopAsync("Otomatik tarama", TimeSpan.FromMinutes(1), async () => { var s = Settings.Current; if (!s.AutoScan || ActiveHome is null or { IsDemo: true } || s.ApprovedNetworks.Count == 0 || IsScanning) return; var last = Store.Scans(1).FirstOrDefault()?.StartedAt; if (last is null || Clock.UtcNow - last > TimeSpan.FromMinutes(Math.Max(5, s.AutoScanMinutes))) try { await ScanApprovedAsync(ct); } catch (InvalidOperationException) { } }, ct));
    }
    private async Task<bool> IsThereAsync(Device d, CancellationToken ct)
    {
        var ip = System.Net.IPAddress.Parse(d.Ip!); if (Adapters.Primary() is { } a) { if (a.Ip.Equals(ip)) return true; if (Arp.Resolve(ip, a.Ip) is { } mac) return d.Mac is null || mac == d.Mac; } // another device may have taken over the address
        return await NetworkScanner.PingAsync(ip, 1000, ct) is not null;
    }
    private DateTime _lastRetention;
    private void Housekeeping()
    {
        var now = Clock.UtcNow; if (now - _lastRetention > TimeSpan.FromHours(12)) { _lastRetention = now; Retention.Run(Settings.Current, now); }
        if (Settings.Current.AutoBackup && ActiveHome is not null && (Settings.Current.LastBackupAt is not { } last || now - last > TimeSpan.FromDays(1))) { Settings.Current.LastBackupAt = now; Settings.Save(); Backups.Create(automatic: true); Backups.Prune(Settings.Current.BackupKeep); }
    }
    private Task LoopAsync(string name, TimeSpan every, Func<Task> work, CancellationToken ct) => Task.Run(async () => { using var timer = new PeriodicTimer(every); try { do { try { await work(); } catch (Exception e) when (e is not OperationCanceledException) { Log.Error($"{name} başarısız", e); } } while (await timer.WaitForNextTickAsync(ct)); } catch (OperationCanceledException) { } }, ct);

    /// <summary>Yedek geri yüklendikten sonra bellekteki her şeyi tazeler.</summary>
    public async Task<string> RestoreAsync(string file)
    {
        foreach (var r in Store.Integrations()) await SmartHome.SuspendAsync(r.Id);
        try { return Backups.Restore(file); } finally { Settings.Reload(); Registry.Reload(); Automation.Reload(); SmartHome.Start(); }
    }

    /// <summary>Uygulama kapalıyken Windows Görev Zamanlayıcı'nın başlattığı tek görev.</summary>
    public async Task<int> RunTaskHeadlessAsync(long id, CancellationToken ct)
    {
        var t = Store.Tasks().FirstOrDefault(x => x.Id == id); if (t is not { Enabled: true }) return 2;
        if (t.Kind is TaskKind.DeviceCommand or TaskKind.GroupCommand or TaskKind.RunAutomation) { Automation.Start(withTimer: false); SmartHome.Start(); var until = DateTime.UtcNow.AddSeconds(20); while (DateTime.UtcNow < until && Store.Integrations().Any(i => i.Enabled && SmartHome.LinkOf(i) is LinkState.Connecting or LinkState.Disconnected)) await Task.Delay(250, ct); await Task.Delay(500, ct); }
        await Scheduler.RunAsync(t, ct); return t.LastOutcome?.StartsWith(L.T("Başarısız: {0}", "")) == true ? 1 : 0;
    }

    public async ValueTask DisposeAsync()
    {
        if (_stop is not null) await _stop.CancelAsync(); foreach (var l in _loops) try { await l; } catch (OperationCanceledException) { }
        await Scheduler.DisposeAsync(); await Automation.DisposeAsync(); if (_presence is not null) await _presence.DisposeAsync(); await Monitor.DisposeAsync(); await Cameras.DisposeAsync(); await SmartHome.DisposeAsync(); Notifications.Dispose(); foreach (var s in _subscriptions) s.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Log.Info("HomeGuard kapandı"); _stop = null;
    }
}
