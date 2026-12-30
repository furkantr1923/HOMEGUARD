using System.Net;
using HomeGuard.Core;

namespace HomeGuard.RouterIntegrations;

public enum RouterFeatureId { Info, Firmware, Clients, Wifi, GuestNetwork, Dhcp, Dns, Upnp, PortForwards, Reboot }
/// <summary>Desteklenmeyen özellik gizlenmez: pasif gösterilir ve nedeni yazılır.</summary>
public sealed record RouterFeature(RouterFeatureId Id, bool Supported, string Reason)
{
    public string Name => L.T(Id switch { RouterFeatureId.Info => "Marka ve model", RouterFeatureId.Firmware => "Firmware bilgisi", RouterFeatureId.Clients => "Bağlı cihaz listesi", RouterFeatureId.Wifi => "Wi-Fi ayarları", RouterFeatureId.GuestNetwork => "Misafir ağı", RouterFeatureId.Dhcp => "DHCP bilgileri", RouterFeatureId.Dns => "DNS bilgileri", RouterFeatureId.Upnp => "UPnP durumu", RouterFeatureId.PortForwards => "Port yönlendirmeleri", _ => "Yeniden başlatma" });
}
public sealed record RouterClient(string Name, string Ip, string Mac, string Detail);
public sealed record WifiNetwork(string Id, string Ssid, bool Enabled, string Security, string Network, bool LooksLikeGuest);
public sealed record PortForward(string Name, string Protocol, string ExternalPort, string InternalAddress, bool Enabled, string Source);
public sealed record RouterSnapshot
{
    public string? Gateway { get; init; } public string? Mac { get; init; } public string? Manufacturer { get; init; } public string? Model { get; init; } public string? ModelSource { get; init; } public string? Firmware { get; init; } public string? ExternalIp { get; init; } public string? ManagementUrl { get; init; }
    public string? Dhcp { get; init; } public string? Dns { get; init; } public TimeSpan? Uptime { get; init; } public bool? UpnpEnabled { get; init; }
    public IReadOnlyList<RouterClient>? Clients { get; init; } public IReadOnlyList<WifiNetwork>? Wifi { get; init; } public IReadOnlyList<PortForward>? Forwards { get; init; }
    public IReadOnlyList<RouterFeature> Features { get; init; } = []; public string? Warning { get; init; } public DateTime At { get; init; } = DateTime.UtcNow;
}

/// <summary>Router üreticisinin belgelenmiş yönetim arayüzü. Yalnızca kullanıcının yapılandırdığı yetkili hesapla kullanılır.</summary>
public interface IRouterIntegration : IDisposable
{
    string Name { get; }
    Task ConnectAsync(CancellationToken ct);
    Task<RouterSnapshot> ReadAsync(RouterSnapshot basic, CancellationToken ct);
    Task SetWifiAsync(string id, bool enabled, CancellationToken ct);
    Task RebootAsync(CancellationToken ct);
}
