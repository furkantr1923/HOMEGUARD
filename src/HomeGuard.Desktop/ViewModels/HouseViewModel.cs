using HomeGuard.Desktop.Views;

namespace HomeGuard.Desktop.ViewModels;

/// <summary>Evin kesiti: ışığı açık oda gerçekten yanar.</summary>
public sealed record RoomView(Room Room, int Devices, int Online, int LightsOn, int Lights, string? Climate, bool Motion, IReadOnlyList<string> Icons)
{
    public bool IsLit => LightsOn > 0; public string Detail => string.Join(" · ", new[] { Devices == 0 ? L.T("cihaz yok") : L.T("{0} cihaz", Devices), LightsOn > 0 ? L.T("{0} ışık açık", LightsOn) : null, Climate }.OfType<string>());
    public bool Equals(RoomView? o) => o is not null && Room.Id == o.Room.Id && Room.Name == o.Room.Name && Room.Color == o.Room.Color && Room.Icon == o.Room.Icon && Detail == o.Detail && Motion == o.Motion && Icons.SequenceEqual(o.Icons); public override int GetHashCode() => Room.Id.GetHashCode();
}
public sealed record FloorView(Floor Floor, IReadOnlyList<RoomView> Rooms) { public int Columns => Math.Max(1, Math.Min(Rooms.Count, 5)); public bool Equals(FloorView? o) => o is not null && Floor.Id == o.Floor.Id && Floor.Name == o.Floor.Name && Rooms.SequenceEqual(o.Rooms); public override int GetHashCode() => Floor.Id.GetHashCode(); }
public static class HouseBuilder
{
    public static IReadOnlyList<FloorView> Build(Context c, IReadOnlyList<Floor> floors, IReadOnlyList<Room> rooms, IReadOnlyList<Device> devices) => [.. floors.Select(f => new FloorView(f, [.. rooms.Where(r => r.FloorId == f.Id).Select(r =>
    {
        var d = devices.Where(x => x.RoomId == r.Id).ToList(); var states = d.Where(x => x.IsSmart).Select(x => (Device: x, State: c.Host.SmartHome.StateOf(x.Id))).ToList(); var lights = states.Where(s => s.Device.Kind == DeviceKind.Light).ToList();
        var temp = states.Select(s => s.State is { Available: true } st ? st.CurrentTemperature : null).FirstOrDefault(t => t is not null); return new RoomView(r, d.Count, d.Count(x => x.Status == DeviceStatus.Online), lights.Count(l => l.State is { Available: true, On: true }), lights.Count, temp is null ? null : $"{temp.Value.ToString("0.#", L.Culture)}°", states.Any(s => s.Device.Kind == DeviceKind.BinarySensor && s.State is { Available: true, On: true }), [.. d.Select(x => KindIcon.Of(x.Kind)).Distinct().Take(6)]);
    })]))];
}

public sealed partial class HouseViewModel(Context c) : PageViewModel(c)
{
    public ObservableCollection<FloorView> Floors { get; } = []; public ObservableCollection<SmartTile> Tiles { get; } = []; public ObservableCollection<Device> Plain { get; } = []; public ObservableCollection<Device> Unassigned { get; } = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasRoom), nameof(RoomTitle))] public partial RoomView? Selected { get; set; }
    [ObservableProperty] public partial string? GroupResult { get; set; }
    [ObservableProperty] public partial bool HasFloors { get; set; } = true;
    private long _wanted; public bool HasRoom => Selected is not null; public string RoomTitle => Selected?.Room.Name ?? "";
    public override void Receive(object a) => _wanted = (long)a;
    protected override void Subscribe() { RefreshOn<DevicesChanged>(); RefreshOn<EntityStateChanged>(); RefreshOn<DeviceStatusChanged>(); }
    public override Task RefreshAsync()
    {
        if (Host.ActiveHome is not { } h) return Task.CompletedTask; var devices = Host.Registry.InHome(h.Id); Floors.Sync(HouseBuilder.Build(Ctx, Host.Store.Floors(h.Id), Host.Store.Rooms(h.Id), devices)); HasFloors = Floors.Count > 0; var id = _wanted > 0 ? _wanted : Selected?.Room.Id ?? 0; _wanted = 0; Selected = Floors.SelectMany(f => f.Rooms).FirstOrDefault(r => r.Room.Id == id) ?? Floors.SelectMany(f => f.Rooms).FirstOrDefault();
        Unassigned.Sync([.. devices.Where(d => d.RoomId is null)]); FillRoom(devices); return Task.CompletedTask;
    }
    private void FillRoom(IReadOnlyList<Device> devices) { var inRoom = devices.Where(d => Selected is not null && d.RoomId == Selected.Room.Id).ToList(); DashboardViewModel.Sync(Tiles, [.. inRoom.Where(d => d.IsSmart)], Ctx); Plain.Sync([.. inRoom.Where(d => !d.IsSmart)]); }
    [RelayCommand] private void Select(RoomView r) { Selected = r; GroupResult = null; if (Host.ActiveHome is { } h) FillRoom(Host.Registry.InHome(h.Id)); }
    [RelayCommand] private void Drop(DropData d) { if (d.Source is Device x && d.Target is RoomView r) { Host.Registry.MoveToRoom(x.Id, r.Room.Id); Ui.Notify(L.T("{0} → {1}", x.DisplayName, r.Room.Name)); } else if (d.Source is SmartTile t && d.Target is RoomView r2) { Host.Registry.MoveToRoom(t.Id, r2.Room.Id); Ui.Notify(L.T("{0} → {1}", t.Name, r2.Room.Name)); } }
    [RelayCommand] private void DropOut(DropData d) { var id = d.Source is Device x ? x.Id : d.Source is SmartTile t ? t.Id : 0; if (id > 0) Host.Registry.MoveToRoom(id, null); }
    [RelayCommand] private void OpenDevice(Device d) => Ctx.Navigator.Go("devices", d.Id);

    private async Task Whole(IEnumerable<long> ids, CommandKind k) { GroupResult = null; HomeGuard.Core.GroupCommandResult? r = null; if (await Run(async ct => r = await Host.SmartHome.SendGroupAsync(ids, new(k), L.T("Oda komutu"), ct: ct)) && r is not null) { GroupResult = r.Items.Count == 0 ? L.T("Bu odada açılıp kapatılabilen cihaz yok.") : r.Summary + (r.Failed + r.Unconfirmed == 0 ? "" : ": " + string.Join(", ", r.Items.Where(i => !i.Result.Ok).Select(i => $"{i.Device.DisplayName} ({i.Result.Message})"))); } }
    [RelayCommand] private Task RoomOn() => Whole([.. Tiles.Where(t => t.HasSwitch).Select(t => t.Id)], CommandKind.TurnOn); [RelayCommand] private Task RoomOff() => Whole([.. Tiles.Where(t => t.HasSwitch).Select(t => t.Id)], CommandKind.TurnOff);

    [RelayCommand] private async Task AddFloor() { if (Host.ActiveHome is { } h && Ui.Prompt(L.T("Kat ekle"), L.T("Kat adı"), L.T("Ekle")) is { } n) { Host.Store.Save(new Floor { HomeId = h.Id, Name = n, Level = Floors.Count == 0 ? 0 : Floors.Max(f => f.Floor.Level) + 1 }); await RefreshAsync(); } }
    [RelayCommand] private async Task RenameFloor(FloorView f) { if (Ui.Prompt(L.T("Katı yeniden adlandır"), L.T("Kat adı"), value: f.Floor.Name) is { } n) { f.Floor.Name = n; Host.Store.Save(f.Floor); Floors.Clear(); await RefreshAsync(); } }
    [RelayCommand] private async Task MoveFloor(FloorView f) { var i = Floors.IndexOf(f); if (i <= 0) return; var up = Floors[i - 1].Floor; (up.Level, f.Floor.Level) = (f.Floor.Level, up.Level == f.Floor.Level ? up.Level + 1 : up.Level); Host.Store.Save(up); Host.Store.Save(f.Floor); await RefreshAsync(); }
    [RelayCommand] private async Task DeleteFloor(FloorView f) { if (Ui.Confirm(L.T("Katı sil"), L.T("{0} ve içindeki {1} oda silinecek. Cihazlar silinmez, odasız kalır.", f.Floor.Name, f.Rooms.Count), L.T("Sil"), true)) { Host.Store.DeleteFloor(f.Floor.Id); Host.Registry.Reload(); await RefreshAsync(); } }
    [RelayCommand] private async Task AddRoom(FloorView f) { var d = new RoomDialog(Ctx, new Room { FloorId = f.Floor.Id, SortOrder = f.Rooms.Count }); if (Ui.ShowDialog(d)) { _wanted = d.Room.Id; await RefreshAsync(); } }
    [RelayCommand] private async Task EditRoom() { if (Selected is { } r && Ui.ShowDialog(new RoomDialog(Ctx, r.Room))) { Floors.Clear(); await RefreshAsync(); } }
    [RelayCommand] private async Task DeleteRoom() { if (Selected is { } r && Ui.Confirm(L.T("Odayı sil"), L.T("{0} silinecek. İçindeki cihazlar silinmez, odasız kalır.", r.Room.Name), L.T("Sil"), true)) { Host.Store.DeleteRoom(r.Room.Id); Selected = null; Host.Registry.Reload(); await RefreshAsync(); } }
    [RelayCommand] private void NewHome() { if (Ui.Prompt(L.T("Yeni ev"), L.T("Ev adı"), L.T("Oluştur")) is { } n) { Host.CreateHome(n); Ctx.Navigator.ReloadHomes(); _ = RefreshAsync(); } }
    [RelayCommand] private void RenameHome() { if (Host.ActiveHome is { } h && Ui.Prompt(L.T("Evi yeniden adlandır"), L.T("Ev adı"), value: h.Name) is { } n) { h.Name = n; Host.Store.Save(h); Ctx.Navigator.ReloadHomes(); } }
    [RelayCommand] private async Task DeleteHome() { if (Host.ActiveHome is not { } h || !Ui.Confirm(L.T("Evi sil"), L.T("{0}, odaları, cihazları, entegrasyonları ve otomasyonlarıyla birlikte kalıcı olarak silinecek.", h.Name), L.T("Evi sil"), true)) return; if (await Run(async _ => { if (h.IsDemo) { await Host.Demo.RemoveAsync(); return; } foreach (var i in Host.Store.Integrations().Where(i => i.HomeId == h.Id)) await Host.SmartHome.DeleteAsync(i); foreach (var cam in Host.Store.Cameras().Where(x => x.HomeId == h.Id)) await Host.Cameras.DeleteAsync(cam); Host.Store.DeleteHome(h.Id); Host.Registry.Reload(); Host.Automation.Reload(); })) { Ctx.Navigator.ReloadHomes(); await RefreshAsync(); } }
}

public sealed partial class RoomDialog : DialogViewModel
{
    public RoomDialog(Context c, Room room) : base(c) { Room = room; Title = room.Id == 0 ? L.T("Oda ekle") : L.T("Odayı düzenle"); Name = room.Name; Icon = room.Icon; Color = room.Color; Width = 460; }
    public Room Room { get; } public static string[] Icons { get; } = ["Sofa", "BedDouble", "CookingPot", "Bath", "Monitor", "Baby", "DoorOpen", "Trees", "Car", "Dumbbell", "BookOpen", "WashingMachine", "Utensils", "Gamepad2", "Warehouse", "Square"]; public static string[] Palette { get; } = ["#8EA2FF", "#B69CFF", "#FF9FB2", "#F2A65A", "#FFC46B", "#8FCB7E", "#7ED0A8", "#6CC5E8", "#C9B79C", "#A9B0C8"];
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(OkCommand))] public partial string Name { get; set; } = ""; [ObservableProperty] public partial string Icon { get; set; } [ObservableProperty] public partial string Color { get; set; }
    partial void OnNameChanged(string value) { if (Room.Id == 0 && HomeGuardHost.RoomLook(value.Trim()) is { Icon: not "Square" } look) (Icon, Color) = look; }
    private bool CanOk => Name.Trim().Length > 0; [RelayCommand(CanExecute = nameof(CanOk))] private Task Ok() => Save(_ => { (Room.Name, Room.Icon, Room.Color) = (Name.Trim(), Icon, Color); Host.Store.Save(Room); return Task.CompletedTask; });
}
