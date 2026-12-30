using System.Net;
using System.Net.Sockets;

namespace HomeGuard.Tests;

public sealed class NetworkTests
{
    [Fact(DisplayName = "Tarama kapsamı: internet aralığı, yabancı ağ ve çok büyük aralık reddedilir")]
    public void Scope()
    {
        var a = new FakeAdapters().Current!; Subnet S(string t) { Assert.True(Subnet.TryParse(t, out var s)); return s; }
        Assert.Null(ScanScope.Validate(a, S("192.168.50.0/24"))); Assert.Null(ScanScope.Validate(a, S("192.168.50.64/26"))); Assert.NotNull(ScanScope.Validate(a, S("8.8.8.0/24"))); Assert.NotNull(ScanScope.Validate(a, S("192.168.51.0/24"))); Assert.NotNull(ScanScope.Validate(a, S("0.0.0.0/0"))); Assert.NotNull(ScanScope.Validate(a with { Subnet = S("10.0.0.0/8"), Ip = IPAddress.Parse("10.0.0.4") }, S("10.0.0.0/8")));
    }
    [Fact(DisplayName = "10 Alt ağ hesabı")]
    public void SubnetMath() { Assert.True(Subnet.TryParse("192.168.1.77/26", out var s)); Assert.Equal(("192.168.1.64/26", 62, "192.168.1.65", "192.168.1.126"), (s.ToString(), s.HostCount, s.First.ToString(), s.Last.ToString())); Assert.Equal(62, s.Hosts().Count()); Assert.False(Subnet.TryParse("abc/24", out _)); Assert.False(Subnet.TryParse("1.2.3.4/33", out _)); }
    [Fact(DisplayName = "11 MAC tespiti ve üretici tahmini")]
    public void MacAndVendor() { Assert.Equal("A4:C1:38:00:00:01", Mac.Normalize("a4-c1-38-00-00-01")); Assert.Null(Mac.Normalize("ff:ff:ff:ff:ff:ff")); Assert.Null(Mac.Normalize("01:00:5e:00:00:01")); Assert.True(Mac.IsRandomized("DA:A1:19:00:00:01")); Assert.Null(OuiDatabase.Find("DA:A1:19:00:00:01")); Assert.Contains("Raspberry", OuiDatabase.Find("B8:27:EB:00:00:01")!, StringComparison.OrdinalIgnoreCase); }

    [Fact(DisplayName = "12 Cihaz sınıflandırma: bildirim kesin, ipucu tahmin")]
    public void Classify()
    {
        HostObservation O(Action<HostObservation> f) { var o = new HostObservation(IPAddress.Parse("192.168.1.5")); f(o); Classifier.Classify(o); return o; }
        Assert.Equal((DeviceKind.Printer, false), Of(O(o => o.MdnsServices.Add("_ipp._tcp")))); Assert.Equal((DeviceKind.Router, false), Of(O(o => o.IsGateway = true))); Assert.Equal((DeviceKind.Phone, true), Of(O(o => o.Hostname = "Furkan-iPhone"))); Assert.Equal((DeviceKind.Camera, true), Of(O(o => o.Ports = [new(554, "RTSP")]))); Assert.Equal((DeviceKind.Unknown, true), Of(O(_ => { }))); Assert.Equal((DeviceKind.Tv, true), Of(O(o => { o.UpnpTypes.Add("urn:schemas-upnp-org:device:MediaRenderer:1"); o.FriendlyName = "Salon TV"; })));
        static (DeviceKind, bool) Of(HostObservation o) => (o.Kind, o.KindIsGuess);
    }

    [Fact(DisplayName = "13-15 Ping, gecikme ve paket kaybı hesabı")]
    public async Task Ping()
    {
        var p = new Prober(); var r = await p.ProbeAsync(new() { Address = "127.0.0.1" }, 1000, default); Assert.True(r.Success, r.Detail); Assert.NotNull(r.LatencyMs); var s = await p.SeriesAsync("127.0.0.1", 3, null, default, 20); Assert.Equal((3, 0d), (s.Received, s.LossPercent));
        var x = Prober.Summarise([10, null, 20, 30]); Assert.Equal((25d, 10d, 20d, 30d, 10d), (x.LossPercent, x.Min!.Value, x.Average!.Value, x.Max!.Value, x.Jitter!.Value));
    }

    [Fact(DisplayName = "16 DNS testi gerçek bir DNS yanıtını çözer, NXDOMAIN'i ayırt eder")]
    public async Task DnsQuery()
    {
        using var server = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)); var port = ((IPEndPoint)server.Client.LocalEndPoint!).Port;
        _ = Task.Run(async () => { while (true) { var q = await server.ReceiveAsync(); var bad = System.Text.Encoding.ASCII.GetString(q.Buffer).Contains("yok"); var a = q.Buffer.ToList(); a[2] = 0x81; a[3] = (byte)(bad ? 0x83 : 0x80); if (!bad) { a[7] = 1; a.AddRange([0xC0, 12, 0, 1, 0, 1, 0, 0, 0, 60, 0, 4, 93, 184, 216, 34]); } await server.SendAsync(a.ToArray(), q.RemoteEndPoint); } });
        var ok = await DnsTest.QueryAsync(IPAddress.Loopback, "example.com", 2000, default, port); Assert.True(ok.Success, ok.Detail); Assert.Equal(["93.184.216.34"], ok.Addresses); var no = await DnsTest.QueryAsync(IPAddress.Loopback, "yok.example", 2000, default, port); Assert.False(no.Success); Assert.Contains("NXDOMAIN", no.Detail);
    }

    [Fact(DisplayName = "17-19, 46, 47 Kesinti: tek kayıp kesinti değildir; başlangıç, bitiş ve bildirim kaydedilir")]
    public async Task Outage()
    {
        await using var k = new Kit(); k.Home(); var m = k.Host.Monitor; m.EnsureDefaults("192.168.50.254"); async Task Tick(int n = 1) { for (var i = 0; i < n; i++) { await m.RunOnceAsync(); k.Clock.Advance(TimeSpan.FromSeconds(30)); } }
        await Tick(2); Assert.True(m.InternetUp); Assert.True(m.GatewayUp); k.Prober.Answer = t => t.Role == TargetRole.Internet ? new(false, null, "") : new(true, 3, ""); await Tick(); Assert.True(m.InternetUp); await Tick(2); Assert.False(m.InternetUp); Assert.True(m.GatewayUp);
        Assert.Contains(k.Host.Store.Notifications(), n => n is { Kind: NotificationKind.InternetOutage, Severity: Severity.Critical }); k.Prober.Answer = t => t.Address == "9.9.9.9" ? new(true, 20, "") : t.Role == TargetRole.Internet ? new(false, null, "") : new(true, 3, ""); await Tick(2); Assert.True(m.InternetUp); // one of two checkpoints is enough
        var o = Assert.Single(k.Host.Store.Outages(DateTime.UnixEpoch, k.Clock.UtcNow)); Assert.Equal(TimeSpan.FromSeconds(60), o.Duration); k.Prober.Answer = _ => new(false, null, ""); await Tick(3); Assert.False(m.GatewayUp); Assert.Contains(k.Host.Store.Notifications(), n => n.Kind == NotificationKind.RouterProblem); // router restart
        k.Prober.Answer = _ => new(true, 5, ""); await Tick(2); Assert.True(m.GatewayUp); Assert.True(k.Host.Store.Metrics(m.Targets[0].Id, DateTime.UnixEpoch, k.Clock.UtcNow).Count >= 10);
    }

    [Fact(DisplayName = "Yüksek gecikme: tek sıçrama değil, üst üste üç ölçüm uyarır")]
    public async Task Latency()
    {
        await using var k = new Kit(); k.Home(); k.Host.Monitor.EnsureDefaults(null); var n = 0; k.Prober.Answer = _ => new(true, ++n == 1 ? 900 : 10, ""); await k.Host.Monitor.RunOnceAsync(); Assert.DoesNotContain(k.Host.Store.Notifications(), x => x.Kind == NotificationKind.HighLatency);
        k.Prober.Answer = _ => new(true, 400, ""); for (var i = 0; i < 5; i++) { await k.Host.Monitor.RunOnceAsync(); k.Clock.Advance(TimeSpan.FromSeconds(30)); } Assert.Equal(2, k.Host.Store.Notifications().Count(x => x.Kind == NotificationKind.HighLatency)); // one per internet target
    }

    [Fact(DisplayName = "Hız testi hesabı (SİMÜLATÖR sunucu; gerçek internet hızı değildir)")]
    public async Task Speed() { await using var s = new SpeedSim(); await s.StartAsync(); var r = await new SpeedTest(s.Url, TimeSpan.FromSeconds(1)).RunAsync(null, default); Assert.True(r.DownloadMbps > 1 && r.UploadMbps > 1); Assert.Contains("İstanbul", r.Server); Assert.True(s.Uploaded > 0); }

    [Fact(DisplayName = "Bozuk mDNS/SSDP/WS-Discovery paketleri çökertmez")]
    public void Malformed()
    {
        var rnd = new Random(1); for (var i = 0; i < 3000; i++) { var b = new byte[rnd.Next(0, 200)]; rnd.NextBytes(b); DnsPacket.Parse(b); NetBios.Parse(b); }
        Assert.Null(HomeGuard.Onvif.OnvifDiscovery.Parse("<bozuk", IPAddress.Loopback)); Assert.Throws<System.Xml.XmlException>(() => Ssdp.ParseDescription("<!DOCTYPE x [<!ENTITY a \"b\">]><root>&a;</root>", new Uri("http://1.2.3.4/")));
        var d = Ssdp.ParseDescription("<root><device><deviceType>x</deviceType><serviceList><service><serviceType>t</serviceType><controlURL>http://evil.example/c</controlURL></service></serviceList></device></root>", new Uri("http://192.168.1.1/d.xml"))!; Assert.Empty(d.Services); // a device cannot redirect requests elsewhere
    }

    [Fact(DisplayName = "Saklama: ham ölçümler saatlik özete iner, ortalama ağırlıklı korunur")]
    public async Task RetentionTest()
    {
        await using var k = new Kit(); k.Host.Monitor.EnsureDefaults(null); var t = k.Host.Store.Targets()[0].Id; var old = new DateTime(2026, 12, 10, 10, 0, 0, DateTimeKind.Utc); k.Host.Store.AddMetrics(Enumerable.Range(0, 60).Select(i => new NetworkMetric { TargetId = t, At = old.AddMinutes(i), Success = i != 0, LatencyMs = i == 0 ? null : 10, LossPercent = i == 0 ? 100 : 0 }));
        k.Host.Retention.Run(k.Host.Settings.Current, k.Clock.UtcNow); k.Host.Retention.Run(k.Host.Settings.Current, k.Clock.UtcNow); var m = Assert.Single(k.Host.Store.Metrics(t, DateTime.UnixEpoch, k.Clock.UtcNow)); Assert.Equal((60, 10d), (m.Samples, m.LatencyMs!.Value)); Assert.Equal(100.0 / 60, m.LossPercent, 3);
    }
}

/// <summary>samples/sanal-ag.sh ile kurulan sanal ağda gerçek paketlerle keşif. HG_LAN ayarlı değilse atlanır.</summary>
public sealed class LanTests
{
    [Fact(DisplayName = "09 Yerel ağ keşfi: ARP, ICMP, mDNS, SSDP, TCP (sanal ağ)", Skip = "HG_LAN ayarlı değil", SkipUnless = nameof(Enabled))]
    public async Task Discover()
    {
        var a = new SystemNetworkAdapters().All().First(x => x.Ip.ToString().StartsWith("192.168.50.")) with { Gateway = IPAddress.Parse("192.168.50.1") }; var phases = new HashSet<string>(); var r = await new NetworkScanner(new SystemArp(), new NullLog()).ScanAsync(new(a, a.Subnet), new Progress<ScanProgress>(p => { lock (phases) phases.Add(p.Phase); }), default); HostObservation H(int n) => r.Hosts.First(h => h.Ip.ToString() == $"192.168.50.{n}");
        foreach (var h in r.Hosts) TestContext.Current.SendDiagnosticMessage($"{h.Ip} {h.Mac} {h.Kind}{(h.KindIsGuess ? "?" : "")} ad={h.FriendlyName ?? h.Hostname} uretici={h.Manufacturer ?? h.Vendor} model={h.Model} portlar={string.Join(",", h.Ports?.Select(p => p.Port) ?? [])} kaynak={string.Join("+", h.Sources)}");
        Assert.Equal(11, r.Hosts.Count); Assert.All(r.Hosts.Where(h => !h.IsSelf), h => Assert.NotNull(h.Mac)); Assert.Equal(DeviceKind.Router, H(1).Kind); Assert.Equal("Salon TV", H(21).FriendlyName); Assert.Equal((DeviceKind.Printer, false), (H(30).Kind, H(30).KindIsGuess)); Assert.Equal(DeviceKind.Hub, H(40).Kind); Assert.Equal("Shelly Plus1PM", H(41).Model); Assert.Equal(DeviceKind.Hub, H(50).Kind); Assert.Contains(H(70).Ports!, p => p.Port == 21); Assert.Equal((DeviceKind.Phone, true), (H(90).Kind, H(90).KindIsGuess));
        var cams = await HomeGuard.Onvif.OnvifDiscovery.FindAsync(a.Ip, TimeSpan.FromSeconds(3), default); Assert.Equal("Bahçe Kamerası", Assert.Single(cams).Name);
        using var stop = new CancellationTokenSource(1500); var part = await new NetworkScanner(new SystemArp(), new NullLog()).ScanAsync(new(a, a.Subnet), null, stop.Token); Assert.True(part.Cancelled); Assert.True(part.Probed < 253);
    }
    public static bool Enabled => Environment.GetEnvironmentVariable("HG_LAN") == "1";
}
