using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using HomeGuard.Core;

namespace HomeGuard.NetworkDiscovery;

public sealed record ScanOptions(AdapterInfo Adapter, Subnet Range) { public int Concurrency { get; init; } = 12; public bool CheckPorts { get; init; } = true; public int HostsPerSecond { get; init; } = 60; }
public sealed record ScanProgress(string Phase, int Done, int Total, int Found);
public sealed record ScanResult(IReadOnlyList<HostObservation> Hosts, int Probed, bool Cancelled, IReadOnlyList<string> Methods);

/// <summary>Taramanın kapsamını sınırlayan kurallar. Bu sınırlar arayüzden gevşetilemez.</summary>
public static class ScanScope
{
    public const int MaxHosts = 1022; // /22
    /// <summary>Aralık taranabilir değilse nedenini döndürür.</summary>
    public static string? Validate(AdapterInfo adapter, Subnet range)
    {
        if (!Net.IsPrivate(Subnet.ToIp(range.Network)) || !Net.IsPrivate(Subnet.ToIp(range.Broadcast))) return L.T("Yalnızca yerel (özel) IP aralıkları taranabilir. {0} internete açık bir aralık.", range);
        if (IPAddress.IsLoopback(Subnet.ToIp(range.Network))) return L.T("Bu aralık yalnızca bilgisayarın kendisidir.");
        if (!adapter.Subnet.Contains(range)) return L.T("{0}, bağlı olduğunuz {1} ağının dışında.", range, adapter.Subnet);
        if (range.HostCount > MaxHosts) return L.T("Aralık çok büyük ({0} adres). En fazla {1} adreslik bir bölüm seçin; örneğin {2}.", range.HostCount, MaxHosts, Subnet.Of(adapter.Ip, 24));
        return null;
    }
}

public interface INetworkScanner { Task<ScanResult> ScanAsync(ScanOptions options, IProgress<ScanProgress>? progress, CancellationToken ct); }

public sealed class NetworkScanner(IArpSource arp, IAppLog log) : INetworkScanner
{
    /// <summary>Yalnızca "bu porta bağlanılabiliyor mu?" sorusu sorulur; hiçbir servise veri gönderilmez.</summary>
    public static readonly OpenPort[] CommonPorts =
    [
        new(21, "FTP"), new(22, "SSH"), new(23, "Telnet"), new(53, "DNS"), new(80, "HTTP"), new(139, "NetBIOS"), new(443, "HTTPS"), new(445, "SMB"), new(554, "RTSP"), new(631, "IPP"), new(1883, "MQTT"), new(3389, "RDP"),
        new(5000, "HTTP (5000)"), new(5900, "VNC"), new(6053, "ESPHome"), new(8080, "HTTP (8080)"), new(8123, "Home Assistant"), new(8443, "HTTPS (8443)"), new(8883, "MQTT (TLS)"), new(9100, "JetDirect")
    ];

    public async Task<ScanResult> ScanAsync(ScanOptions o, IProgress<ScanProgress>? progress, CancellationToken ct)
    {
        if (ScanScope.Validate(o.Adapter, o.Range) is { } refusal) throw new InvalidOperationException(refusal);
        var hosts = new ConcurrentDictionary<IPAddress, HostObservation>(); var probed = 0; var cancelled = false;
        var methods = new List<string> { "ARP", "ICMP", "mDNS", "SSDP/UPnP" }; if (o.CheckPorts) methods.Add("TCP");
        HostObservation Host(IPAddress ip) => hosts.GetOrAdd(ip, i => new HostObservation(i) { IsSelf = i.Equals(o.Adapter.Ip), IsGateway = i.Equals(o.Adapter.Gateway) });
        var self = Host(o.Adapter.Ip); self.Mac = o.Adapter.Mac; self.Hostname = Environment.MachineName; lock (self.Sources) self.Sources.Add(L.T("Bu bilgisayar"));
        var mdns = Safe(() => Mdns.BrowseAsync(o.Adapter.Ip, TimeSpan.FromSeconds(4), ct), "mDNS");
        var ssdp = Safe(() => Ssdp.SearchAsync(o.Adapter.Ip, TimeSpan.FromSeconds(4), ct), "SSDP");
        try
        {
            // 1. controlled sweep: a pacer caps the rate, a semaphore caps parallelism
            var targets = o.Range.Hosts().Where(i => !i.Equals(o.Adapter.Ip)).ToList();
            using var pacer = new PeriodicTimer(TimeSpan.FromMilliseconds(1000.0 / Math.Clamp(o.HostsPerSecond, 5, 200)));
            using var slots = new SemaphoreSlim(Math.Clamp(o.Concurrency, 1, 32)); var running = new List<Task>();
            foreach (var ip in targets)
            {
                await pacer.WaitForNextTickAsync(ct); await slots.WaitAsync(ct);
                running.Add(Task.Run(async () =>
                {
                    try { await ProbeAsync(ip); }
                    catch (OperationCanceledException) { }
                    finally { slots.Release(); progress?.Report(new(L.T("Adresler yoklanıyor"), Interlocked.Increment(ref probed), targets.Count, hosts.Count)); }
                }, CancellationToken.None));
            }
            await Task.WhenAll(running); ct.ThrowIfCancellationRequested();
            async Task ProbeAsync(IPAddress ip)
            {
                var rtt = await PingAsync(ip, 600, ct);
                var mac = arp.Resolve(ip, o.Adapter.Ip);
                if (rtt is null && mac is null) return;
                var h = Host(ip); h.RttMs = rtt; h.Mac ??= mac;
                lock (h.Sources) { if (rtt is not null) h.Sources.Add("ICMP"); if (mac is not null) h.Sources.Add("ARP"); }
            }
            // 2. the operating system's ARP cache completes missing addresses; on Windows it may hold devices that already left, so it never adds a host there
            foreach (var (ip, mac) in arp.Table()) if (o.Range.Contains(ip) && Subnet.ToUInt(ip) != o.Range.Broadcast && (hosts.ContainsKey(ip) || !OperatingSystem.IsWindows())) { var h = Host(ip); h.Mac ??= mac; lock (h.Sources) h.Sources.Add("ARP"); }
            // 3. what devices say about themselves
            progress?.Report(new(L.T("Cihaz duyuruları okunuyor"), 0, 0, hosts.Count));
            foreach (var (ip, a) in await mdns)
            {
                if (!o.Range.Contains(ip)) continue;
                var h = Host(ip); h.Sources.Add("mDNS"); h.Hostname ??= a.Host; h.FriendlyName ??= a.Txt.GetValueOrDefault("_googlecast._tcp")?.GetValueOrDefault("fn") ?? Friendly(a); foreach (var s in a.Services) h.MdnsServices.Add(s);
                var (model, vendor) = MdnsModel(a);
                if (model is not null) { h.Model = model; h.ModelSource = L.T("mDNS bildirimi"); h.Manufacturer = vendor ?? h.Manufacturer; }
            }
            using var http = Net.Http(null, timeout: TimeSpan.FromSeconds(4)); http.MaxResponseContentBufferSize = 600_000;
            foreach (var (ip, a) in await ssdp)
            {
                if (!o.Range.Contains(ip)) continue;
                var h = Host(ip); h.Sources.Add("SSDP"); foreach (var t in a.Types) h.UpnpTypes.Add(t);
                foreach (var location in a.Locations.Take(4))
                    if (await Ssdp.DescribeAsync(http, location, ct) is { } d)
                    {
                        h.Sources.Add("UPnP"); h.UpnpTypes.Add(d.DeviceType); h.UpnpLocation ??= location; h.FriendlyName ??= d.FriendlyName; h.Manufacturer ??= d.Manufacturer;
                        if (h.Model is null && d.ModelName is not null) { h.Model = d.ModelNumber is { } n && !d.ModelName.Contains(n) ? $"{d.ModelName} {n}" : d.ModelName; h.ModelSource = L.T("UPnP bildirimi"); }
                    }
            }
            // 4. names, and optionally the inventory of reachable services
            var list = hosts.Values.ToList(); var done = 0;
            await Parallel.ForEachAsync(list, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(o.Concurrency / 2, 1, 8), CancellationToken = ct }, async (h, t) =>
            {
                h.Vendor = OuiDatabase.Find(h.Mac);
                if (h.Hostname is null) { h.Hostname = await ReverseAsync(h.Ip, t) ?? await NetBios.NameAsync(h.Ip, t); if (h.Hostname is not null) lock (h.Sources) h.Sources.Add("DNS/NetBIOS"); }
                if (o.CheckPorts && !h.IsSelf) h.Ports = await PortsAsync(h.Ip, t);
                progress?.Report(new(o.CheckPorts ? L.T("Adlar ve servisler öğreniliyor") : L.T("Adlar öğreniliyor"), Interlocked.Increment(ref done), list.Count, hosts.Count));
            });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { cancelled = true; }
        foreach (var h in hosts.Values) { h.Vendor ??= OuiDatabase.Find(h.Mac); if (h.IsGateway) lock (h.Sources) h.Sources.Add(L.T("Ağ geçidi")); Classifier.Classify(h); }
        return new([.. hosts.Values.OrderBy(h => Subnet.ToUInt(h.Ip))], probed, cancelled, methods);

        async Task<Dictionary<IPAddress, T>> Safe<T>(Func<Task<Dictionary<IPAddress, T>>> run, string name)
        {
            try { return await run(); }
            catch (OperationCanceledException) { return []; }
            catch (SocketException e) { log.Warn($"{name} keşfi yapılamadı", e); lock (methods) methods.RemoveAll(m => m.StartsWith(name)); return []; }
        }
    }

    private static string? Friendly(MdnsAnswer a) => a.Instance is { Length: > 0 } i && !i.Contains('@') ? i : null;
    private static (string? Model, string? Vendor) MdnsModel(MdnsAnswer a)
    {
        string? T(string s, string k) => a.Txt.GetValueOrDefault(s)?.GetValueOrDefault(k) is { Length: > 0 } v ? v : null;
        if (T("_googlecast._tcp", "md") is { } cast) return (cast, null);
        if (T("_ipp._tcp", "ty") is { } printer) return (printer, T("_ipp._tcp", "usb_MFG"));
        if (T("_hue._tcp", "modelid") is { } hue) return ($"Hue Bridge {hue}", "Signify (Philips Hue)");
        if (T("_shelly._tcp", "app") is { } shelly) return ($"Shelly {shelly}", "Shelly");
        if (T("_esphomelib._tcp", "board") is { } board) return ($"ESPHome ({board})", null);
        if (T("_airplay._tcp", "model") is { } air) return (air, null);
        return (null, null);
    }

    public static async Task<double?> PingAsync(IPAddress ip, int timeoutMs, CancellationToken ct)
    {
        try { using var ping = new Ping(); var r = await ping.SendPingAsync(ip, TimeSpan.FromMilliseconds(timeoutMs), cancellationToken: ct); return r.Status == IPStatus.Success ? r.RoundtripTime : null; }
        catch (PingException) { return null; }
    }

    private static async Task<List<OpenPort>> PortsAsync(IPAddress ip, CancellationToken ct)
    {
        var open = new ConcurrentBag<OpenPort>();
        await Parallel.ForEachAsync(CommonPorts, new ParallelOptions { MaxDegreeOfParallelism = 5, CancellationToken = ct }, async (p, t) => { if (await CanConnectAsync(ip, p.Port, 500, t)) open.Add(p); });
        return [.. open.OrderBy(p => p.Port)];
    }
    public static async Task<bool> CanConnectAsync(IPAddress ip, int port, int timeoutMs, CancellationToken ct)
    {
        using var s = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp); using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct); limit.CancelAfter(timeoutMs);
        try { await s.ConnectAsync(new IPEndPoint(ip, port), limit.Token); return true; }
        catch (SocketException) { return false; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return false; }
    }
    private static async Task<string?> ReverseAsync(IPAddress ip, CancellationToken ct)
    {
        try
        {
            var name = (await Dns.GetHostEntryAsync(ip.ToString(), ct).WaitAsync(TimeSpan.FromMilliseconds(1200), ct)).HostName;
            return name == ip.ToString() ? null : name.Split('.')[0];
        }
        catch (Exception e) when (e is SocketException or TimeoutException or ArgumentException) { return null; }
    }
}

/// <summary>Windows bilgisayarların adını öğrenmek için NetBIOS durum sorgusu (UDP 137).</summary>
public static class NetBios
{
    private static readonly byte[] Request = [0x48, 0x47, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0x20, (byte)'C', (byte)'K', .. Enumerable.Repeat((byte)'A', 30), 0, 0, 0x21, 0, 1];
    public static async Task<string?> NameAsync(IPAddress ip, CancellationToken ct)
    {
        try
        {
            using var udp = new UdpClient(AddressFamily.InterNetwork); udp.Connect(ip, 137); await udp.SendAsync(Request, ct);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct); limit.CancelAfter(500);
            return Parse((await udp.ReceiveAsync(limit.Token)).Buffer);
        }
        catch (Exception e) when (e is SocketException || (e is OperationCanceledException && !ct.IsCancellationRequested)) { return null; }
    }
    public static string? Parse(byte[] b)
    {
        if (b.Length < 57) return null;
        int count = b[56];
        for (var i = 0; i < count && 57 + (i + 1) * 18 <= b.Length; i++) { var at = 57 + i * 18; if (b[at + 15] == 0 && (b[at + 16] & 0x80) == 0) return Encoding.ASCII.GetString(b, at, 15).Trim(); }
        return null;
    }
}
