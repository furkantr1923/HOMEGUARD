using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace HomeGuard.NetworkDiscovery;

public sealed record DnsRecord(string Name, ushort Type, object? Data);

/// <summary>mDNS ve DNS testi için küçük paket kodlayıcı/çözücü (RFC 1035).</summary>
public static class DnsPacket
{
    public const ushort A = 1, PTR = 12, TXT = 16, AAAA = 28, SRV = 33;

    public static byte[] Query(IEnumerable<string> names, ushort type, ushort id = 0, bool recursion = false, bool unicastReply = false)
    {
        var list = names.ToList(); var ms = new MemoryStream(); Span<byte> head = stackalloc byte[12];
        BinaryPrimitives.WriteUInt16BigEndian(head, id); head[2] = recursion ? (byte)1 : (byte)0; BinaryPrimitives.WriteUInt16BigEndian(head[4..], (ushort)list.Count); ms.Write(head);
        foreach (var n in list)
        {
            foreach (var label in n.TrimEnd('.').Split('.')) { var b = Encoding.UTF8.GetBytes(label); ms.WriteByte((byte)b.Length); ms.Write(b); }
            ms.WriteByte(0); ms.WriteByte((byte)(type >> 8)); ms.WriteByte((byte)type); ms.WriteByte(unicastReply ? (byte)0x80 : (byte)0); ms.WriteByte(1);
        }
        return ms.ToArray();
    }

    /// <summary>Bozuk ya da kötü niyetli paketlerde kayıt listesi boş/kısmi döner; istisna fırlatmaz.</summary>
    public static (ushort Id, int ResponseCode, List<DnsRecord> Records) Parse(ReadOnlySpan<byte> p)
    {
        var records = new List<DnsRecord>();
        if (p.Length < 12) return (0, -1, records);
        var id = BinaryPrimitives.ReadUInt16BigEndian(p); var rcode = p[3] & 15;
        int qd = BinaryPrimitives.ReadUInt16BigEndian(p[4..]), rr = BinaryPrimitives.ReadUInt16BigEndian(p[6..]) + BinaryPrimitives.ReadUInt16BigEndian(p[8..]) + BinaryPrimitives.ReadUInt16BigEndian(p[10..]), pos = 12;
        for (var i = 0; i < qd; i++) { if (Name(p, ref pos) is null) return (id, rcode, records); pos += 4; }
        for (var i = 0; i < rr && pos < p.Length; i++)
        {
            var name = Name(p, ref pos);
            if (name is null || pos + 10 > p.Length) break;
            var type = BinaryPrimitives.ReadUInt16BigEndian(p[pos..]); var len = BinaryPrimitives.ReadUInt16BigEndian(p[(pos + 8)..]); pos += 10;
            if (pos + len > p.Length) break;
            var at = pos; object? data = null;
            switch (type)
            {
                case A when len == 4: data = new IPAddress(p.Slice(pos, 4)); break;
                case AAAA when len == 16: data = new IPAddress(p.Slice(pos, 16)); break;
                case PTR: data = Name(p, ref at); break;
                case SRV when len > 6: at += 6; data = (Host: Name(p, ref at) ?? "", Port: (int)BinaryPrimitives.ReadUInt16BigEndian(p[(pos + 4)..])); break;
                case TXT:
                    var txt = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    while (at < pos + len) { int n = p[at++]; if (n == 0 || at + n > pos + len) break; var s = Encoding.UTF8.GetString(p.Slice(at, n)); at += n; var eq = s.IndexOf('='); if (eq > 0) txt[s[..eq]] = s[(eq + 1)..]; }
                    data = txt; break;
            }
            records.Add(new(name, type, data)); pos += len;
        }
        return (id, rcode, records);
    }

    private static string? Name(ReadOnlySpan<byte> p, ref int pos)
    {
        var sb = new StringBuilder(); int at = pos, jumps = 0; var jumped = false;
        while (at < p.Length)
        {
            int n = p[at];
            if (n == 0) { if (!jumped) pos = at + 1; return sb.ToString(); }
            if ((n & 0xC0) == 0xC0) { if (at + 1 >= p.Length || ++jumps > 16) return null; if (!jumped) pos = at + 2; jumped = true; at = ((n & 0x3F) << 8) | p[at + 1]; continue; }
            if (at + 1 + n > p.Length || sb.Length > 255) return null;
            if (sb.Length > 0) sb.Append('.');
            sb.Append(Encoding.UTF8.GetString(p.Slice(at + 1, n))); at += n + 1;
        }
        return null;
    }
}

public sealed record MdnsAnswer(IPAddress From) { public string? Host { get; set; } public string? Instance { get; set; } public HashSet<string> Services { get; } = []; public Dictionary<string, Dictionary<string, string>> Txt { get; } = []; public Dictionary<string, int> Ports { get; } = []; }

/// <summary>Cihazların kendilerini duyurduğu mDNS (Bonjour) servislerini sorar.</summary>
public static class Mdns
{
    public static readonly string[] Services =
    [
        "_services._dns-sd._udp", "_googlecast._tcp", "_airplay._tcp", "_raop._tcp", "_ipp._tcp", "_ipps._tcp", "_printer._tcp", "_http._tcp", "_hue._tcp", "_shelly._tcp", "_esphomelib._tcp", "_home-assistant._tcp", "_matter._tcp", "_matterc._udp", "_hap._tcp",
        "_smb._tcp", "_workstation._tcp", "_ssh._tcp", "_rtsp._tcp", "_spotify-connect._tcp", "_androidtvremote2._tcp", "_companion-link._tcp", "_mqtt._tcp", "_axis-video._tcp", "_nvstream._tcp", "_sonos._tcp"
    ];

    public static async Task<Dictionary<IPAddress, MdnsAnswer>> BrowseAsync(IPAddress local, TimeSpan duration, CancellationToken ct)
    {
        var found = new Dictionary<IPAddress, MdnsAnswer>();
        using var udp = new UdpClient(new IPEndPoint(local, 0));
        udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 1);
        try { udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, local.GetAddressBytes()); } catch (SocketException) { }
        var target = new IPEndPoint(IPAddress.Parse("224.0.0.251"), 5353);
        async Task Ask() { foreach (var chunk in Services.Chunk(9)) await udp.SendAsync(DnsPacket.Query(chunk.Select(s => s + ".local"), DnsPacket.PTR, unicastReply: true), target, ct); }
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct); stop.CancelAfter(duration);
        await Ask();
        var again = Task.Run(async () => { try { await Task.Delay(duration / 3, stop.Token); await Ask(); } catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException) { } }, CancellationToken.None);
        while (!stop.IsCancellationRequested)
        {
            UdpReceiveResult r;
            try { r = await udp.ReceiveAsync(stop.Token); } catch (OperationCanceledException) { break; } catch (SocketException) { continue; }
            if (!found.TryGetValue(r.RemoteEndPoint.Address, out var a)) found[r.RemoteEndPoint.Address] = a = new(r.RemoteEndPoint.Address);
            Read(a, DnsPacket.Parse(r.Buffer).Records);
        }
        await again;
        ct.ThrowIfCancellationRequested();
        return found;
    }

    internal static void Read(MdnsAnswer a, List<DnsRecord> records)
    {
        foreach (var r in records)
        {
            var service = Services.FirstOrDefault(s => r.Name.EndsWith(s + ".local", StringComparison.OrdinalIgnoreCase));
            switch (r.Type)
            {
                case DnsPacket.PTR when r.Data is string target:
                    if (service == Services[0]) { a.Services.Add(target.Replace(".local", "")); break; }
                    if (service is null) break;
                    a.Services.Add(service);
                    var i = target.IndexOf("." + service, StringComparison.OrdinalIgnoreCase);
                    if (i > 0 && service is not ("_raop._tcp" or "_companion-link._tcp")) a.Instance ??= target[..i];
                    break;
                case DnsPacket.SRV when r.Data is ValueTuple<string, int> srv: a.Host ??= srv.Item1.Replace(".local", ""); if (service is not null) { a.Services.Add(service); a.Ports[service] = srv.Item2; } break;
                case DnsPacket.TXT when r.Data is Dictionary<string, string> txt && service is not null: a.Services.Add(service); a.Txt[service] = txt; break;
                case DnsPacket.A when r.Data is IPAddress ip && ip.Equals(a.From): a.Host ??= r.Name.Replace(".local", ""); break;
            }
        }
    }
}
