using HomeGuard.Automation;
using HomeGuard.Core;

namespace HomeGuard.Runtime;

/// <summary>Donanımı olmayanların uygulamayı deneyebilmesi için ayrı bir ev. Gerçek evin verisine karışmaz, ağ ölçümü üretmez, her kaydı IsDemo işaretlidir.</summary>
public sealed class DemoHome(HomeGuardHost host)
{
    public const string IntegrationType = "demo";
    public Home? Existing => host.Store.Homes().FirstOrDefault(h => h.IsDemo);

    public async Task<Home> CreateAsync(CancellationToken ct = default)
    {
        if (Existing is { } old) { host.Settings.Current.ActiveHomeId = old.Id; host.Settings.Save(); return old; }
        var s = host.Store; var now = host.Clock.UtcNow; var home = new Home { Name = L.T("Demo Ev"), CreatedAt = now, IsDemo = true }; s.Save(home); var rooms = new Dictionary<string, long>(); var order = 0;
        foreach (var (floor, level, names) in new[] { ("Üst kat", 1, new[] { "Yatak odası", "Çocuk odası", "Çalışma odası" }), ("Zemin kat", 0, new[] { "Salon", "Mutfak", "Koridor" }) }) { var f = new Floor { HomeId = home.Id, Name = floor, Level = level }; s.Save(f); foreach (var n in names) { var (icon, color) = HomeGuardHost.RoomLook(n); rooms[n] = s.Save(new Room { FloorId = f.Id, Name = n, Icon = icon, Color = color, SortOrder = order++ }); } }
        var integration = new IntegrationRecord { HomeId = home.Id, Type = IntegrationType, Name = L.T("Demo cihazları"), IsDemo = true }; var entities = await host.SmartHome.AddOrUpdateAsync(integration, new Dictionary<string, string?>(), ct); host.SmartHome.Import(integration, entities, _ => true);
        void Net(string name, DeviceKind kind, string ip, string mac, string vendor, string? room, bool known = true, bool online = true, bool guess = false) => host.Registry.Save(new Device { HomeId = home.Id, Name = name, Kind = kind, KindIsGuess = guess, Ip = ip, Mac = mac, Vendor = vendor, RoomId = room is null ? null : rooms[room], Known = known, Status = online ? DeviceStatus.Online : DeviceStatus.Offline, LastSeen = online ? now : now.AddHours(-9), IsDemo = true, DiscoverySources = "DEMO", ModelSource = "DEMO" });
        Net("Modem", DeviceKind.Router, "192.0.2.1", "02:00:5E:00:53:01", "Demo", "Koridor"); Net("Dizüstü bilgisayar", DeviceKind.Computer, "192.0.2.14", "02:00:5E:00:53:0E", "Demo", "Çalışma odası"); Net("Oturma odası TV", DeviceKind.Tv, "192.0.2.21", "02:00:5E:00:53:15", "Demo", "Salon"); Net("Yazıcı", DeviceKind.Printer, "192.0.2.30", "02:00:5E:00:53:1E", "Demo", "Çalışma odası", online: false); Net("Telefon", DeviceKind.Phone, "192.0.2.42", "02:00:5E:00:53:2A", "Demo", null, guess: true); Net("Cihaz 192.0.2.77", DeviceKind.Unknown, "192.0.2.77", "02:00:5E:00:53:4D", "", null, known: false, guess: true); // 192.0.2.0/24 is reserved for documentation (RFC 5737)
        long Id(string ext) => host.Registry.All.First(d => d.IntegrationId == integration.Id && d.ExternalId == ext).Id;
        s.Save(new DeviceGroup { HomeId = home.Id, Name = "Salon ışıkları", Icon = "Lightbulb" }, [Id("salon-tavan"), Id("salon-lambader")]);
        void Rule(string name, RuleDefinition d) => host.Automation.Save(new AutomationRule { HomeId = home.Id, Name = name, IsDemo = true, CooldownSeconds = 5 }, d, false);
        Rule("Akşam salon ışığı", new() { Triggers = [new() { Kind = TriggerKind.Time, TimeMinutes = 19 * 60 }], Actions = [new() { Kind = ActionKind.DeviceCommand, DeviceId = Id("salon-tavan"), Command = CommandKind.SetBrightness, Number = 60 }] });
        Rule("Koridorda hareket", new() { Triggers = [new() { Kind = TriggerKind.MotionDetected, DeviceId = Id("koridor-hareket") }], Actions = [new() { Kind = ActionKind.DeviceCommand, DeviceId = Id("koridor-isik"), Command = CommandKind.TurnOn }] });
        host.Settings.Current.ActiveHomeId = home.Id; host.Settings.Save(); return home;
    }

    /// <summary>Demo cihazlarını ağ kontrolü "çevrimdışı" saymasın diye son görülme tarihleri açılışta tazelenir.</summary>
    public void Refresh() { if (Existing is not { } h) return; foreach (var d in host.Registry.All.Where(d => d.HomeId == h.Id && d is { IsSmart: false, Status: DeviceStatus.Online })) { d.LastSeen = host.Clock.UtcNow; host.Store.Save(d); } }

    public async Task RemoveAsync()
    {
        if (Existing is not { } h) return; foreach (var i in host.Store.Integrations().Where(i => i.HomeId == h.Id)) await host.SmartHome.DeleteAsync(i);
        host.Store.DeleteHome(h.Id); if (host.Settings.Current.ActiveHomeId == h.Id) { host.Settings.Current.ActiveHomeId = host.Store.Homes().FirstOrDefault()?.Id ?? 0; host.Settings.Save(); } host.Registry.Reload(); host.Automation.Reload();
    }
}
