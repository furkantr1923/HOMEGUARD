using HomeGuard.DeviceRegistry;
using HomeGuard.NetworkMonitoring;

namespace HomeGuard.Desktop.ViewModels;

/// <summary>Sağ ayrıntı paneli: cihaz listesi ve ağ haritası aynı paneli kullanır.</summary>
public sealed partial class DeviceDetail : ViewModelBase
{
    private bool _loading; private readonly Action _changed; public Device Device { get; }
    public DeviceDetail(Context ctx, Device d, Action changed) : base(ctx)
    {
        Device = d; _changed = changed; _loading = true; Rooms = [new(L.T("Oda seçilmedi"), 0), .. Host.Store.Rooms(d.HomeId).Select(r => new Option<long>(r.Name, r.Id))]; Room = Rooms.FirstOrDefault(r => r.Value == (d.RoomId ?? 0)) ?? Rooms[0]; Kinds = [.. Enum.GetValues<DeviceKind>().Select(k => new Option<DeviceKind>(Labels.Of(k), k)).OrderBy(k => k.Name)]; Kind = Kinds.First(k => k.Value == d.Kind); Notes = d.Notes; Tags = d.Tags;
        var record = Host.Store.Integrations().FirstOrDefault(i => i.Id == d.IntegrationId); Suggestion = IntegrationCatalog.SuggestFor(d); if (Suggestion is not null && Host.Registry.All.Any(x => x.LinkedDeviceId == d.Id)) Suggestion = null; Support = DeviceRegistryService.SupportOf(d, record is null ? null : Host.SmartHome.LinkOf(record), Suggestion is not null); Tile = d.IsSmart ? new SmartTile(ctx, d) : null;
        History = [.. Host.Store.History(d.Id, 60).Select(h => new HistoryRow(LocalTime.Text(h.At), L.T(h.Kind), h.Kind == "Oda değişti" ? Rooms.FirstOrDefault(r => r.Value.ToString() == h.NewValue)?.Name ?? "" : (h.OldValue, h.NewValue) switch { (null, var n) => n ?? "", (var o, null) => o, var (o, n) => $"{o} → {n}" }))]; Ports = string.Join(", ", Host.Store.Ports(d.Id).Select(p => $"{p.Service} ({p.Port})"));
        var linked = Host.Registry.All.Where(x => x.LinkedDeviceId == d.Id).Select(x => x.DisplayName).ToList();
        Facts = [.. new (string, string?)[] { ("IP adresi", d.Ip), ("MAC adresi", d.Mac ?? (d.IsSmart ? null : L.T("Öğrenilemedi; kimlik kesin değil"))), ("Üretici", d.Vendor is null ? null : d.ModelSource is null && !d.IsSmart ? L.T("{0} (MAC önekinden tahmin)", d.Vendor) : d.Vendor), ("Model", d.Model is null ? null : d.ModelSource is null ? d.Model : $"{d.Model} · {d.ModelSource}"), ("Ana makine adı", d.Hostname), ("Keşif yöntemi", d.DiscoverySources), ("Entegrasyon", record is null ? d.IsSmart ? "" : L.T("Yok") : $"{record.Name} · {Labels.Of(Host.SmartHome.LinkOf(record))}"), ("Yetenekler", d.IsSmart ? Labels.Of(d.Capabilities) : null), ("Akıllı karşılığı", linked.Count > 0 ? string.Join(", ", linked) : null), ("Açık servisler", Ports.Length > 0 ? Ports : null), ("İlk görülme", LocalTime.Text(d.FirstSeen, "dd.MM.yyyy HH:mm")), ("Son görülme", LocalTime.Text(d.LastSeen)) }.Where(f => !string.IsNullOrEmpty(f.Item2)).Select(f => new Fact(L.T(f.Item1), f.Item2!))]; _loading = false;
    }
    public sealed record Fact(string Label, string Value); public sealed record HistoryRow(string At, string What, string Detail);
    public string Name => Device.DisplayName; public string Icon => KindIcon.Of(Device.Kind); public SupportLevel Support { get; } public SmartTile? Tile { get; } public IntegrationDescriptor? Suggestion { get; } public string SuggestionText => Suggestion is null ? "" : L.T("Bu cihaz {0} entegrasyonuyla kontrol edilebilir ya da daha ayrıntılı izlenebilir.", Suggestion.Name);
    public string KindText => Labels.Of(Device.Kind) + (Device.KindIsGuess ? " " + L.T("(tahmin)") : ""); public bool IsNetwork => !Device.IsSmart; public bool Uncertain => !Device.IdentityIsCertain; public bool Randomized => Device.Mac is { } m && Mac.IsRandomized(m) && !Device.IsDemo; public string Ports { get; }
    public IReadOnlyList<Fact> Facts { get; } public IReadOnlyList<HistoryRow> History { get; } public List<Option<long>> Rooms { get; } public List<Option<DeviceKind>> Kinds { get; }
    [ObservableProperty] public partial Option<long>? Room { get; set; }
    [ObservableProperty] public partial Option<DeviceKind>? Kind { get; set; }
    [ObservableProperty] public partial string Notes { get; set; } = "";
    [ObservableProperty] public partial string Tags { get; set; } = "";
    [ObservableProperty] public partial string? PingText { get; set; }
    public bool Favorite => Device.Favorite; public bool Known => Device.Known; public bool Monitor { get => Device.Monitor; set { Device.Monitor = value; SaveDevice(); } }
    private void SaveDevice() { if (_loading) return; if (Try(() => Host.Registry.Save(Device))) { OnPropertyChanged(string.Empty); _changed(); } }
    partial void OnRoomChanged(Option<long>? value) { if (!_loading && value is not null) { Host.Registry.MoveToRoom(Device.Id, value.Value == 0 ? null : value.Value); _changed(); } }
    partial void OnKindChanged(Option<DeviceKind>? value) { if (_loading || value is null) return; Device.Kind = value.Value; Device.KindIsGuess = false; SaveDevice(); }
    partial void OnNotesChanged(string value) { if (_loading) return; Device.Notes = value; SaveDevice(); }
    partial void OnTagsChanged(string value) { if (_loading) return; Device.Tags = value; SaveDevice(); }
    [RelayCommand] private void Rename() { if (Ui.Prompt(L.T("Cihazı yeniden adlandır"), L.T("Cihaz adı"), value: Name) is { } n) { Device.CustomName = n; SaveDevice(); } }
    [RelayCommand] private void ToggleFavorite() { Device.Favorite = !Device.Favorite; SaveDevice(); }
    [RelayCommand] private void ToggleKnown() { Device.Known = !Device.Known; SaveDevice(); }
    [RelayCommand] private async Task Ping() { if (Device.Ip is null) return; if (Device.IsDemo) { PingText = L.T("Demo cihazı gerçek değildir; ping gönderilmedi."); return; } PingText = L.T("Ölçülüyor…"); PingSeries? r = null; if (await Run(async ct => r = await Host.Prober.SeriesAsync(Device.Ip, 4, null, ct))) PingText = r!.Received == 0 ? L.T("Yanıt yok (4 paket). Bazı cihazlar ping'i engeller.") : L.T("{0}/{1} yanıt · ortalama {2:0.#} ms", r.Received, r.Sent, r.Average!); else PingText = null; }
    [RelayCommand] private void AddToMonitor() { if (Device.Ip is null) return; if (Host.Store.Targets().Any(t => t.DeviceId == Device.Id)) { Ui.Notify(L.T("Bu cihaz zaten izleniyor."), ToastKind.Info); return; } Host.Store.Save(new MonitorTarget { Name = Name, Address = Device.Ip, Role = TargetRole.Device, DeviceId = Device.Id }); Ui.Notify(L.T("{0} ağ izlemeye eklendi.", Name)); }
    [RelayCommand] private void Configure() { if (Suggestion is null) return; if (Suggestion.Route == IntegrationRoute.Camera) Ctx.Navigator.Go("cameras", Device); else Ctx.Navigator.Go("integrations", (Suggestion.Type, Device.Ip ?? "")); }
    [RelayCommand] private void Merge() { var d = new PickDialog(Ctx, L.T("Aynı cihazla birleştir"), L.T("“{0}” kaydı seçtiğiniz cihaza katılır; notlar ve etiketler korunur. İki farklı MAC adresi birleştirilemez.", Name), [.. Host.Registry.InHome(Device.HomeId).Where(x => !x.IsSmart && x.Id != Device.Id).Select(x => new Option<long>($"{x.DisplayName} · {x.Ip} {x.Mac}", x.Id))]); if (Ui.ShowDialog(d) && d.Choice is { } c && Try(() => Host.Registry.MergeInto(Device.Id, c.Value))) { Ui.Notify(L.T("Kayıtlar birleştirildi.")); Ctx.Navigator.Go("devices", c.Value); } }
    [RelayCommand] private void Delete() { if (!Ui.Confirm(L.T("Cihazı sil"), L.T("{0} ve geçmişi silinecek. Cihaz hâlâ ağdaysa sonraki taramada yeni cihaz olarak yeniden görünür.", Name), L.T("Sil"), true)) return; Host.Registry.Delete(Device.Id); _changed(); }
}

public sealed partial class PickDialog : DialogViewModel
{
    public PickDialog(Context c, string title, string message, IReadOnlyList<Option<long>> items) : base(c) { Title = title; Message = message; Items = items; }
    public string Message { get; } public IReadOnlyList<Option<long>> Items { get; } [ObservableProperty, NotifyCanExecuteChangedFor(nameof(OkCommand))] public partial Option<long>? Choice { get; set; }
    private bool CanOk => Choice is not null; [RelayCommand(CanExecute = nameof(CanOk))] private void Ok() => Close(true);
}
