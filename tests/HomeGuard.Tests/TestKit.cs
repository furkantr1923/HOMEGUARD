global using HomeGuard.Automation;
global using HomeGuard.Core;
global using HomeGuard.NetworkDiscovery;
global using HomeGuard.NetworkMonitoring;
global using HomeGuard.Runtime;
global using HomeGuard.Simulators;
global using HomeGuard.Storage;
global using Xunit;
using System.Net;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using HomeGuard.Scheduler;

[assembly: CollectionBehavior(MaxParallelThreads = 4)]

namespace HomeGuard.Tests;

/// <summary>Linux'ta DPAPI yoktur; testler orada AES kullanır. Windows'ta (ve Wine'da) gerçek DPAPI sınanır.</summary>
public sealed class TestProtector : ISecretProtector
{
    private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);
    public static ISecretProtector Create() => OperatingSystem.IsWindows() ? new DpapiProtector() : new TestProtector();
    public byte[] Protect(byte[] d) { using var a = new AesGcm(_key, 16); var n = RandomNumberGenerator.GetBytes(12); var c = new byte[d.Length]; var t = new byte[16]; a.Encrypt(n, d, c, t); return [.. n, .. t, .. c]; }
    public byte[] Unprotect(byte[] d) { using var a = new AesGcm(_key, 16); var p = new byte[d.Length - 28]; a.Decrypt(d.AsSpan(0, 12), d.AsSpan(28), d.AsSpan(12, 16), p); return p; }
}
public sealed class FakeClock : IClock { public DateTime UtcNow { get; set; } = new(2026, 12, 30, 9, 0, 0, DateTimeKind.Utc); public DateTime Now => UtcNow.ToLocalTime(); public void Advance(TimeSpan t) => UtcNow += t; }
public sealed class FakeProber : IProber { public Func<MonitorTarget, ProbeResult> Answer { get; set; } = _ => new(true, 12, ""); public Task<ProbeResult> ProbeAsync(MonitorTarget t, int timeoutMs, CancellationToken ct) => Task.FromResult(Answer(t)); }
public sealed class FakeAdapters : INetworkAdapters
{
    public AdapterInfo? Current { get; set; } = new("a", "Ethernet", "Test", NetworkInterfaceType.Ethernet, IPAddress.Parse("192.168.50.1"), new Subnet(Subnet.ToUInt(IPAddress.Parse("192.168.50.0")), 24), IPAddress.Parse("192.168.50.254"), "A4:C1:38:00:00:99", [IPAddress.Parse("192.168.50.254")], 1_000_000_000, true, null, null, false);
    public IReadOnlyList<AdapterInfo> All() => Current is null ? [] : [Current]; public AdapterInfo? Primary() => Current;
}
public sealed class FakeScanner : INetworkScanner { public List<HostObservation> Hosts { get; } = []; public Task<ScanResult> ScanAsync(ScanOptions o, IProgress<ScanProgress>? p, CancellationToken ct) => Task.FromResult(new ScanResult(Hosts, 254, false, ["ARP"])); }
public sealed class NoArp : IArpSource { public IReadOnlyDictionary<IPAddress, string> Table() => new Dictionary<IPAddress, string>(); public string? Resolve(IPAddress ip, IPAddress s) => null; }
public sealed class FakeWindowsTasks : IWindowsTasks { public HashSet<long> Ids { get; } = []; public bool Available => true; public void Register(ScheduledTask t) => Ids.Add(t.Id); public void Unregister(long id) => Ids.Remove(id); public IReadOnlyList<string> List() => [.. Ids.Select(i => $"\\HomeGuard\\HomeGuard-{i}")]; }

public sealed class Kit : IAsyncDisposable
{
    public string Folder { get; } = Path.Combine(Path.GetTempPath(), "hg-test-" + Guid.NewGuid().ToString("N")); public FakeClock Clock { get; } = new(); public FakeProber Prober { get; } = new(); public FakeScanner Scanner { get; } = new(); public FakeAdapters Adapters { get; } = new(); public FakeWindowsTasks Tasks { get; } = new(); public HomeGuardHost Host { get; private set; } private readonly ISecretProtector _protector = TestProtector.Create(); private readonly bool _realClock;
    public Kit(bool realClock = false) { L.Use("tr"); _realClock = realClock; Host = Open(); }
    private HomeGuardHost Open() { var h = new HomeGuardHost(new HostOptions(Folder) { Protector = _protector, Clock = _realClock ? new SystemClock() : Clock, Prober = Prober, Scanner = Scanner, Adapters = Adapters, Arp = new NoArp(), WindowsTasks = Tasks }); h.SmartHome.VerifyTimeout = TimeSpan.FromSeconds(1.2); h.SmartHome.FirstRetry = TimeSpan.FromMilliseconds(200); return h; }
    public async Task RestartAsync() { await Host.DisposeAsync(); Host = Open(); }
    public Home Home() => Host.ActiveHome ?? Host.CreateHome("Test evi", [("Zemin kat", 0, ["Salon", "Koridor"])]);
    public HostObservation Seen(string ip, string? mac = null, string? host = null) => new(IPAddress.Parse(ip)) { Mac = mac, Hostname = host };
    public async Task<(IntegrationRecord Record, IReadOnlyList<Device> Devices)> ConnectAsync(string type, Dictionary<string, string> config, Dictionary<string, string?>? secrets = null) { var r = new IntegrationRecord { HomeId = Home().Id, Type = type, Name = type, ConfigJson = new IntegrationConfig(config).ToJson() }; var e = await Host.SmartHome.AddOrUpdateAsync(r, secrets ?? [], default); Host.SmartHome.Import(r, e, _ => true); return (r, [.. Host.Registry.All.Where(d => d.IntegrationId == r.Id)]); }
    public static async Task Until(Func<bool> done, int ms = 6000) { var until = DateTime.UtcNow.AddMilliseconds(ms); while (!done()) { if (DateTime.UtcNow > until) throw new TimeoutException("Beklenen durum oluşmadı"); await Task.Delay(25); } }
    public async ValueTask DisposeAsync() { await Host.DisposeAsync(); try { Directory.Delete(Folder, true); } catch (IOException) { } }
}
