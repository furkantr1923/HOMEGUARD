using HomeGuard.Desktop.Controls;
using HomeGuard.NetworkMonitoring;

namespace HomeGuard.Desktop.ViewModels;

public sealed partial class Widget(string id, string title, int span, string icon) : ObservableObject
{
    public string Id { get; } = id; public LocText Title { get; } = LocText.For(title); public int Span { get; } = span; public string Icon { get; } = icon; public DashboardViewModel Owner { get; set; } = null!;
    [ObservableProperty] public partial bool IsVisible { get; set; } = true;
}
public sealed record Figure(string Label, string Value, string Note, string Icon, string Page, Tone Tone);
public sealed record EventRow(string At, string Title, string Detail, Severity Severity, string Icon, bool IsDemo);

public sealed partial class DashboardViewModel : PageViewModel
{
    public static readonly (string Id, string Title, int Span, string Icon)[] Catalog = [("figures", "Özet", 12, "LayoutDashboard"), ("house", "Evin şu anki hâli", 7, "House"), ("network", "Bağlantı", 5, "Activity"), ("smart", "Akıllı cihazlar", 7, "Lightbulb"), ("security", "Güvenlik", 5, "ShieldCheck"), ("events", "Son olaylar", 7, "Clock"), ("outages", "Son kesintiler", 5, "WifiOff"), ("automation", "Son otomasyonlar", 7, "Workflow"), ("router", "Router", 5, "Router")];
    public DashboardViewModel(Context c) : base(c) { Load(); }
    private void Load() { var saved = Host.Settings.Current.DashboardWidgets; var order = saved.Count > 0 ? saved : [.. Catalog.Select(x => x.Id)]; Widgets.Clear(); foreach (var w in Catalog.OrderBy(x => { var i = order.FindIndex(o => o.TrimStart('-') == x.Id); return i < 0 ? 99 : i; }).Select(x => new Widget(x.Id, x.Title, x.Span, x.Icon) { Owner = this, IsVisible = !order.Contains("-" + x.Id) })) Widgets.Add(w); }
    public ObservableCollection<Widget> Widgets { get; } = []; public ObservableCollection<Figure> Figures { get; } = []; public ObservableCollection<FloorView> Floors { get; } = []; public ObservableCollection<SmartTile> Tiles { get; } = []; public ObservableCollection<EventRow> Events { get; } = []; public ObservableCollection<EventRow> Outages { get; } = []; public ObservableCollection<EventRow> Runs { get; } = []; public ObservableCollection<EventRow> Alerts { get; } = [];
    [ObservableProperty] public partial bool IsEditing { get; set; }
    [ObservableProperty] public partial string Greeting { get; set; } = "";
    [ObservableProperty] public partial string Summary { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<ChartSeries>? Latency { get; set; }
    [ObservableProperty] public partial DateTime ChartFrom { get; set; }
    [ObservableProperty] public partial DateTime ChartTo { get; set; }
    [ObservableProperty] public partial string? NetworkNote { get; set; }
    [ObservableProperty] public partial int? Score { get; set; }
    [ObservableProperty] public partial string RouterText { get; set; } = "";
    [ObservableProperty] public partial string RouterDetail { get; set; } = "";
    [ObservableProperty] public partial bool HasDevices { get; set; }
    [ObservableProperty] public partial bool IsDemo { get; set; }
    protected override void Subscribe() { RefreshOn<DevicesChanged>(); RefreshOn<EntityStateChanged>(); RefreshOn<DeviceStatusChanged>(); RefreshOn<MetricsUpdated>(); RefreshOn<ActivityLogged>(); RefreshOn<NotificationAdded>(); }

    public override async Task RefreshAsync()
    {
        if (Host.ActiveHome is not { } home) return; var now = DateTime.UtcNow; IsDemo = home.IsDemo;
        var d = await Task.Run(() =>
        {
            var devices = Host.Registry.InHome(home.Id); var targets = Host.Store.Targets(); var from = now.AddHours(-3); var bucket = TimeSpan.FromMinutes(2);
            var series = targets.Where(t => t.Enabled && t.Role is TargetRole.Internet or TargetRole.Gateway && t.Enabled).Take(3).Select(t => new ChartSeries(t.Name, Reporting.ReportBuilder.Buckets(Host.Store.Metrics(t.Id, from, now), from, now, bucket, m => m.Average(x => x.LatencyMs)))).Where(s => s.Points.Any(p => p.Value is not null)).ToList();
            return (devices, from, series, Rooms: Host.Store.Rooms(home.Id), Floors: Host.Store.Floors(home.Id), Events: Host.Store.Activity(now.AddDays(-7), now, null, 40).Where(e => e.IsDemo == home.IsDemo || (!e.IsDemo && e.Category is EventCategory.Network or EventCategory.System)).Take(8).ToList(), Outages: Host.Store.Outages(now.AddDays(-30), now).Take(5).ToList(), Runs: Host.Store.Runs(null, now.AddDays(-7), 40), Rules: Host.Store.Rules(), Alerts: Host.Store.Notifications(80).Where(n => n.Severity != Severity.Info && n.IsDemo == home.IsDemo && n.At > now.AddDays(-7)).Take(4).ToList(), Scan: Host.Store.Scans(1).FirstOrDefault());
        });
        var net = d.devices.Where(x => !x.IsSmart).ToList(); var smart = d.devices.Where(x => x.IsSmart).ToList(); int online = net.Count(x => x.Status == DeviceStatus.Online), offline = net.Count(x => x.Status == DeviceStatus.Offline), fresh = net.Count(x => x.FirstSeen > now.AddDays(-1) && !x.Known), on = smart.Count(x => Host.SmartHome.StateOf(x.Id) is { Available: true, On: true } && x.Kind is DeviceKind.Light);
        HasDevices = d.devices.Count > 0; Greeting = DateTime.Now.Hour switch { < 5 => L.T("İyi geceler"), < 12 => L.T("Günaydın"), < 18 => L.T("İyi günler"), _ => L.T("İyi akşamlar") };
        Summary = !HasDevices ? L.T("Henüz kayıtlı cihaz yok. Önce ağınızı tarayın ya da bir entegrasyon ekleyin.") : string.Join(" ", new[] { Host.Monitor.InternetUp switch { true => L.T("İnternet bağlantısı var."), false => L.T("İnternet şu anda kesik."), _ => null }, on > 0 ? L.T("{0} ışık açık.", on) : smart.Any(x => x.Kind == DeviceKind.Light) ? L.T("Bütün ışıklar kapalı.") : null, fresh > 0 ? L.T("{0} yeni cihaz tanımanızı bekliyor.", fresh) : null }.OfType<string>());
        Figures.Sync([new(L.T("Kayıtlı cihaz"), $"{net.Count + smart.Count(x => x.LinkedDeviceId is null)}", L.T("{0} ağ, {1} akıllı", net.Count, smart.Count), "MonitorSmartphone", "devices", Tone.Info), new(L.T("Çevrimiçi"), $"{online}", net.Count == 0 ? L.T("tarama yapılmadı") : L.T("ağ cihazı"), "Wifi", "devices", Tone.Good), new(L.T("Çevrimdışı"), $"{offline}", L.T("ağ cihazı"), "WifiOff", "devices", offline > 0 ? Tone.Neutral : Tone.Good), new(L.T("Yeni"), $"{fresh}", L.T("son 24 saat, tanınmayan"), "Sparkles", "devices", fresh > 0 ? Tone.Warn : Tone.Neutral), new(L.T("Akıllı cihaz"), $"{smart.Count(x => x.Status == DeviceStatus.Online)}/{smart.Count}", L.T("erişilebilir"), "Lightbulb", "smart", Tone.Info), new(L.T("Gecikme"), Host.Monitor.Live().FirstOrDefault(l => l.Target.Role == TargetRole.Internet && l.Last is { Success: true })?.Last?.LatencyMs is { } ms ? $"{ms:0} ms" : "—", L.T("internet"), "Gauge", "monitoring", Tone.Info)]);
        Floors.Sync(HouseBuilder.Build(Ctx, d.Floors, d.Rooms, d.devices)); var chosen = smart.Where(x => (x.Capabilities & Capability.Controls) != 0).OrderByDescending(x => x.Favorite).ThenBy(x => x.Kind).ThenBy(x => x.DisplayName).Take(6).ToList(); Sync(Tiles, chosen, Ctx);
        ChartFrom = d.from; ChartTo = now; Latency = d.series; NetworkNote = d.series.Count == 0 ? L.T("Henüz ölçüm yok. HomeGuard açıkken her {0} saniyede bir ölçer.", Host.Settings.Current.MonitorSeconds) : null;
        Events.Sync([.. d.Events.Select(Row)]); Outages.Sync([.. d.Outages.Select(o => new EventRow(LocalTime.Text(o.StartedAt), o.Name, o.EndedAt is null ? L.T("sürüyor") : MonitorService.Text(o.Duration), o.EndedAt is null ? Severity.Critical : Severity.Warning, "WifiOff", false))]); var demoRules = d.Rules.Where(r => r.HomeId == home.Id).Select(r => r.Id).ToHashSet(); Runs.Sync([.. d.Runs.Where(r => demoRules.Contains(r.RuleId)).Take(5).Select(r => new EventRow(LocalTime.Text(r.At), r.RuleName, $"{r.Trigger} → {r.Outcome}", r.Success ? Severity.Info : Severity.Warning, "Workflow", home.IsDemo))]);
        Alerts.Sync([.. d.Alerts.Select(n => new EventRow(LocalTime.Text(n.At), n.Title, n.Message, n.Severity, "TriangleAlert", n.IsDemo))]); Score = home.IsDemo ? null : Host.Security.Last?.Score; var r = Host.Router.Last; RouterText = home.IsDemo ? L.T("Demo evinde router okunmaz") : r?.Model is { } m ? $"{r.Manufacturer} {m}" : r?.Manufacturer ?? L.T("Router bilgileri henüz okunmadı"); RouterDetail = home.IsDemo ? "" : r is null ? Host.Adapters.Primary()?.Gateway is { } g ? L.T("Ağ geçidi {0}", g) : "" : $"{r.Gateway}{(r.Firmware is null ? "" : $" · {r.Firmware}")} · {(Host.Monitor.GatewayUp switch { true => L.T("yanıt veriyor"), false => L.T("yanıt vermiyor"), _ => L.T("ölçülmedi") })}";
    }
    public static EventRow Row(ActivityEvent e) => new(LocalTime.Text(e.At), e.Title, e.Detail, e.Severity, e.Category switch { EventCategory.Network => "Activity", EventCategory.Device => "MonitorSmartphone", EventCategory.SmartHome => "Lightbulb", EventCategory.Automation => "Workflow", EventCategory.Camera => "Cctv", EventCategory.Security => "ShieldCheck", EventCategory.Integration => "Blocks", _ => "Settings" }, e.IsDemo);
    public static void Sync(ObservableCollection<SmartTile> tiles, IReadOnlyList<Device> devices, Context c) { var list = devices.Select(d => { var t = tiles.FirstOrDefault(x => x.Id == d.Id); if (t is null) return new SmartTile(c, d); t.Update(d); return t; }).ToList(); tiles.Sync(list); }

    private void SaveLayout() { Host.Settings.Current.DashboardWidgets = [.. Widgets.Select(w => (w.IsVisible ? "" : "-") + w.Id)]; Host.Settings.Save(); }
    [RelayCommand] private void Edit() { IsEditing = !IsEditing; if (!IsEditing) SaveLayout(); }
    [RelayCommand] private void Up(Widget w) { var i = Widgets.IndexOf(w); if (i > 0) Widgets.Move(i, i - 1); } [RelayCommand] private void Down(Widget w) { var i = Widgets.IndexOf(w); if (i < Widgets.Count - 1) Widgets.Move(i, i + 1); } [RelayCommand] private void ToggleWidget(Widget w) => w.IsVisible = !w.IsVisible;
    [RelayCommand] private void ResetLayout() { Host.Settings.Current.DashboardWidgets = []; Host.Settings.Save(); Load(); }
    [RelayCommand] private void Open(string page) => Ctx.Navigator.Go(page); [RelayCommand] private void OpenRoom(RoomView r) => Ctx.Navigator.Go("house", r.Room.Id);
}
