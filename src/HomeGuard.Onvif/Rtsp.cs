using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using HomeGuard.Core;

namespace HomeGuard.Onvif;

public sealed record RtspInfo(string VideoCodec, bool HasAudio);

/// <summary>Görüntüyü açmadan RTSP adresini ve kimlik bilgisini doğrular (OPTIONS/DESCRIBE).</summary>
public static partial class RtspProbe
{
    public static (Uri Uri, string? User, string? Password) Split(string url)
    {
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var u) || u.Scheme is not ("rtsp" or "rtsps")) throw new IntegrationException(L.T("RTSP adresi geçersiz. Örnek: rtsp://192.168.1.30:554/stream1"), LinkState.NotConfigured);
        var info = u.UserInfo.Split(':', 2); var clean = new UriBuilder(u) { UserName = "", Password = "" };
        if (u.Port <= 0) clean.Port = 554;
        return (clean.Uri, info[0].Length > 0 ? Uri.UnescapeDataString(info[0]) : null, info.Length > 1 ? Uri.UnescapeDataString(info[1]) : null);
    }

    public static async Task<RtspInfo> CheckAsync(string url, string? user, string? password, CancellationToken ct)
    {
        var (uri, u, p) = Split(url); user ??= u; password ??= p;
        if (uri.Scheme == "rtsps") throw new IntegrationException(L.T("RTSPS (şifreli RTSP) bu sürümde desteklenmiyor."), LinkState.NotConfigured);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct); limit.CancelAfter(6000);
        try
        {
            using var tcp = new TcpClient(); await tcp.ConnectAsync(uri.Host, uri.Port, limit.Token); var stream = tcp.GetStream(); var sequence = 0;
            async Task<(int Code, Dictionary<string, List<string>> Headers, string Body)> Ask(string method, string? auth)
            {
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"{method} {uri} RTSP/1.0\r\nCSeq: {++sequence}\r\nUser-Agent: HomeGuard\r\n{(method == "DESCRIBE" ? "Accept: application/sdp\r\n" : "")}{(auth is null ? "" : $"Authorization: {auth}\r\n")}\r\n"), limit.Token);
                var head = new StringBuilder(); var one = new byte[1];
                while (!head.ToString().EndsWith("\r\n\r\n")) { if (await stream.ReadAsync(one, limit.Token) == 0 || head.Length > 16_000) throw new IntegrationException(L.T("Kamera RTSP bağlantısını kapattı.")); head.Append((char)one[0]); }
                var lines = head.ToString().Split("\r\n"); if (!lines[0].StartsWith("RTSP/")) throw new IntegrationException(L.T("Bu portta RTSP servisi yok."));
                var headers = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
                foreach (var l in lines.Skip(1)) { var i = l.IndexOf(':'); if (i > 0) { if (!headers.TryGetValue(l[..i], out var v)) headers[l[..i]] = v = []; v.Add(l[(i + 1)..].Trim()); } }
                var body = new byte[Math.Min(64_000, headers.TryGetValue("Content-Length", out var len) && int.TryParse(len[0], out var n) ? n : 0)]; if (body.Length > 0) await stream.ReadExactlyAsync(body, limit.Token);
                return (int.TryParse(lines[0].Split(' ').ElementAtOrDefault(1), out var code) ? code : 0, headers, Encoding.UTF8.GetString(body));
            }
            var r = await Ask("DESCRIBE", null);
            if (r.Code == 401)
            {
                if (string.IsNullOrEmpty(user)) throw new IntegrationException(L.T("Kamera kullanıcı adı ve parola istiyor."), LinkState.AuthenticationFailed);
                r = await Ask("DESCRIBE", Authorize(r.Headers.GetValueOrDefault("WWW-Authenticate") ?? [], uri.ToString(), user, password ?? ""));
                if (r.Code is 401 or 403) throw new IntegrationException(L.T("Kamera kullanıcı adını veya parolayı kabul etmedi."), LinkState.AuthenticationFailed);
            }
            if (r.Code == 404) throw new IntegrationException(L.T("Kamera bu yayın adresini tanımıyor (404)."));
            if (r.Code != 200) throw new IntegrationException(L.T("Kamera RTSP hatası bildirdi: {0}", r.Code));
            var codec = Codec().Match(r.Body); return new(codec.Success ? codec.Groups[1].Value : "?", r.Body.Contains("m=audio"));
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested) { throw Net.Explain(e); }
    }

    private static string Authorize(List<string> challenges, string uri, string user, string password)
    {
        if (challenges.FirstOrDefault(c => c.StartsWith("Digest", StringComparison.OrdinalIgnoreCase)) is not { } digest) return "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{password}"));
        string V(string n) => Regex.Match(digest, n + "=\"([^\"]*)\"").Groups[1].Value; string realm = V("realm"), nonce = V("nonce");
        static string H(string s) => Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(s))); // RTSP digest (RFC 2069/2617) is defined with MD5
        return $"Digest username=\"{user}\", realm=\"{realm}\", nonce=\"{nonce}\", uri=\"{uri}\", response=\"{H($"{H($"{user}:{realm}:{password}")}:{nonce}:{H($"DESCRIBE:{uri}")}")}\"";
    }
    [GeneratedRegex(@"m=video[\s\S]*?a=rtpmap:\d+ ([\w\-]+)/")] private static partial Regex Codec();
}
