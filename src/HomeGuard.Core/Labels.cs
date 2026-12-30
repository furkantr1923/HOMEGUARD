namespace HomeGuard.Core;

/// <summary>Enum değerlerinin ekranda ve raporlarda görünen adları.</summary>
public static class Labels
{
    public static string Of(object? v) => v switch
    {
        DeviceKind k => L.T(k switch
        {
            DeviceKind.Router => "Router / Modem", DeviceKind.AccessPoint => "Erişim noktası", DeviceKind.Computer => "Bilgisayar", DeviceKind.Server => "Sunucu", DeviceKind.Nas => "NAS / Depolama", DeviceKind.Phone => "Telefon", DeviceKind.Tablet => "Tablet",
            DeviceKind.Printer => "Yazıcı", DeviceKind.Tv => "Televizyon", DeviceKind.MediaPlayer => "Medya oynatıcı", DeviceKind.GameConsole => "Oyun konsolu", DeviceKind.Camera => "Kamera", DeviceKind.Light => "Ampul / Işık", DeviceKind.Plug => "Akıllı priz", DeviceKind.Switch => "Anahtar",
            DeviceKind.Sensor => "Sensör", DeviceKind.BinarySensor => "Durum sensörü", DeviceKind.Climate => "Termostat", DeviceKind.Cover => "Perde / Kapı", DeviceKind.Fan => "Fan", DeviceKind.Lock => "Kilit", DeviceKind.Hub => "Akıllı ev merkezi", DeviceKind.IoT => "IoT cihazı", DeviceKind.Other => "Diğer", _ => "Bilinmiyor"
        }),
        DeviceStatus s => L.T(s switch { DeviceStatus.Online => "Çevrimiçi", DeviceStatus.Offline => "Çevrimdışı", _ => "Bilinmiyor" }),
        SupportLevel s => L.T(s switch { SupportLevel.Discovered => "Keşfedildi", SupportLevel.Monitorable => "İzlenebiliyor", SupportLevel.Controllable => "Kontrol edilebiliyor", SupportLevel.Partial => "Kısmen destekleniyor", SupportLevel.Disconnected => "Bağlantısı kesildi", SupportLevel.NotConfigured => "Entegrasyon yapılandırılmamış", _ => "Desteklenmiyor" }),
        LinkState s => L.T(s switch { LinkState.NotConfigured => "Yapılandırılmamış", LinkState.Disabled => "Devre dışı", LinkState.Connecting => "Bağlanıyor", LinkState.Connected => "Bağlı", LinkState.Disconnected => "Bağlantı yok", LinkState.AuthenticationFailed => "Kimlik doğrulanamadı", _ => "Sertifika onayı bekliyor" }),
        CommandOutcome o => L.T(o switch { CommandOutcome.Confirmed => "Onaylandı", CommandOutcome.Unconfirmed => "Yanıt alınamadı", _ => "Başarısız" }),
        Severity s => L.T(s switch { Severity.Critical => "Önemli", Severity.Warning => "Uyarı", _ => "Bilgi" }),
        NotificationKind n => L.T(n switch
        {
            NotificationKind.NewDevice => "Yeni cihaz", NotificationKind.UnknownDevice => "Bilinmeyen cihaz", NotificationKind.DeviceOffline => "Cihaz çevrimdışı", NotificationKind.InternetOutage => "İnternet kesintisi", NotificationKind.HighLatency => "Yüksek gecikme", NotificationKind.SensorAlert => "Sensör uyarısı",
            NotificationKind.AutomationError => "Otomasyon hatası", NotificationKind.CameraProblem => "Kamera bağlantı sorunu", NotificationKind.RouterProblem => "Router bağlantı sorunu", NotificationKind.IntegrationProblem => "Entegrasyon sorunu", NotificationKind.Automation => "Otomasyon bildirimi", NotificationKind.Security => "Güvenlik uyarısı", _ => "Sistem"
        }),
        EventCategory e => L.T(e switch { EventCategory.Network => "Ağ", EventCategory.Device => "Cihaz", EventCategory.SmartHome => "Akıllı ev", EventCategory.Automation => "Otomasyon", EventCategory.Camera => "Kamera", EventCategory.Security => "Güvenlik", EventCategory.Integration => "Entegrasyon", _ => "Sistem" }),
        ProbeKind p => p switch { ProbeKind.Ping => "Ping (ICMP)", ProbeKind.Tcp => L.T("TCP bağlantısı"), ProbeKind.Dns => L.T("DNS sorgusu"), _ => "HTTP" },
        TargetRole r => L.T(r switch { TargetRole.Gateway => "Ağ geçidi", TargetRole.Internet => "İnternet", TargetRole.Dns => "DNS", TargetRole.Device => "Yerel cihaz", _ => "Özel hedef" }),
        TaskKind t => L.T(t switch { TaskKind.NetworkScan => "Ağ taraması", TaskKind.DeviceCommand => "Cihaz komutu", TaskKind.GroupCommand => "Grup komutu", TaskKind.RunAutomation => "Otomasyon çalıştır", TaskKind.Backup => "Yedek al", TaskKind.Report => "Rapor oluştur", _ => "Hız testi" }),
        Recurrence r => L.T(r switch { Recurrence.Once => "Tek seferlik", Recurrence.Daily => "Her gün", Recurrence.Weekly => "Belirli günler", _ => "Aralıklarla" }),
        CommandKind c => L.T(c switch
        {
            CommandKind.TurnOn => "Aç", CommandKind.TurnOff => "Kapat", CommandKind.Toggle => "Durumunu değiştir", CommandKind.SetBrightness => "Parlaklığı ayarla", CommandKind.SetColor => "Rengi ayarla", CommandKind.SetColorTemperature => "Renk sıcaklığını ayarla", CommandKind.SetTemperature => "Hedef sıcaklığı ayarla", CommandKind.SetMode => "Modu ayarla",
            CommandKind.Open => "Perdeyi/kapıyı aç", CommandKind.Close => "Perdeyi/kapıyı kapat", CommandKind.Stop => "Durdur", CommandKind.SetPosition => "Konumu ayarla", CommandKind.SetFanSpeed => "Fan hızını ayarla", CommandKind.Lock => "Kilitle", CommandKind.Unlock => "Kilidi aç", CommandKind.Play => "Oynat", CommandKind.Pause => "Duraklat", _ => "Sesi ayarla"
        }),
        Capability c => string.Join(", ", Enum.GetValues<Capability>().Where(x => x is not (Capability.None or Capability.Controls) && c.HasFlag(x)).Select(Cap)),
        null => "", _ => v.ToString() ?? ""
    };

    public static string Cap(Capability c) => L.T(c switch
    {
        Capability.OnOff => "Açma/kapatma", Capability.Brightness => "Parlaklık", Capability.Color => "Renk", Capability.ColorTemperature => "Renk sıcaklığı", Capability.TargetTemperature => "Hedef sıcaklık", Capability.Position => "Konum", Capability.OpenClose => "Açma/kapama hareketi", Capability.FanSpeed => "Fan hızı",
        Capability.Lock => "Kilit", Capability.MediaPlayback => "Oynatma", Capability.Volume => "Ses", Capability.ReadValue => "Değer okuma", Capability.ReadBinary => "Durum okuma", Capability.Energy => "Enerji ölçümü", Capability.Snapshot => "Anlık görüntü", Capability.Mode => "Mod", _ => ""
    });
}
