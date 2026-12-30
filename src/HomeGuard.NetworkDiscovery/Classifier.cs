using HomeGuard.Core;

namespace HomeGuard.NetworkDiscovery;

/// <summary>Toplanan kanıttan cihaz türünü çıkarır. Cihazın kendi bildirimi "kesin", geri kalan her şey "tahmin" sayılır.</summary>
public static class Classifier
{
    private static readonly (string Service, DeviceKind Kind)[] Declared =
    [
        ("_ipp._tcp", DeviceKind.Printer), ("_ipps._tcp", DeviceKind.Printer), ("_printer._tcp", DeviceKind.Printer), ("_hue._tcp", DeviceKind.Hub), ("_home-assistant._tcp", DeviceKind.Hub), ("_shelly._tcp", DeviceKind.IoT), ("_esphomelib._tcp", DeviceKind.IoT),
        ("_matter._tcp", DeviceKind.IoT), ("_matterc._udp", DeviceKind.IoT), ("_androidtvremote2._tcp", DeviceKind.Tv), ("_axis-video._tcp", DeviceKind.Camera), ("_rtsp._tcp", DeviceKind.Camera), ("_sonos._tcp", DeviceKind.MediaPlayer), ("_googlecast._tcp", DeviceKind.MediaPlayer), ("_airplay._tcp", DeviceKind.MediaPlayer), ("_nvstream._tcp", DeviceKind.Computer), ("_workstation._tcp", DeviceKind.Computer)
    ];
    private static readonly (string Text, DeviceKind Kind)[] Hints =
    [
        ("iphone", DeviceKind.Phone), ("galaxy", DeviceKind.Phone), ("android", DeviceKind.Phone), ("redmi", DeviceKind.Phone), ("pixel", DeviceKind.Phone), ("ipad", DeviceKind.Tablet), ("tablet", DeviceKind.Tablet), ("macbook", DeviceKind.Computer), ("laptop", DeviceKind.Computer), ("desktop", DeviceKind.Computer), ("notebook", DeviceKind.Computer),
        ("playstation", DeviceKind.GameConsole), ("ps5", DeviceKind.GameConsole), ("ps4", DeviceKind.GameConsole), ("xbox", DeviceKind.GameConsole), ("nintendo", DeviceKind.GameConsole), ("synology", DeviceKind.Nas), ("qnap", DeviceKind.Nas), ("diskstation", DeviceKind.Nas), ("printer", DeviceKind.Printer), ("laserjet", DeviceKind.Printer), ("epson", DeviceKind.Printer), ("brother", DeviceKind.Printer),
        ("hikvision", DeviceKind.Camera), ("dahua", DeviceKind.Camera), ("ipcam", DeviceKind.Camera), ("camera", DeviceKind.Camera), ("reolink", DeviceKind.Camera), ("shelly", DeviceKind.IoT), ("espressif", DeviceKind.IoT), ("tuya", DeviceKind.IoT), ("tapo", DeviceKind.IoT), ("tasmota", DeviceKind.IoT), ("signify", DeviceKind.Hub), ("philips lighting", DeviceKind.Hub),
        ("roku", DeviceKind.MediaPlayer), ("chromecast", DeviceKind.MediaPlayer), ("bravia", DeviceKind.Tv), ("smarttv", DeviceKind.Tv), ("webos", DeviceKind.Tv), ("ubiquiti", DeviceKind.AccessPoint), ("raspberry", DeviceKind.Server)
    ];

    public static void Classify(HostObservation o)
    {
        if (o.IsGateway) { Set(DeviceKind.Router, false); return; }
        foreach (var t in o.UpnpTypes)
        {
            if (t.Contains("InternetGatewayDevice")) { Set(DeviceKind.Router, false); return; }
            if (t.Contains("dial-multiscreen") || t.Contains("MediaRenderer")) { var tv = $"{o.FriendlyName} {o.Model}".Contains("tv", StringComparison.OrdinalIgnoreCase); Set(tv ? DeviceKind.Tv : DeviceKind.MediaPlayer, tv); return; }
            if (t.Contains(":Printer:")) { Set(DeviceKind.Printer, false); return; }
        }
        foreach (var (service, kind) in Declared) if (o.MdnsServices.Contains(service)) { Set(kind, false); return; }
        var text = $"{o.Hostname} {o.FriendlyName} {o.Manufacturer} {o.Model} {o.Vendor}".ToLowerInvariant();
        foreach (var (hint, kind) in Hints) if (text.Contains(hint)) { Set(kind, true); return; }
        if (o.IsSelf) { Set(DeviceKind.Computer, false); return; }
        if (o.Ports is { Count: > 0 } ports)
        {
            bool Has(int p) => ports.Any(x => x.Port == p);
            var kind = Has(9100) || Has(631) ? DeviceKind.Printer : Has(554) ? DeviceKind.Camera : Has(8123) ? DeviceKind.Hub : Has(3389) || Has(135) || (Has(445) && !Has(5000)) ? DeviceKind.Computer : Has(5000) && Has(445) ? DeviceKind.Nas : Has(1883) || Has(6053) ? DeviceKind.IoT : Has(22) ? DeviceKind.Server : DeviceKind.Unknown;
            if (kind != DeviceKind.Unknown) { Set(kind, true); return; }
        }
        if (o.Mac is not null && Mac.IsRandomized(o.Mac)) { Set(DeviceKind.Phone, true); return; }
        Set(DeviceKind.Unknown, true);
        void Set(DeviceKind kind, bool guess) { o.Kind = kind; o.KindIsGuess = guess; }
    }
}
