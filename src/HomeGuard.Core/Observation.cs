using System.Net;

namespace HomeGuard.Core;

public sealed record OpenPort(int Port, string Service);

/// <summary>Keşif sırasında tek bir adres hakkında toplanan kanıtlar. Boş alan "öğrenilemedi" demektir.</summary>
public sealed class HostObservation(IPAddress ip)
{
    public IPAddress Ip { get; } = ip;
    public string? Mac { get; set; }
    public string? Vendor { get; set; }
    public string? Hostname { get; set; }
    public string? FriendlyName { get; set; }
    public string? Model { get; set; }
    public string? ModelSource { get; set; }
    public string? Manufacturer { get; set; }
    public DeviceKind Kind { get; set; }
    /// <summary>Tür, cihazın kendi bildirimine değil ipuçlarına dayanıyorsa true.</summary>
    public bool KindIsGuess { get; set; } = true;
    public double? RttMs { get; set; }
    public bool IsSelf { get; set; }
    public bool IsGateway { get; set; }
    public SortedSet<string> Sources { get; } = [];
    public HashSet<string> MdnsServices { get; } = [];
    public HashSet<string> UpnpTypes { get; } = [];
    public string? UpnpLocation { get; set; }
    /// <summary>null: port denetimi yapılmadı.</summary>
    public List<OpenPort>? Ports { get; set; }
}
