using System.Runtime.InteropServices;
using System.Text;
using HomeGuard.Core;

namespace HomeGuard.NetworkMonitoring;

public sealed record WifiInfo(string Interface, string Ssid, string Bssid, int SignalPercent, int Channel, string Band, string Standard, string Security, bool SecurityIsWeak, double RxMbps, double TxMbps);

/// <summary>Bağlı Wi-Fi ağının bilgileri yalnızca Windows WLAN API'sinden okunur. API yoksa ya da izin verilmezse null döner; tahmin üretilmez.</summary>
public static class Wifi
{
    public static WifiInfo? Current(out string? reason)
    {
        reason = null;
        if (!OperatingSystem.IsWindows()) { reason = L.T("Wi-Fi bilgisi yalnızca Windows'ta okunabilir."); return null; }
        var handle = IntPtr.Zero; var list = IntPtr.Zero;
        try
        {
            if (WlanOpenHandle(2, IntPtr.Zero, out _, out handle) != 0 || WlanEnumInterfaces(handle, IntPtr.Zero, out list) != 0) { reason = L.T("Windows kablosuz ağ hizmeti çalışmıyor."); return null; }
            var count = Marshal.ReadInt32(list);
            for (var i = 0; i < count; i++)
            {
                var info = Marshal.PtrToStructure<InterfaceInfo>(list + 8 + i * Marshal.SizeOf<InterfaceInfo>());
                if (info.State != 1) continue; // connected
                var guid = info.Guid;
                var code = WlanQueryInterface(handle, ref guid, 7, IntPtr.Zero, out _, out var data, IntPtr.Zero);
                if (code != 0) { reason = code == 5 ? L.T("Windows konum izni kapalı olduğu için Wi-Fi bilgisi verilmiyor (Ayarlar > Gizlilik > Konum).") : L.T("Wi-Fi bilgisi alınamadı ({0}).", code); return null; }
                var c = Marshal.PtrToStructure<ConnectionAttributes>(data); WlanFreeMemory(data);
                var channel = 0;
                if (WlanQueryInterface(handle, ref guid, 8, IntPtr.Zero, out _, out data, IntPtr.Zero) == 0) { channel = Marshal.ReadInt32(data); WlanFreeMemory(data); }
                var a = c.Association; var ssid = Encoding.UTF8.GetString(a.Ssid.Data, 0, (int)Math.Min(32, a.Ssid.Length));
                var auth = c.Security.Enabled == 0 ? L.T("Açık (şifresiz)") : c.Security.Auth switch { 1 => c.Security.Cipher is 1 or 5 or 0x101 ? "WEP" : L.T("Açık (şifresiz)"), 2 => "WEP", 3 or 4 => "WPA", 6 => "WPA2-Enterprise", 7 => "WPA2-Personal", 8 or 11 => "WPA3-Enterprise", 9 => "WPA3-Personal", 10 => "OWE", _ => L.T("Bilinmiyor") };
                var weak = c.Security.Enabled == 0 || auth is "WEP" or "WPA";
                return new(info.Description, ssid, string.Join(":", a.Bssid.Select(b => b.ToString("X2"))), (int)a.Signal, channel, channel is 0 ? "?" : channel <= 14 ? "2,4 GHz" : L.T("5/6 GHz"), a.Phy switch { 4 => "802.11a", 5 => "802.11b", 6 => "802.11g", 7 => "Wi-Fi 4 (n)", 8 => "Wi-Fi 5 (ac)", 10 => "Wi-Fi 6 (ax)", 11 => "Wi-Fi 7 (be)", _ => "?" }, auth, weak, a.Rx / 1000.0, a.Tx / 1000.0);
            }
            reason = count == 0 ? L.T("Bu bilgisayarda Wi-Fi bağdaştırıcısı yok.") : L.T("Wi-Fi'a bağlı değilsiniz (kablolu bağlantı).");
            return null;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { reason = L.T("Windows kablosuz ağ API'si bulunamadı."); return null; }
        finally { if (list != IntPtr.Zero) WlanFreeMemory(list); if (handle != IntPtr.Zero) _ = WlanCloseHandle(handle, IntPtr.Zero); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct InterfaceInfo { public Guid Guid; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Description; public int State; }
    [StructLayout(LayoutKind.Sequential)] private struct Dot11Ssid { public uint Length; [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] Data; }
    [StructLayout(LayoutKind.Sequential)] private struct Association { public Dot11Ssid Ssid; public int BssType; [MarshalAs(UnmanagedType.ByValArray, SizeConst = 6)] public byte[] Bssid; public int Phy; public uint PhyIndex; public uint Signal; public uint Rx; public uint Tx; }
    [StructLayout(LayoutKind.Sequential)] private struct Security { public int Enabled; public int OneX; public int Auth; public int Cipher; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct ConnectionAttributes { public int State; public int Mode; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Profile; public Association Association; public Security Security; }
    [DllImport("wlanapi.dll")] private static extern uint WlanOpenHandle(uint version, IntPtr reserved, out uint negotiated, out IntPtr handle);
    [DllImport("wlanapi.dll")] private static extern uint WlanCloseHandle(IntPtr handle, IntPtr reserved);
    [DllImport("wlanapi.dll")] private static extern uint WlanEnumInterfaces(IntPtr handle, IntPtr reserved, out IntPtr list);
    [DllImport("wlanapi.dll")] private static extern uint WlanQueryInterface(IntPtr handle, ref Guid guid, int opcode, IntPtr reserved, out uint size, out IntPtr data, IntPtr type);
    [DllImport("wlanapi.dll")] private static extern void WlanFreeMemory(IntPtr memory);
}
