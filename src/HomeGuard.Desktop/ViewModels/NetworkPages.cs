using System.Windows.Threading;
using HomeGuard.Desktop.Controls;
using HomeGuard.NetworkDiscovery;
using HomeGuard.NetworkMonitoring;
using HomeGuard.RouterIntegrations;

namespace HomeGuard.Desktop.ViewModels;

public sealed record DeviceRow(Device D, string RoomName, SupportLevel Support)
{
    public string Name => D.DisplayName; public string Icon => KindIcon.Of(D.Kind); public string Kind => Labels.Of(D.Kind) + (D.KindIsGuess ? " ?" : ""); public string Address => D.Ip ?? "—"; public string Vendor => $"{D.Vendor}".Trim() is { Length: > 0 } v ? v : "—"; public string Seen => LocalTime.Text(D.LastSeen); public DeviceStatus Status => D.Status; public bool Known => D.Known; public bool Favorite => D.Favorite; public bool IsDemo => D.IsDemo;
    public bool Equals(DeviceRow? o) => o is not null && D.Id == o.D.Id && (Name, RoomName, Support, Address, Vendor, Seen, Kind) == (o.Name, o.RoomName, o.Support, o.Address, o.Vendor, o.Seen, o.Kind) && Snapshot == o.Snapshot; public override int GetHashCode() => D.Id.GetHashCode(); private (DeviceStatus, bool, bool) Snapshot { get; } = (D.Status, D.Known, D.Favorite);
}

public sealed partial class DevicesViewModel(Context c) : PageViewModel(c)
{
    public ObservableCollection<DeviceRow> Rows { get; } = []; public string[] Filters { get; } = ["Tümü", "Çevrimiçi", "Çevrimdışı", "Tanınmayan", "Favoriler", "Akıllı", "Ağ"];
    [ObservableProperty] public partial string Filter { get; set; } = "Tümü"; [ObservableProperty] public partial string Search { get; set; } = "";
    [ObservableProperty] public partial DeviceRow? Selected { get; set; } [ObservableProperty] public partial DeviceDetail? Detail { get; set; } [ObservableProperty] public partial string CountText { get; set; } = ""; [ObservableProperty] public partial bool IsEmpty { get; set; }
    private long _wanted; private bool _sync;
    public override void Receive(object a) { _wanted = (long)a; Filter = "Tümü"; Search = ""; }
    protected override void Subscribe() { RefreshOn<DevicesChanged>(); RefreshOn<DeviceStatusChanged>(); On<EntityStateChanged>(e => { if (Detail?.Tile?.Id == e.Device.Id) Detail.Tile.Update(e.Device); }); }
    public override Task RefreshAsync()
    {
        if (Host.ActiveHome is not { } h) return Task.CompletedTask; var rooms = Host.Store.Rooms(h.Id).ToDictionary(r => r.Id, r => r.Name); var links = Host.Store.Integrations().ToDictionary(i => i.Id, Host.SmartHome.LinkOf); var all = Host.Registry.InHome(h.Id); var q = Search.Trim();
        var rows = all.Where(d => Filter switch { "Çevrimiçi" => d.Status == DeviceStatus.Online, "Çevrimdışı" => d.Status == DeviceStatus.Offline, "Tanınmayan" => !d.Known, "Favoriler" => d.Favorite, "Akıllı" => d.IsSmart, "Ağ" => !d.IsSmart, _ => true }).Where(d => q.Length == 0 || $"{d.DisplayName} {d.Ip} {d.Mac} {d.Vendor} {d.Model} {d.Hostname} {d.Tags} {Labels.Of(d.Kind)}".Contains(q, StringComparison.CurrentCultureIgnoreCase))
            .Select(d => new DeviceRow(d, d.RoomId is { } r && rooms.TryGetValue(r, out var n) ? n : "—", DeviceRegistry.DeviceRegistryService.SupportOf(d, d.IntegrationId is { } i && links.TryGetValue(i, out var l) ? l : null, IntegrationCatalog.SuggestFor(d) is not null && all.All(x => x.LinkedDeviceId != d.Id)))).ToList();
        var id = _wanted > 0 ? _wanted : Selected?.D.Id ?? 0; _sync = true; Rows.Sync(rows); Selected = Rows.FirstOrDefault(r => r.D.Id == id); _sync = false; if (_wanted > 0 || (Detail is not null && Selected is null)) Open(Selected?.D.Id); _wanted = 0; CountText = L.T("{0} / {1} cihaz", rows.Count, all.Count); IsEmpty = rows.Count == 0; return Task.CompletedTask;
    }
    partial void OnSelectedChanged(DeviceRow? value) { if (!_sync && value is not null) Open(value.D.Id); } partial void OnFilterChanged(string value) => MarkNow(); partial void OnSearchChanged(string value) => MarkNow(); private void MarkNow() { if (IsActive) _ = RefreshAsync(); }
    private void Open(long? id) => Detail = id is { } i && Host.Registry.Find(i) is { } d ? new DeviceDetail(Ctx, d, () => { }) : null;
    [RelayCommand] private void CloseDetail() { Detail = null; Selected = null; }
    [RelayCommand] private void KnowAll() { var list = Host.Registry.InHome(Host.ActiveHome!.Id).Where(d => !d.Known).ToList(); if (list.Count == 0) { Ui.Notify(L.T("Bütün cihazlar zaten tanınıyor."), ToastKind.Info); return; } if (!Ui.Confirm(L.T("Hepsini tanıdık işaretle"), L.T("{0} cihaz tanıdık olarak işaretlenecek. Listeyi gözden geçirdiğinizden emin olun.", list.Count))) return; foreach (var d in list) { d.Known = true; Host.Registry.Save(d); } }
    [RelayCommand] private void AddManual() { var d = new ManualDeviceDialog(Ctx); if (Ui.ShowDialog(d)) Ctx.Navigator.Go("devices", d.Id); }
    [RelayCommand] private void Groups() => Ui.ShowDialog(new GroupsDialog(Ctx)); [RelayCommand] private void Scan() => Ctx.Navigator.Go("discovery");
}

public sealed partial class ManualDeviceDialog : DialogViewModel
{
    public ManualDeviceDialog(Context c) : base(c) { Title = L.T("Cihaz ekle"); Kinds = [.. Enum.GetValues<DeviceKind>().Select(k => new Option<DeviceKind>(Labels.Of(k), k)).OrderBy(k => k.Name)]; Kind = Kinds.First(k => k.Value == DeviceKind.Other); }
    public long Id { get; private set; } public List<Option<DeviceKind>> Kinds { get; } [ObservableProperty] public partial string Name { get; set; } = ""; [ObservableProperty] public partial string Ip { get; set; } = ""; [ObservableProperty] public partial string MacText { get; set; } = ""; [ObservableProperty] public partial Option<DeviceKind> Kind { get; set; }
    [RelayCommand] private Task Ok() => Save(_ =>
    {
        if (Name.Trim().Length == 0) throw new InvalidOperationException(L.T("Cihaza bir ad verin.")); if (Ip.Trim().Length > 0 && (!System.Net.IPAddress.TryParse(Ip.Trim(), out var ip) || !Net.IsPrivate(ip))) throw new InvalidOperationException(L.T("Geçerli bir yerel IP adresi yazın.")); var mac = Mac.Normalize(MacText); if (MacText.Trim().Length > 0 && mac is null) throw new InvalidOperationException(L.T("MAC adresi geçersiz. Örnek: A4:C1:38:00:00:01"));
        var d = new Device { HomeId = Host.ActiveHome!.Id, IsDemo = Host.ActiveHome.IsDemo, Name = Name.Trim(), Ip = Ip.Trim().Length > 0 ? Ip.Trim() : null, Mac = mac, Kind = Kind.Value, Known = true, DiscoverySources = L.T("Elle eklendi") }; Host.Registry.Save(d); Id = d.Id; return Task.CompletedTask;
    });
}

public sealed partial class Pick(string name, string detail, long id, bool on) : ObservableObject { public string Name { get; } = name; public string Detail { get; } = detail; public long Id { get; } = id; [ObservableProperty] public partial bool IsOn { get; set; } = on; }
public sealed partial class GroupsDialog : DialogViewModel
{
    public GroupsDialog(Context c) : base(c) { Title = L.T("Cihaz grupları"); Width = 760; Load(null); }
    public ObservableCollection<DeviceGroup> Groups { get; } = []; public ObservableCollection<Pick> Members { get; } = []; [ObservableProperty] public partial DeviceGroup? Selected { get; set; } [ObservableProperty] public partial string? Result { get; set; }
    private void Load(long? id) { Groups.Clear(); foreach (var g in Host.Store.Groups(Host.ActiveHome!.Id)) Groups.Add(g); Selected = Groups.FirstOrDefault(g => g.Id == id) ?? Groups.FirstOrDefault(); }
    partial void OnSelectedChanged(DeviceGroup? value) { Members.Clear(); Result = null; if (value is null) return; var ids = Host.Store.GroupMembers().Where(m => m.GroupId == value.Id).Select(m => m.DeviceId).ToHashSet(); foreach (var d in Host.Registry.InHome(value.HomeId).OrderByDescending(d => d.IsSmart)) { var p = new Pick(d.DisplayName, Labels.Of(d.Kind), d.Id, ids.Contains(d.Id)); p.PropertyChanged += (_, _) => Host.Store.Save(value, Members.Where(m => m.IsOn).Select(m => m.Id)); Members.Add(p); } }
    [RelayCommand] private void Add() { if (Ui.Prompt(L.T("Yeni grup"), L.T("Grup adı"), L.T("Oluştur")) is { } n) Load(Host.Store.Save(new DeviceGroup { HomeId = Host.ActiveHome!.Id, Name = n }, [])); }
    [RelayCommand] private void Delete() { if (Selected is { } g && Ui.Confirm(L.T("Grubu sil"), L.T("{0} silinecek; cihazlar etkilenmez.", g.Name), L.T("Sil"), true)) { Host.Store.DeleteGroup(g.Id); Load(null); } }
    private async Task Send(CommandKind k) { HomeGuard.Core.GroupCommandResult? r = null; if (await Run(async ct => r = await Host.SmartHome.SendGroupAsync([.. Members.Where(m => m.IsOn).Select(m => m.Id)], new(k), L.T("Grup komutu"), ct: ct))) Result = r!.Items.Count == 0 ? L.T("Grupta bu komutu destekleyen cihaz yok.") : r.Summary; }
    [RelayCommand] private Task TurnOn() => Send(CommandKind.TurnOn); [RelayCommand] private Task TurnOff() => Send(CommandKind.TurnOff);
}

public sealed partial class MapViewModel(Context c) : PageViewModel(c)
{
    [ObservableProperty] public partial IReadOnlyList<MapNode>? Nodes { get; set; } [ObservableProperty] public partial MapNode? Router { get; set; } [ObservableProperty] public partial bool? InternetUp { get; set; } [ObservableProperty] public partial long SelectedId { get; set; } [ObservableProperty] public partial DeviceDetail? Detail { get; set; } [ObservableProperty] public partial bool IsEmpty { get; set; }
    protected override void Subscribe() { RefreshOn<DevicesChanged>(); RefreshOn<DeviceStatusChanged>(); RefreshOn<InternetChanged>(); }
    public override Task RefreshAsync()
    {
        if (Host.ActiveHome is not { } h) return Task.CompletedTask; var rooms = Host.Store.Rooms(h.Id).ToDictionary(r => r.Id, r => r.Name); var net = Host.Registry.InHome(h.Id).Where(d => !d.IsSmart).ToList(); var gw = Host.Adapters.Primary()?.Gateway?.ToString(); var router = net.FirstOrDefault(d => d.Kind == DeviceKind.Router && (h.IsDemo || d.Ip == gw)) ?? net.FirstOrDefault(d => d.Kind == DeviceKind.Router);
        MapNode N(Device d) => new(d.Id, d.DisplayName, d.Ip ?? "—", KindIcon.Of(d.Kind), d.Status, d.RoomId is { } r && rooms.TryGetValue(r, out var n) ? n : L.T("Odası seçilmemiş"), d.Known); Router = router is null ? null : N(router); Nodes = [.. net.Where(d => d.Id != router?.Id).OrderBy(d => d.RoomId is null).ThenBy(d => d.RoomId).ThenBy(d => d.DisplayName).Select(N)]; IsEmpty = net.Count == 0; InternetUp = h.IsDemo ? null : Host.Monitor.InternetUp; return Task.CompletedTask;
    }
    [RelayCommand] private void Select(long id) { SelectedId = id; Detail = Host.Registry.Find(id) is { } d ? new DeviceDetail(Ctx, d, () => { }) : null; } [RelayCommand] private void CloseDetail() { Detail = null; SelectedId = 0; } [RelayCommand] private void Scan() => Ctx.Navigator.Go("discovery");
}

public sealed partial class DiscoveryViewModel(Context c) : PageViewModel(c)
{
    private CancellationTokenSource? _stop; public ObservableCollection<AdapterInfo> Adapters { get; } = []; public ObservableCollection<NetworkScan> Scans { get; } = []; public ObservableCollection<DeviceRow> Found { get; } = [];
    [ObservableProperty] public partial AdapterInfo? Adapter { get; set; } [ObservableProperty] public partial string RangeText { get; set; } = ""; [ObservableProperty] public partial string RangeInfo { get; set; } = ""; [ObservableProperty] public partial string? RangeError { get; set; } [ObservableProperty] public partial bool NeedsApproval { get; set; }
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(StartCommand))] public partial bool Approved { get; set; } [ObservableProperty] public partial bool CheckPorts { get; set; } = c.Host.Settings.Current.ScanPorts;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(StartCommand))] public partial bool IsRunning { get; set; } [ObservableProperty] public partial string Phase { get; set; } = ""; [ObservableProperty] public partial double Progress { get; set; } [ObservableProperty] public partial string Outcome { get; set; } = ""; [ObservableProperty] public partial bool IsDemo { get; set; }
    public override Task RefreshAsync() { IsDemo = Host.ActiveHome?.IsDemo == true; if (Adapters.Count == 0 || !IsRunning) { var keep = Adapter?.Id; Adapters.Sync([.. Host.Adapters.All()]); Adapter = Adapters.FirstOrDefault(a => a.Id == keep) ?? Adapters.FirstOrDefault(); } Scans.Sync([.. Host.Store.Scans(12)]); return Task.CompletedTask; }
    protected override void Subscribe() => RefreshOn<ScanFinished>();
    partial void OnAdapterChanged(AdapterInfo? value) { if (value is null) return; var s = value.Subnet.Prefix < 22 ? Subnet.Of(value.Ip, 24) : value.Subnet; RangeText = s.ToString(); Check(); } partial void OnRangeTextChanged(string value) => Check();
    private Subnet? Range => Subnet.TryParse(RangeText, out var s) ? s : null;
    private void Check() { if (Range is not { } r) { RangeError = L.T("Aralığı 192.168.1.0/24 biçiminde yazın."); RangeInfo = ""; } else { RangeError = Adapter is null ? L.T("Etkin ağ bağlantısı yok.") : ScanScope.Validate(Adapter, r); RangeInfo = L.T("{0} – {1} · {2} adres", r.First, r.Last, r.HostCount); NeedsApproval = !Host.IsApproved(r); if (!NeedsApproval) Approved = true; else Approved = false; } StartCommand.NotifyCanExecuteChanged(); }
    private bool CanStart => !IsRunning && Approved && RangeError is null && Range is not null;
    [RelayCommand(CanExecute = nameof(CanStart))] private async Task Start()
    {
        if (IsDemo) { Ui.ShowError(new InvalidOperationException(L.T("Demo evinde gerçek ağ taranmaz. Üstteki ev seçiciden kendi evinize geçin."))); return; } var (a, r) = (Adapter!, Range!.Value); _stop = new(); IsRunning = true; Outcome = ""; Found.Clear(); Progress = 0; Phase = L.T("Başlıyor…"); var p = new Progress<ScanProgress>(x => { Phase = x.Total > 0 ? $"{x.Phase} · {x.Done}/{x.Total} · {L.T("{0} cihaz", x.Found)}" : x.Phase; if (x.Total > 0) Progress = x.Done * 100.0 / x.Total; });
        try { if (NeedsApproval) Host.Approve(a, r); var (scan, merge) = await Task.Run(() => Host.ScanAsync(a, r, p, _stop.Token, CheckPorts)); Outcome = L.T("{0}: {1} cihaz bulundu, {2} tanesi yeni.", scan.Outcome, scan.DevicesFound, merge.Added); foreach (var d in Host.Registry.InHome(Host.ActiveHome!.Id).Where(d => !d.IsSmart && d.LastSeen >= scan.StartedAt).OrderBy(d => d.Known)) Found.Add(new(d, "", SupportLevel.Discovered)); }
        catch (Exception e) { Ui.ShowError(e); } finally { IsRunning = false; Phase = ""; _stop.Dispose(); _stop = null; Check(); await RefreshAsync(); }
    }
    [RelayCommand] private void Stop() { _stop?.Cancel(); Phase = L.T("Durduruluyor…"); } [RelayCommand] private void Open(DeviceRow r) => Ctx.Navigator.Go("devices", r.D.Id);
}

public sealed record TargetRow(MonitorTarget T, string Name, string Method, string Last, string Average, string Loss, bool? Ok, string Detail);
public sealed partial class MonitoringViewModel(Context c) : PageViewModel(c)
{
    public string[] Ranges { get; } = ["1 saat", "6 saat", "24 saat", "7 gün", "30 gün"]; public ObservableCollection<TargetRow> Targets { get; } = []; public ObservableCollection<EventRow> Outages { get; } = []; public ObservableCollection<SpeedResult> Speeds { get; } = []; public ObservableCollection<AdapterInfo> Adapters { get; } = [];
    [ObservableProperty] public partial string Range { get; set; } = "6 saat"; [ObservableProperty] public partial IReadOnlyList<ChartSeries>? Series { get; set; } [ObservableProperty] public partial DateTime From { get; set; } [ObservableProperty] public partial DateTime To { get; set; } [ObservableProperty] public partial TargetRow? Selected { get; set; }
    [ObservableProperty] public partial string PingHost { get; set; } = "1.1.1.1"; [ObservableProperty] public partial string? PingResult { get; set; } [ObservableProperty] public partial string DnsHost { get; set; } = "example.com"; [ObservableProperty] public partial string DnsServer { get; set; } = ""; [ObservableProperty] public partial string? DnsResultText { get; set; }
    [ObservableProperty] public partial string? SpeedText { get; set; } [ObservableProperty] public partial double SpeedProgress { get; set; } [ObservableProperty] public partial bool IsSpeeding { get; set; } [ObservableProperty] public partial WifiInfo? WifiInfo { get; set; } [ObservableProperty] public partial string? WifiReason { get; set; } private CancellationTokenSource? _stop;
    protected override void Subscribe() => RefreshOn<MetricsUpdated>(); partial void OnRangeChanged(string value) { if (IsActive) _ = RefreshAsync(); }
    public override async Task RefreshAsync()
    {
        To = DateTime.UtcNow; From = To - Range switch { "1 saat" => TimeSpan.FromHours(1), "6 saat" => TimeSpan.FromHours(6), "24 saat" => TimeSpan.FromDays(1), "7 gün" => TimeSpan.FromDays(7), _ => TimeSpan.FromDays(30) }; var (from, to) = (From, To); var live = Host.Monitor.Live(); string Ms(double? v) => v is null ? "—" : $"{v.Value.ToString("0.#", L.Culture)} ms";
        var r = await Task.Run(() => (Series: live.Where(l => l.Target.Enabled).Take(4).Select(l => new ChartSeries(l.Target.Name, Reporting.ReportBuilder.Buckets(Host.Store.Metrics(l.Target.Id, from, to), from, to, TimeSpan.FromTicks(Math.Max(TimeSpan.FromSeconds(Math.Max(60, Host.Settings.Current.MonitorSeconds * 2)).Ticks, (to - from).Ticks / 150)), m => m.Average(x => x.LatencyMs)))).Where(s => s.Points.Any(p => p.Value is not null)).ToList(), Out: Host.Store.Outages(to.AddDays(-30), to), Speed: Host.Store.Speeds(to.AddDays(-90), to), Wifi: NetworkMonitoring.Wifi.Current(out var why), why));
        var id = Selected?.T.Id; Targets.Sync([.. live.Select(l => new TargetRow(l.Target, l.Target.Name, $"{Labels.Of(l.Target.Probe)} · {l.Target.Address}{(l.Target.Port > 0 ? $":{l.Target.Port}" : "")}", l.Last is null ? "—" : l.Last.Success ? Ms(l.Last.LatencyMs) : L.T("yanıt yok"), Ms(l.AverageMs), l.Last is null ? "—" : $"%{l.LossPercent:0}", l.Target.Enabled ? l.Last?.Success : null, l.Target.Enabled ? l.Last?.Detail ?? "" : L.T("Durduruldu")))]); Selected = Targets.FirstOrDefault(t => t.T.Id == id); Series = r.Series;
        Outages.Sync([.. r.Out.Take(12).Select(o => new EventRow(LocalTime.Text(o.StartedAt), o.Name, o.EndedAt is null ? L.T("sürüyor") : MonitorService.Text(o.Duration), o.EndedAt is null ? Severity.Critical : Severity.Warning, "WifiOff", false))]); if (Speeds.Count != r.Speed.Count) Speeds.Sync([.. r.Speed.Take(6)]); WifiInfo = r.Wifi; WifiReason = r.why; Adapters.Sync([.. Host.Adapters.All()]);
    }
    [RelayCommand] private async Task AddTarget() { if (Ui.ShowDialog(new TargetDialog(Ctx, new MonitorTarget()))) await RefreshAsync(); } [RelayCommand] private async Task EditTarget(TargetRow r) { if (Ui.ShowDialog(new TargetDialog(Ctx, r.T))) await RefreshAsync(); }
    [RelayCommand] private async Task ToggleTarget(TargetRow r) { r.T.Enabled = !r.T.Enabled; Host.Store.Save(r.T); await RefreshAsync(); } [RelayCommand] private async Task DeleteTarget(TargetRow r) { if (Ui.Confirm(L.T("Hedefi sil"), L.T("{0} ve ölçüm geçmişi silinecek.", r.Name), L.T("Sil"), true)) { Host.Store.DeleteTarget(r.T.Id); Host.Monitor.ResetRole(r.T.Role); await RefreshAsync(); } }
    [RelayCommand] private Task MeasureNow() => Run(ct => Host.Monitor.RunOnceAsync(ct));
    [RelayCommand] private async Task Ping() { PingResult = L.T("Ölçülüyor…"); PingSeries? s = null; if (await Run(async ct => s = await Host.Prober.SeriesAsync(PingHost.Trim(), 10, null, ct))) PingResult = s!.Received == 0 ? L.T("10 paketin hiçbirine yanıt gelmedi. Hedef kapalı olabilir ya da ping'i engelliyor olabilir.") : L.T("{0}/{1} yanıt · kayıp %{2:0} · en düşük {3:0.#} / ortalama {4:0.#} / en yüksek {5:0.#} ms · titreşim {6:0.#} ms", s.Received, s.Sent, s.LossPercent, s.Min!, s.Average!, s.Max!, s.Jitter ?? 0); else PingResult = null; }
    [RelayCommand] private async Task Dns() { DnsResult? r = null; System.Net.IPAddress? server = null; if (DnsServer.Trim().Length > 0 && !System.Net.IPAddress.TryParse(DnsServer.Trim(), out server)) { DnsResultText = L.T("DNS sunucusunu IP adresi olarak yazın."); return; } if (await Run(async ct => r = await DnsTest.QueryAsync(server, DnsHost, 3000, ct))) DnsResultText = r!.Success ? $"{r.Ms:0.#} ms · {string.Join(", ", r.Addresses)} · {r.Detail}" : r.Detail; }
    [RelayCommand] private async Task Speed()
    {
        if (IsSpeeding) { _stop?.Cancel(); return; } var s = Host.Settings.Current; if (!s.SpeedTestConsent) { if (!Ui.Confirm(L.T("Hız testi"), L.T("Test, Cloudflare'in herkese açık hız testi sunucusuyla (speed.cloudflare.com) yapılır. Sunucuyu Cloudflare konumunuza en yakın veri merkezinden seçer. Yaklaşık 16 saniye boyunca veri indirilip yüklenir; Cloudflare IP adresinizi görür. Kotalı bağlantıda dikkatli kullanın."), L.T("Kabul et ve başlat"))) return; s.SpeedTestConsent = true; Host.Settings.Save(); }
        _stop = new(); IsSpeeding = true; var p = new Progress<SpeedProgress>(x => { SpeedProgress = x.Fraction * 100; SpeedText = x.Mbps > 0 ? $"{x.Phase} · {x.Mbps.ToString("0.0", L.Culture)} Mb/s" : x.Phase; });
        try { var r = await Task.Run(() => Host.Speed.RunAsync(p, _stop.Token)); Host.Store.AddSpeed(r); await Task.Delay(50); SpeedText = null; await RefreshAsync(); } catch (OperationCanceledException) { SpeedText = L.T("Test iptal edildi."); } catch (Exception e) { SpeedText = null; Ui.ShowError(e); } finally { IsSpeeding = false; SpeedProgress = 0; }
    }
}
public sealed partial class TargetDialog : DialogViewModel
{
    public TargetDialog(Context c, MonitorTarget t) : base(c) { _t = t; Title = t.Id == 0 ? L.T("İzleme hedefi ekle") : L.T("Hedefi düzenle"); Name = t.Name; Address = t.Address; Port = t.Port == 0 ? "" : $"{t.Port}"; Probes = [.. Enum.GetValues<ProbeKind>().Select(p => new Option<ProbeKind>(Labels.Of(p), p))]; Roles = [.. new[] { TargetRole.Custom, TargetRole.Device, TargetRole.Gateway, TargetRole.Internet, TargetRole.Dns }.Select(p => new Option<TargetRole>(Labels.Of(p), p))]; Probe = Probes.First(p => p.Value == t.Probe); Role = Roles.First(p => p.Value == t.Role); }
    private readonly MonitorTarget _t; public List<Option<ProbeKind>> Probes { get; } public List<Option<TargetRole>> Roles { get; } [ObservableProperty] public partial string Name { get; set; } [ObservableProperty] public partial string Address { get; set; } [ObservableProperty] public partial string Port { get; set; } [ObservableProperty, NotifyPropertyChangedFor(nameof(NeedsPort))] public partial Option<ProbeKind> Probe { get; set; } [ObservableProperty] public partial Option<TargetRole> Role { get; set; } public bool NeedsPort => Probe?.Value == ProbeKind.Tcp;
    [RelayCommand] private Task Ok() => Save(_ => { if (Name.Trim().Length == 0 || Address.Trim().Length == 0) throw new InvalidOperationException(L.T("Ad ve adres gerekli.")); var port = 0; if (NeedsPort && (!int.TryParse(Port, out port) || port is < 1 or > 65535)) throw new InvalidOperationException(L.T("Port 1 ile 65535 arasında olmalı.")); if (Probe.Value == ProbeKind.Http && !Uri.TryCreate(Address, UriKind.Absolute, out var u)) throw new InvalidOperationException(L.T("HTTP hedefi için tam adres yazın (http://…).")); (_t.Name, _t.Address, _t.Port, _t.Probe, _t.Role) = (Name.Trim(), Address.Trim(), port, Probe.Value, Role.Value); Host.Store.Save(_t); Host.Monitor.ResetRole(_t.Role); return Task.CompletedTask; });
}

public sealed partial class RouterViewModel(Context c) : PageViewModel(c)
{
    public sealed record Fact(string Label, string Value); [ObservableProperty] public partial RouterSnapshot? Info { get; set; } [ObservableProperty] public partial IReadOnlyList<Fact> Facts { get; set; } = []; [ObservableProperty] public partial bool HasIntegration { get; set; } [ObservableProperty] public partial bool IsDemo { get; set; }
    public override async Task RefreshAsync() { IsDemo = Host.ActiveHome?.IsDemo == true; HasIntegration = Host.Router.HasIntegration; if (IsDemo) { Info = null; return; } Show(Host.Router.Last); if (Info is null || DateTime.UtcNow - Info.At > TimeSpan.FromMinutes(2)) await Reload(); }
    private void Show(RouterSnapshot? r) { Info = r; HasIntegration = Host.Router.HasIntegration; var a = Host.Adapters.Primary(); Facts = r is null ? [] : [.. new (string, string?)[] { ("Ağ geçidi", r.Gateway), ("MAC adresi", r.Mac), ("Üretici", r.Manufacturer), ("Model", r.Model), ("Bilginin kaynağı", r.ModelSource), ("Firmware", r.Firmware), ("Bu bilgisayarın yerel IP'si", a?.Ip.ToString()), ("Alt ağ", a?.Subnet.ToString()), ("Dış IP", r.ExternalIp), ("DHCP", r.Dhcp), ("DNS", r.Dns), ("Çalışma süresi", r.Uptime is { } u ? MonitorService.Text(u) : null) }.Select(f => new Fact(L.T(f.Item1), f.Item2 is { Length: > 0 } v ? v : L.T("bildirilmiyor")))]; }
    [RelayCommand] private async Task Reload() { RouterSnapshot? r = null; if (await Run(async ct => r = await Host.Router.ReadAsync(ct))) Show(r); }
    [RelayCommand] private void OpenAdmin() { if (Info?.ManagementUrl is { } u) Ui.Open(u); } [RelayCommand] private async Task Configure() { if (Ui.ShowDialog(new RouterDialog(Ctx, Info?.Gateway))) await Reload(); }
    [RelayCommand] private async Task Forget() { if (Ui.Confirm(L.T("Router entegrasyonunu kaldır"), L.T("Kayıtlı router hesabı bu bilgisayardan silinir."), L.T("Kaldır"), true)) { Host.Router.Forget(); await Reload(); } }
    [RelayCommand] private async Task Wifi(WifiNetwork w) { if (w.Enabled && !Ui.Confirm(L.T("Wi-Fi ağını kapat"), L.T("“{0}” kapatılacak. Bu ağa bağlı cihazlar — bu bilgisayar da olabilir — bağlantısını kaybeder.", w.Ssid), L.T("Kapat"), true)) return; if (await Run(ct => Host.Router.SetWifiAsync(w, !w.Enabled, ct), w.Enabled ? L.T("Wi-Fi ağı kapatıldı: {0}", w.Ssid) : L.T("Wi-Fi ağı açıldı: {0}", w.Ssid))) await Reload(); }
    [RelayCommand] private async Task Reboot() { if (Ui.Confirm(L.T("Router'ı yeniden başlat"), L.T("Evdeki bütün bağlantılar 1–3 dakika kesilir."), L.T("Yeniden başlat"), true)) await Run(ct => Host.Router.RebootAsync(ct), L.T("Router yeniden başlatılıyor.")); }
}
public sealed partial class RouterDialog(Context c, string? gateway) : DialogViewModel(c)
{
    public string Password { get; set; } = ""; [ObservableProperty] public partial string Url { get; set; } = c.Host.Settings.Current.RouterUrl ?? $"http://{gateway ?? "192.168.1.1"}"; [ObservableProperty] public partial string User { get; set; } = c.Host.Settings.Current.RouterUser ?? "root"; [ObservableProperty] public partial string? Fingerprint { get; set; } [ObservableProperty] public partial bool Trust { get; set; }
    protected override bool Handle(Exception e) { if (e is not CertificateNotTrustedException x) return false; Fingerprint = x.Fingerprint; Trust = false; Error = L.T("{0} Parmak izi cihazınızdakiyle aynıysa güvenebilirsiniz.", x.Message); return true; }
    [RelayCommand] private Task Ok() => Save(ct => Host.Router.ConfigureAsync(Url, User, Password, Trust ? Fingerprint : Host.Settings.Current.RouterFingerprint, ct));
}
public static class Words { public static LocText Devices { get; } = LocText.For(" cihaz, "); public static LocText New { get; } = LocText.For(" yeni"); }
