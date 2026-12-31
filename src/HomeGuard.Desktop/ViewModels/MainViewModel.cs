using HomeGuard.Onvif;

namespace HomeGuard.Desktop.ViewModels;

public sealed partial class NavItem(string key, string title, string icon, string? section) : ObservableObject
{
    public string Key { get; } = key; public LocText Title { get; } = LocText.For(title); public string Icon { get; } = icon; public LocText? Section { get; } = section is null ? null : LocText.For(section);
    [ObservableProperty] public partial int Count { get; set; }
}

public sealed partial class MainViewModel : ObservableObject, INavigator
{
    private readonly Context _ctx; private readonly Dictionary<string, PageViewModel> _pages = []; private bool _quiet;
    public HomeGuardHost Host => _ctx.Host; public ObservableCollection<Toast> Toasts => _ctx.Ui.Toasts;
    public IReadOnlyList<NavItem> Pages { get; } =
    [
        new("dashboard", "Genel bakış", "LayoutDashboard", null), new("house", "Evim", "House", null), new("smart", "Akıllı ev", "Lightbulb", null), new("cameras", "Kameralar", "Cctv", null),
        new("devices", "Cihazlar", "MonitorSmartphone", "Ağ"), new("map", "Ağ haritası", "Waypoints", null), new("discovery", "Ağ keşfi", "Radar", null), new("monitoring", "Ağ izleme", "Activity", null), new("router", "Router", "Router", null),
        new("automation", "Otomasyon", "Workflow", "Yönetim"), new("tasks", "Görevler", "CalendarClock", null), new("security", "Güvenlik", "ShieldCheck", null), new("events", "Bildirim ve geçmiş", "Bell", null), new("reports", "Raporlar", "FileChartColumn", null),
        new("integrations", "Entegrasyonlar", "Blocks", "Uygulama"), new("settings", "Ayarlar", "Settings", null)
    ];
    [ObservableProperty] public partial NavItem? Selected { get; set; }
    [ObservableProperty] public partial PageViewModel? Page { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsShell))] public partial FirstRunViewModel? Gate { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsDemo))] public partial Home? ActiveHome { get; set; }
    public ObservableCollection<Home> Homes { get; } = [];
    [ObservableProperty] public partial bool? InternetUp { get; set; }
    [ObservableProperty] public partial bool? GatewayUp { get; set; }
    [ObservableProperty] public partial string InternetText { get; set; } = "";
    [ObservableProperty] public partial string LanText { get; set; } = "";
    [ObservableProperty] public partial string LatencyText { get; set; } = "";
    [ObservableProperty] public partial int Unread { get; set; }
    [ObservableProperty] public partial int Recording { get; set; }
    [ObservableProperty] public partial bool IsScanning { get; set; }
    [ObservableProperty] public partial bool IsBellOpen { get; set; }
    [ObservableProperty] public partial string ThemeIcon { get; set; } = "Sun";
    public ObservableCollection<Notification> Recent { get; } = [];
    public bool IsShell => Gate is null; public bool IsDemo => ActiveHome?.IsDemo == true;

    public MainViewModel(HomeGuardHost host, IUi ui)
    {
        _ctx = new Context(host, ui, this); void On<T>(Action a) where T : HomeEvent => host.Bus.Subscribe<T>(_ => Application.Current?.Dispatcher.BeginInvoke(a));
        On<MetricsUpdated>(UpdateStatus); On<InternetChanged>(UpdateStatus); On<GatewayChanged>(UpdateStatus); On<NotificationAdded>(UpdateBell); On<ScanFinished>(() => IsScanning = Host.IsScanning); host.Cameras.RecordingChanged += () => Application.Current?.Dispatcher.BeginInvoke(() => Recording = Host.Cameras.RecordingCount);
        Look.Changed += () => ThemeIcon = Look.IsLight ? "Moon" : "Sun"; ThemeIcon = Look.IsLight ? "Moon" : "Sun"; if (host.Store.Homes().Count == 0) Gate = new FirstRunViewModel(_ctx, () => { Gate = null; ReloadHomes(); Go("dashboard"); }); else { ReloadHomes(); Go("dashboard"); }
        UpdateStatus(); UpdateBell();
    }

    public PageViewModel Create(string key) => _pages.TryGetValue(key, out var p) ? p : _pages[key] = key switch
    {
        "dashboard" => new DashboardViewModel(_ctx), "house" => new HouseViewModel(_ctx), "smart" => new SmartViewModel(_ctx), "cameras" => new CamerasViewModel(_ctx), "devices" => new DevicesViewModel(_ctx), "map" => new MapViewModel(_ctx), "discovery" => new DiscoveryViewModel(_ctx), "monitoring" => new MonitoringViewModel(_ctx), "router" => new RouterViewModel(_ctx),
        "automation" => new AutomationViewModel(_ctx), "tasks" => new TasksViewModel(_ctx), "security" => new SecurityViewModel(_ctx), "events" => new EventsViewModel(_ctx), "reports" => new ReportsViewModel(_ctx), "integrations" => new IntegrationsViewModel(_ctx), _ => new SettingsViewModel(_ctx)
    };
    private object? _argument;
    public void Go(string page, object? argument = null) { _argument = argument; var item = Pages.First(p => p.Key == page); IsBellOpen = false; if (Selected == item) _ = ShowAsync(item); else Selected = item; }
    partial void OnSelectedChanged(NavItem? value) { if (value is not null) _ = ShowAsync(value); }
    public Task Shown { get; private set; } = Task.CompletedTask;
    private Task ShowAsync(NavItem item) => Shown = ShowCoreAsync(item);
    private async Task ShowCoreAsync(NavItem item)
    {
        Page?.Leave(); var p = Create(item.Key); if (_argument is { } a) { p.Receive(a); _argument = null; } Page = p; if (item.Key == "events") UpdateBell();
        try { await p.EnterAsync(); } catch (Exception e) { _ctx.Ui.ShowError(e); }
    }

    public void ReloadHomes() { _quiet = true; Homes.Clear(); foreach (var h in Host.Store.Homes()) Homes.Add(h); ActiveHome = Homes.FirstOrDefault(h => h.Id == Host.ActiveHome?.Id); _quiet = false; if (Homes.Count == 0 && Gate is null) Gate = new FirstRunViewModel(_ctx, () => { Gate = null; ReloadHomes(); Go("dashboard"); }); }
    partial void OnActiveHomeChanged(Home? value) { if (_quiet || value is null) return; Host.Settings.Current.ActiveHomeId = value.Id; Host.Settings.Save(); _ = RefreshPageAsync(); }
    public async Task RefreshPageAsync() { if (Page is { } p) await p.RefreshAsync(); UpdateStatus(); UpdateBell(); }

    private void UpdateStatus()
    {
        InternetUp = Host.Monitor.InternetUp; GatewayUp = Host.Monitor.GatewayUp; InternetText = InternetUp switch { true => L.T("İnternet var"), false => L.T("İnternet yok"), _ => L.T("İnternet ölçülüyor") }; var a = Host.Adapters.Primary(); LanText = a is null ? L.T("Ağ bağlantısı yok") : $"{a.TypeText} · {a.Ip}"; var ms = Host.Monitor.Live().FirstOrDefault(l => l.Target.Role == TargetRole.Internet && l.Last is { Success: true })?.Last?.LatencyMs; LatencyText = ms is null ? "" : $"{ms:0} ms";
    }
    private void UpdateBell() { var all = Host.Store.Notifications(200); Unread = all.Count(n => !n.IsRead); Recent.Sync([.. all.Take(6)]); Pages.First(p => p.Key == "events").Count = Unread; }

    [RelayCommand] private void ToggleTheme() { Host.Settings.Current.Theme = Look.IsLight ? "dark" : "light"; Host.Settings.Save(); Look.Apply(Host.Settings.Current.Theme); _ = RefreshPageAsync(); }
    [RelayCommand] private void ToggleBell() { IsBellOpen = !IsBellOpen; if (IsBellOpen) UpdateBell(); }
    [RelayCommand] private void ReadAll() { Host.Store.MarkRead(null); UpdateBell(); }
    [RelayCommand] private void OpenNotification(Notification n) { Host.Store.MarkRead(n.Id); IsBellOpen = false; if (n.DeviceId is { } id && Host.Registry.Find(id) is not null) Go("devices", id); else Go(PageOf(n.Kind)); UpdateBell(); }
    public static string PageOf(NotificationKind k) => k switch { NotificationKind.InternetOutage or NotificationKind.HighLatency => "monitoring", NotificationKind.RouterProblem => "router", NotificationKind.AutomationError or NotificationKind.Automation => "automation", NotificationKind.CameraProblem => "cameras", NotificationKind.IntegrationProblem => "integrations", NotificationKind.Security => "security", NotificationKind.NewDevice or NotificationKind.UnknownDevice or NotificationKind.DeviceOffline => "devices", _ => "events" };
    [RelayCommand] private void OpenPage(string key) => Go(key);
}

public sealed partial class RoomChoice(string name, bool on) : ObservableObject { public string Name { get; } = name; [ObservableProperty] public partial bool IsOn { get; set; } = on; }

/// <summary>İlk açılış: gerçek ev kur ya da ayrı bir demo evinde dene.</summary>
public sealed partial class FirstRunViewModel(Context ctx, Action done) : ViewModelBase(ctx)
{
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(CreateCommand))] public partial string HomeName { get; set; } = L.T("Evim");
    public IReadOnlyList<RoomChoice> Rooms { get; } = [.. new[] { ("Salon", true), ("Mutfak", true), ("Yatak odası", true), ("Banyo", true), ("Koridor", true), ("Çocuk odası", false), ("Çalışma odası", false), ("Balkon", false), ("Bahçe", false), ("Garaj", false) }.Select(r => new RoomChoice(r.Item1, r.Item2))];
    private bool CanCreate => HomeName.Trim().Length > 0;
    [RelayCommand(CanExecute = nameof(CanCreate))] private async Task Create() { if (await Run(() => { Host.CreateHome(HomeName, [(L.T("Zemin kat"), 0, [.. Rooms.Where(r => r.IsOn).Select(r => r.Name)])]); Host.Settings.Current.FirstRunDone = true; Host.Settings.Save(); })) done(); }
    [RelayCommand] private async Task Demo() { if (await Run(async ct => { await Host.Demo.CreateAsync(ct); Host.Settings.Current.FirstRunDone = true; Host.Settings.Save(); })) done(); }
}
