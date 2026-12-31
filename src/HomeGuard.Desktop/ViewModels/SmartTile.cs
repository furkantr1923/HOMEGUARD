using System.Windows.Threading;

namespace HomeGuard.Desktop.ViewModels;

/// <summary>Bir akıllı cihazın kontrol kartı. Yalnızca cihazın bildirdiği yetenekler görünür.</summary>
public sealed partial class SmartTile : ObservableObject
{
    private readonly Context _ctx; private bool _loading; private readonly Dictionary<CommandKind, DispatcherTimer> _pending = [];
    public Device Device { get; private set; } public long Id => Device.Id; private Capability C => Device.Capabilities; private bool H(Capability c) => (C & c) != 0;
    public bool HasSwitch => H(Capability.OnOff); public bool HasBrightness => H(Capability.Brightness); public bool HasColor => H(Capability.Color); public bool HasColorTemperature => H(Capability.ColorTemperature); public bool HasPosition => H(Capability.Position); public bool HasOpenClose => H(Capability.OpenClose); public bool HasTemperature => H(Capability.TargetTemperature); public bool HasFan => H(Capability.FanSpeed); public bool HasLock => H(Capability.Lock); public bool HasMedia => H(Capability.MediaPlayback); public bool HasVolume => H(Capability.Volume); public bool HasMode => H(Capability.Mode); public bool IsReadOnly => (C & Capability.Controls) == 0;
    public static string[] Swatches { get; } = ["#FFB36B", "#FFE2B0", "#FFFFFF", "#A7D3FF", "#5B7CFF", "#B26BFF", "#FF6B9D", "#FF5A4F", "#5FD08A"]; public static string[] Modes { get; } = ["off", "heat", "cool", "heat_cool", "auto"];
    public string Name => Device.DisplayName; public string Icon => KindIcon.Of(Device.Kind); public bool IsDemo => Device.IsDemo;
    [ObservableProperty] public partial bool IsOn { get; set; }
    [ObservableProperty] public partial bool Available { get; set; }
    [ObservableProperty] public partial string StatusText { get; set; } = "";
    [ObservableProperty] public partial string? Extra { get; set; }
    [ObservableProperty] public partial string? LampColor { get; set; }
    [ObservableProperty] public partial double Brightness { get; set; }
    [ObservableProperty] public partial double ColorTemperature { get; set; } = 3000;
    [ObservableProperty] public partial double Position { get; set; }
    [ObservableProperty] public partial double Fan { get; set; }
    [ObservableProperty] public partial double Volume { get; set; }
    [ObservableProperty] public partial double Target { get; set; } = 21;
    [ObservableProperty] public partial string? Mode { get; set; }
    [ObservableProperty] public partial bool IsSending { get; set; }
    [ObservableProperty] public partial string? Result { get; set; }
    [ObservableProperty] public partial Controls.Tone ResultTone { get; set; }

    public SmartTile(Context ctx, Device d) { _ctx = ctx; Device = d; Update(d); }
    public void Update(Device d)
    {
        Device = d; _loading = true; var s = _ctx.Host.SmartHome.StateOf(d.Id); Available = s?.Available == true; IsOn = s is { Available: true, On: true };
        if (s is not null) { Brightness = s.Brightness ?? Brightness; ColorTemperature = s.ColorTemperature ?? ColorTemperature; Position = s.Position ?? Position; Fan = s.FanSpeed ?? Fan; Volume = s.Volume ?? Volume; Target = s.TargetTemperature ?? Target; Mode = s.Mode; LampColor = d.Kind == DeviceKind.Light && IsOn ? s.Color ?? "#FFC46B" : null; }
        StatusText = Describe(d, s); Extra = string.Join(" · ", new[] { s?.PowerWatts is { } w ? $"{w.ToString("0.#", L.Culture)} W" : null, s?.EnergyKwh is { } e ? $"{e.ToString("0.0", L.Culture)} kWh" : null, s?.Humidity is { } h && d.Kind != DeviceKind.Sensor ? L.T("nem %{0}", h.ToString("0", L.Culture)) : null, s?.Battery is { } b ? L.T("pil %{0}", b.ToString("0", L.Culture)) : null }.OfType<string>()); _loading = false; OnPropertyChanged(string.Empty);
    }
    public static string Describe(Device d, EntityState? s)
    {
        if (s is null) return L.T("Durum henüz okunmadı"); if (!s.Available) return L.T("Erişilemiyor"); string N(double? v, string f = "0.#") => v?.ToString(f, L.Culture) ?? "—"; var onOff = s.On is null ? L.T("Bilinmiyor") : s.On.Value ? L.T("Açık") : L.T("Kapalı");
        return d.Kind switch
        {
            DeviceKind.Sensor => s.Value is null ? s.Raw.Length > 0 ? s.Raw : "—" : $"{N(s.Value)} {s.Unit}".Trim(), DeviceKind.BinarySensor => s.On is null ? "—" : s.On.Value ? L.T("Etkin") : L.T("Sakin"), DeviceKind.Climate => L.T("{0}° · hedef {1}°", N(s.CurrentTemperature), N(s.TargetTemperature)), DeviceKind.Cover => s.Position is { } p ? p <= 0 ? L.T("Kapalı") : L.T("%{0} açık", N(p, "0")) : onOff,
            DeviceKind.Lock => s.On == true ? L.T("Kilitli") : L.T("Kilit açık"), DeviceKind.Light when s.On == true && s.Brightness is { } b => L.T("Açık · %{0}", N(b, "0")), DeviceKind.Fan when s.On == true && s.FanSpeed is { } f => L.T("Açık · %{0}", N(f, "0")), DeviceKind.MediaPlayer or DeviceKind.Tv => s.Mode is null ? onOff : L.T(s.Mode switch { "playing" => "Oynatılıyor", "paused" => "Duraklatıldı", "off" or "standby" => "Kapalı", "idle" => "Boşta", _ => "Açık" }), DeviceKind.Camera => L.T("Anlık görüntü"), _ => onOff
        };
    }
    private void Debounced(CommandKind kind, Func<double> value) { if (_loading) return; if (!_pending.TryGetValue(kind, out var t)) { _pending[kind] = t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) }; t.Tick += async (_, _) => { t.Stop(); await Send(new(kind, Math.Round(value()))); }; } t.Stop(); t.Start(); }
    partial void OnBrightnessChanged(double value) => Debounced(CommandKind.SetBrightness, () => Brightness); partial void OnColorTemperatureChanged(double value) => Debounced(CommandKind.SetColorTemperature, () => ColorTemperature); partial void OnPositionChanged(double value) => Debounced(CommandKind.SetPosition, () => Position); partial void OnFanChanged(double value) => Debounced(CommandKind.SetFanSpeed, () => Fan); partial void OnVolumeChanged(double value) => Debounced(CommandKind.SetVolume, () => Volume);
    partial void OnModeChanged(string? value) { if (!_loading && value is not null) _ = Send(new(CommandKind.SetMode, Text: value)); }

    public async Task Send(DeviceCommand c)
    {
        IsSending = true; Result = null; try { var r = await Task.Run(() => _ctx.Host.SmartHome.SendAsync(Id, c, L.T("Elle"))); ResultTone = Tones.Of(r.Outcome); Result = r.Outcome == CommandOutcome.Confirmed ? null : r.Message; }
        finally { IsSending = false; Update(_ctx.Host.Registry.Find(Id) ?? Device); }
    }
    [RelayCommand] private Task Toggle() => Send(new(IsOn ? CommandKind.TurnOff : CommandKind.TurnOn));
    [RelayCommand] private Task SetColor(string hex) => Send(new(CommandKind.SetColor, Text: hex));
    [RelayCommand] private Task Do(string kind) { var k = Enum.Parse<CommandKind>(kind); if (k == CommandKind.Unlock && !_ctx.Ui.Confirm(L.T("Kilidi aç"), L.T("{0} kilidi açılacak. Emin misiniz?", Name), L.T("Kilidi aç"), true)) return Task.CompletedTask; return Send(new(k)); }
    [RelayCommand] private Task Warmer() => Send(new(CommandKind.SetTemperature, Math.Min(35, Target + .5))); [RelayCommand] private Task Cooler() => Send(new(CommandKind.SetTemperature, Math.Max(5, Target - .5)));
    [RelayCommand] private async Task Refresh() { IsSending = true; try { await Task.Run(() => _ctx.Host.SmartHome.RefreshAsync(Id, default)); Result = null; } catch (Exception e) { ResultTone = Controls.Tone.Bad; Result = Net.Explain(e).Message; } finally { IsSending = false; Update(Device); } }
    [RelayCommand] private void Details() => _ctx.Navigator.Go("devices", Id);
}
