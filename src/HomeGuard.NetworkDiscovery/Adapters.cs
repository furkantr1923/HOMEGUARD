using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using HomeGuard.Core;

namespace HomeGuard.NetworkDiscovery;

public sealed record AdapterInfo(string Id, string Name, string Description, NetworkInterfaceType Type, IPAddress Ip, Subnet Subnet, IPAddress? Gateway, string? Mac, IReadOnlyList<IPAddress> Dns, long SpeedBps, bool? DhcpEnabled, IPAddress? DhcpServer, TimeSpan? DhcpLease, bool LooksLikeVpn)
{
    public bool IsWireless => Type == NetworkInterfaceType.Wireless80211;
    public string TypeText => LooksLikeVpn ? L.T("VPN / sanal (tahmin)") : IsWireless ? "Wi-Fi" : Type is NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet ? "Ethernet" : Type.ToString();
}

public interface INetworkAdapters { IReadOnlyList<AdapterInfo> All(); AdapterInfo? Primary(); }

public sealed class SystemNetworkAdapters : INetworkAdapters
{
    private static readonly string[] VpnHints = ["vpn", "wireguard", "tap-", "tap ", "tun", "openvpn", "nordlynx", "tailscale", "zerotier", "wintun", "anyconnect", "fortinet", "globalprotect", "hyper-v", "virtualbox", "vmware", "vethernet", "docker"];

    public IReadOnlyList<AdapterInfo> All()
    {
        var list = new List<AdapterInfo>();
        foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (n.OperationalStatus is not (OperationalStatus.Up or OperationalStatus.Unknown) || n.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            var p = n.GetIPProperties();
            foreach (var u in p.UnicastAddresses.Where(u => u.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(u.Address)))
            {
                bool? dhcp = null; IPAddress? server = null; TimeSpan? lease = null;
                if (OperatingSystem.IsWindows())
                    try { dhcp = p.GetIPv4Properties()?.IsDhcpEnabled; server = p.DhcpServerAddresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork); if (u.DhcpLeaseLifetime is > 0 and < uint.MaxValue) lease = TimeSpan.FromSeconds(u.DhcpLeaseLifetime); }
                    catch (NetworkInformationException) { }
                var gateway = p.GatewayAddresses.Select(g => g.Address).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any));
                var text = $"{n.Name} {n.Description}".ToLowerInvariant();
                var vpn = n.NetworkInterfaceType is NetworkInterfaceType.Ppp or NetworkInterfaceType.Tunnel || VpnHints.Any(text.Contains);
                var prefix = u.PrefixLength is > 0 and <= 32 ? u.PrefixLength : 24;
                long speed = 0; try { speed = n.Speed; } catch (Exception e) when (e is PlatformNotSupportedException or NetworkInformationException) { }
                list.Add(new(n.Id, n.Name, n.Description, n.NetworkInterfaceType, u.Address, Subnet.Of(u.Address, prefix), gateway, Mac.Normalize(n.GetPhysicalAddress().ToString()),
                    [.. p.DnsAddresses.Where(a => a.AddressFamily == AddressFamily.InterNetwork || !a.IsIPv6SiteLocal)], speed, dhcp, server, lease, vpn));
            }
        }
        return [.. list.OrderBy(a => a.LooksLikeVpn).ThenBy(a => a.Gateway is null).ThenBy(a => a.Type is not (NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211))];
    }
    public AdapterInfo? Primary() => All().FirstOrDefault(a => Net.IsPrivate(a.Ip) && !a.LooksLikeVpn) ?? All().FirstOrDefault();
}
