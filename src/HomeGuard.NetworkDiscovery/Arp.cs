using System.Net;
using System.Runtime.InteropServices;
using HomeGuard.Core;

namespace HomeGuard.NetworkDiscovery;

public interface IArpSource
{
    /// <summary>İşletim sisteminin bildiği IP → MAC eşlemeleri.</summary>
    IReadOnlyDictionary<IPAddress, string> Table();
    /// <summary>Tek bir yerel adres için ARP sorgusu gönderir (ping'i engelleyen cihazları da bulur).</summary>
    string? Resolve(IPAddress ip, IPAddress source);
}

public sealed class SystemArp : IArpSource
{
    public IReadOnlyDictionary<IPAddress, string> Table()
    {
        try { return OperatingSystem.IsWindows() ? WindowsTable() : LinuxTable(); }
        catch (Exception e) when (e is IOException or DllNotFoundException or EntryPointNotFoundException) { return new Dictionary<IPAddress, string>(); }
    }

    public string? Resolve(IPAddress ip, IPAddress source)
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            var mac = new byte[6]; var len = 6;
            return SendARP(BitConverter.ToInt32(ip.GetAddressBytes()), BitConverter.ToInt32(source.GetAddressBytes()), mac, ref len) == 0 && len == 6 ? Mac.Normalize(Convert.ToHexString(mac)) : null;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return null; }
    }

    private static Dictionary<IPAddress, string> LinuxTable()
    {
        var d = new Dictionary<IPAddress, string>();
        foreach (var line in File.ReadLines("/proc/net/arp").Skip(1))
        {
            var p = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (p.Length >= 4 && p[2] != "0x0" && IPAddress.TryParse(p[0], out var ip) && Mac.Normalize(p[3]) is { } mac) d[ip] = mac;
        }
        return d;
    }

    private static Dictionary<IPAddress, string> WindowsTable()
    {
        var d = new Dictionary<IPAddress, string>(); var size = 0;
        _ = GetIpNetTable(IntPtr.Zero, ref size, false);
        if (size <= 0) return d;
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (GetIpNetTable(buffer, ref size, false) != 0) return d;
            var count = Marshal.ReadInt32(buffer); var row = Marshal.SizeOf<IpNetRow>();
            for (var i = 0; i < count; i++)
            {
                var r = Marshal.PtrToStructure<IpNetRow>(buffer + 4 + i * row);
                if (r.PhysAddrLen != 6 || r.Type == 2) continue; // 2 = invalid entry
                if (Mac.Normalize(Convert.ToHexString(r.PhysAddr, 0, 6)) is { } mac) d[new IPAddress(BitConverter.GetBytes(r.Addr))] = mac;
            }
        }
        finally { Marshal.FreeHGlobal(buffer); }
        return d;
    }

    [StructLayout(LayoutKind.Sequential)] private struct IpNetRow { public int Index; public int PhysAddrLen; [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public byte[] PhysAddr; public int Addr; public int Type; }
    [DllImport("iphlpapi.dll")] private static extern int SendARP(int destIp, int srcIp, byte[] mac, ref int length);
    [DllImport("iphlpapi.dll")] private static extern int GetIpNetTable(IntPtr table, ref int size, bool order);
}
