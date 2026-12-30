using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace HomeGuard.Simulators;

/// <summary>SİMÜLATÖR — gerçek donanım değildir. Belgelenmiş protokollerin test için yeterli bölümünü konuşan küçük sunucuların ortak tabanı.</summary>
public abstract class SimServer : IAsyncDisposable
{
    private WebApplication? _app; public string Url { get; private set; } = ""; public int Port { get; private set; } public string Address { get; private set; } = "127.0.0.1"; public string? Fingerprint { get; private set; }
    protected abstract void Map(WebApplication app);
    public async Task StartAsync(string ip = "127.0.0.1", int port = 0, bool https = false)
    {
        var b = WebApplication.CreateSlimBuilder(); b.Logging.ClearProviders(); X509Certificate2? cert = https ? SelfSigned() : null; if (cert is not null) Fingerprint = string.Join(":", Convert.ToHexString(SHA256.HashData(cert.RawData)).Chunk(2).Select(c => new string(c)));
        b.WebHost.UseKestrelHttpsConfiguration().ConfigureKestrel(k => k.Listen(IPAddress.Parse(ip), port, l => { l.Protocols = HttpProtocols.Http1; if (cert is not null) l.UseHttps(cert); }));
        _app = b.Build(); _app.UseWebSockets(); Map(_app); await _app.StartAsync(); Url = _app.Urls.First().TrimEnd('/'); Address = ip; Port = new Uri(Url).Port; await StartedAsync();
    }
    protected virtual Task StartedAsync() => Task.CompletedTask;
    private static X509Certificate2 SelfSigned()
    {
        using var key = RSA.Create(2048); var r = new CertificateRequest("CN=simulator.local", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1); r.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        using var c = r.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(5)); return X509CertificateLoader.LoadPkcs12(c.Export(X509ContentType.Pfx), null);
    }
    public virtual async ValueTask DisposeAsync() { if (_app is null) return; using var limit = new CancellationTokenSource(500); try { await _app.StopAsync(limit.Token); } catch (OperationCanceledException) { } await _app.DisposeAsync(); _app = null; }
}
