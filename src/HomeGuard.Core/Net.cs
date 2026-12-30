using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace HomeGuard.Core;

public static class Net
{
    /// <summary>Teknik hatayı kullanıcının anlayacağı bir cümleye çevirir.</summary>
    public static IntegrationException Explain(Exception e)
    {
        for (var x = e; x is not null; x = x.InnerException) if (x is IntegrationException known) return known;
        var socket = Find<SocketException>(e);
        if (socket is not null)
            return new(socket.SocketErrorCode switch
            {
                SocketError.ConnectionRefused => L.T("Cihaz bağlantıyı reddetti. Adres doğru, ancak bu portta çalışan bir servis yok."),
                SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain => L.T("Adres çözümlenemedi. Yazımı ve DNS ayarını kontrol edin."),
                SocketError.TimedOut => L.T("Cihaz yanıt vermedi. Açık ve aynı ağda olduğundan emin olun."),
                SocketError.NetworkUnreachable or SocketError.HostUnreachable => L.T("Bu adrese giden bir ağ yolu yok."),
                _ => L.T("Ağ hatası: {0}", socket.SocketErrorCode)
            }, LinkState.Disconnected, e);
        if (Find<AuthenticationException>(e) is not null) return new(L.T("Güvenli bağlantı (TLS) kurulamadı."), LinkState.Disconnected, e);
        if (Find<OperationCanceledException>(e) is not null || Find<TimeoutException>(e) is not null) return new(L.T("Süre doldu; cihaz zamanında yanıt vermedi."), LinkState.Disconnected, e);
        if (Find<HttpRequestException>(e) is { } h) return new(h.StatusCode is { } s ? HttpText(s) : L.T("Sunucuya bağlanılamadı."), h.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden ? LinkState.AuthenticationFailed : LinkState.Disconnected, e);
        if (Find<System.Text.Json.JsonException>(e) is not null) return new(L.T("Cihazın yanıtı beklenen biçimde değil. Adres başka bir cihaza ait olabilir."), LinkState.Disconnected, e);
        return new(e.Message, LinkState.Disconnected, e);
    }
    private static T? Find<T>(Exception? e) where T : Exception { for (; e is not null; e = e.InnerException) if (e is T t) return t; return null; }

    public static string HttpText(HttpStatusCode s) => s switch
    {
        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => L.T("Kimlik bilgisi kabul edilmedi. Kullanıcı adı, parola veya belirteci kontrol edin."),
        HttpStatusCode.NotFound => L.T("Cihaz bu işlemi tanımıyor (404)."), HttpStatusCode.TooManyRequests => L.T("Cihaz çok fazla istek aldığını bildirdi; biraz bekleyin."),
        >= HttpStatusCode.InternalServerError => L.T("Cihaz bir iç hata bildirdi ({0}).", (int)s), _ => L.T("Beklenmeyen yanıt: {0}", (int)s)
    };

    public static async Task EnsureOkAsync(this HttpResponseMessage r, CancellationToken ct = default)
    {
        if (r.IsSuccessStatusCode) return;
        var body = r.Content.Headers.ContentLength is > 4000 ? "" : (await r.Content.ReadAsStringAsync(ct)).Trim();
        throw new IntegrationException(HttpText(r.StatusCode) + (body.Length is > 0 and < 160 && !body.StartsWith('<') ? $" {body}" : ""), r.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden ? LinkState.AuthenticationFailed : LinkState.Disconnected);
    }

    /// <summary>
    /// Sertifika denetimi hiçbir zaman kapatılmaz. Windows'un güvendiği sertifikalar kabul edilir; yerel cihazların kendi imzaladığı
    /// sertifikalar ise yalnızca kullanıcı parmak izini onayladıysa (pinnedFingerprint) kabul edilir.
    /// </summary>
    public static HttpClient Http(string? baseAddress, string? pinnedFingerprint = null, ICredentials? credentials = null, TimeSpan? timeout = null, bool useProxy = false)
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = useProxy, UseCookies = false, AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(5), PooledConnectionLifetime = TimeSpan.FromMinutes(5), Credentials = credentials,
            SslOptions = new SslClientAuthenticationOptions { RemoteCertificateValidationCallback = Validator(pinnedFingerprint) }
        };
        var http = new HttpClient(handler) { Timeout = timeout ?? TimeSpan.FromSeconds(10) };
        if (baseAddress is not null) http.BaseAddress = BaseUri(baseAddress);
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("HomeGuard", "1.0"));
        return http;
    }

    public static RemoteCertificateValidationCallback Validator(string? pinned) => (sender, cert, _, errors) =>
    {
        if (errors == SslPolicyErrors.None) return true;
        if (cert is null) return false;
        var print = Fingerprint(cert);
        if (pinned is not null && string.Equals(print, pinned, StringComparison.OrdinalIgnoreCase)) return true;
        var host = sender is SslStream s ? s.TargetHostName : "?";
        var reason = pinned is not null ? L.T("onayladığınız sertifika değişmiş") : errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch) && !errors.HasFlag(SslPolicyErrors.RemoteCertificateChainErrors) ? L.T("sertifika başka bir ada ait") : L.T("cihaz kendi imzaladığı bir sertifika kullanıyor");
        throw new CertificateNotTrustedException(host, cert.Subject, print, reason);
    };

    public static string Fingerprint(X509Certificate cert) => string.Join(":", Convert.ToHexString(SHA256.HashData(cert.GetRawCertData())).Chunk(2).Select(c => new string(c)));

    public static Uri BaseUri(string address)
    {
        address = address.Trim();
        if (!address.Contains("://")) address = "http://" + address;
        if (!Uri.TryCreate(address.TrimEnd('/') + "/", UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https")) throw new IntegrationException(L.T("Adres geçersiz: {0}", address), LinkState.NotConfigured);
        return u;
    }

    public static bool IsPrivate(IPAddress a)
    {
        if (a.AddressFamily != AddressFamily.InterNetwork) return a.IsIPv6LinkLocal || a.IsIPv6UniqueLocal || IPAddress.IsLoopback(a);
        var b = a.GetAddressBytes();
        return b[0] == 10 || b[0] == 127 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254);
    }
}

/// <summary>IPv4 alt ağı.</summary>
public readonly record struct Subnet(uint Network, int Prefix)
{
    public static uint ToUInt(IPAddress a) { var b = a.GetAddressBytes(); return ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3]; }
    public static IPAddress ToIp(uint v) => new([(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v]);
    public uint Mask => Prefix == 0 ? 0 : uint.MaxValue << (32 - Prefix);
    public uint Broadcast => Network | ~Mask;
    public int HostCount => Prefix >= 31 ? 1 << (32 - Prefix) : (int)Math.Min(int.MaxValue, (1L << (32 - Prefix)) - 2);
    public IPAddress First => ToIp(Prefix >= 31 ? Network : Network + 1);
    public IPAddress Last => ToIp(Prefix >= 31 ? Broadcast : Broadcast - 1);
    public static Subnet Of(IPAddress ip, int prefix) { var s = new Subnet(0, prefix); return new(ToUInt(ip) & s.Mask, prefix); }
    public bool Contains(IPAddress ip) => ip.AddressFamily == AddressFamily.InterNetwork && (ToUInt(ip) & Mask) == Network;
    public bool Contains(Subnet other) => other.Prefix >= Prefix && (other.Network & Mask) == Network;
    public IEnumerable<IPAddress> Hosts() { for (uint i = 0, start = ToUInt(First); i < HostCount; i++) yield return ToIp(start + i); }
    public override string ToString() => $"{ToIp(Network)}/{Prefix}";
    public static bool TryParse(string text, out Subnet subnet)
    {
        subnet = default;
        var p = text.Trim().Split('/');
        if (p.Length != 2 || !IPAddress.TryParse(p[0], out var ip) || ip.AddressFamily != AddressFamily.InterNetwork || !int.TryParse(p[1], out var prefix) || prefix is < 0 or > 32) return false;
        subnet = Of(ip, prefix);
        return true;
    }
}

public static class Mac
{
    /// <summary>MAC adresini AA:BB:CC:DD:EE:FF biçimine getirir; geçersiz, yayın ya da boş adres için null.</summary>
    public static string? Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var hex = new string([.. text.Where(char.IsAsciiHexDigit)]).ToUpperInvariant();
        if (hex.Length != 12 || hex is "000000000000" or "FFFFFFFFFFFF") return null;
        if ((Convert.ToByte(hex[..2], 16) & 1) == 1) return null; // multicast
        return string.Join(":", hex.Chunk(2).Select(c => new string(c)));
    }
    /// <summary>Telefonların gizlilik için ürettiği rastgele adres (yerel yönetimli bit).</summary>
    public static bool IsRandomized(string mac) => (Convert.ToByte(mac[..2], 16) & 2) == 2;
}

/// <summary>IEEE üretici kaydı. MAC önekinden bulunan ad ağ kartının üreticisidir; cihazın markası için yalnızca tahmindir.</summary>
public static class OuiDatabase
{
    private static readonly Lazy<Dictionary<string, string>> Map = new(() =>
    {
        using var s = typeof(OuiDatabase).Assembly.GetManifestResourceStream("HomeGuard.Core.Resources.oui.tsv.gz")!;
        using var r = new StreamReader(new System.IO.Compression.GZipStream(s, System.IO.Compression.CompressionMode.Decompress));
        var d = new Dictionary<string, string>(56000);
        while (r.ReadLine() is { } line) { var t = line.IndexOf('\t'); if (t > 0) d[line[..t].ToUpperInvariant()] = line[(t + 1)..]; }
        return d;
    });
    public static string? Find(string? mac)
    {
        if (mac is null || Mac.IsRandomized(mac)) return null;
        var hex = mac.Replace(":", "");
        foreach (var len in new[] { 9, 7, 6 }) if (Map.Value.TryGetValue(hex[..len], out var v)) return v;
        return null;
    }
}
