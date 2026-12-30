using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using HomeGuard.Core;

namespace HomeGuard.NetworkMonitoring;

public sealed record ProbeResult(bool Success, double? LatencyMs, string Detail);
public sealed record PingSeries(int Sent, int Received, double? Min, double? Average, double? Max, double? Jitter, IReadOnlyList<double?> Samples) { public double LossPercent => Sent == 0 ? 0 : (Sent - Received) * 100.0 / Sent; }
public sealed record DnsResult(bool Success, double Ms, IReadOnlyList<string> Addresses, string Detail);

public interface IProber { Task<ProbeResult> ProbeAsync(MonitorTarget target, int timeoutMs, CancellationToken ct); }

public sealed class Prober : IProber
{
    public async Task<ProbeResult> ProbeAsync(MonitorTarget t, int timeoutMs, CancellationToken ct)
    {
        try
        {
            switch (t.Probe)
            {
                case ProbeKind.Tcp: { var ms = await TcpAsync(t.Address, t.Port, timeoutMs, ct); return new(ms is not null, ms, ms is null ? L.T("Bağlantı kurulamadı") : L.T("Bağlandı")); }
                case ProbeKind.Dns: { var r = await DnsTest.QueryAsync(null, t.Address, timeoutMs, ct); return new(r.Success, r.Success ? r.Ms : null, r.Detail); }
                case ProbeKind.Http: return await HttpAsync(t.Address, timeoutMs, ct);
                default:
                    {
                        if (await ResolveAsync(t.Address, ct) is not { } ip) return new(false, null, L.T("Ad çözümlenemedi"));
                        using var ping = new Ping(); var sw = Stopwatch.StartNew();
                        var r = await ping.SendPingAsync(ip, TimeSpan.FromMilliseconds(timeoutMs), cancellationToken: ct);
                        return r.Status == IPStatus.Success ? new(true, r.RoundtripTime > 0 ? r.RoundtripTime : Math.Round(Math.Min(.9, sw.Elapsed.TotalMilliseconds), 1), L.T("Yanıt verdi")) : new(false, null, r.Status switch { IPStatus.TimedOut => L.T("Yanıt yok (süre doldu)"), IPStatus.DestinationHostUnreachable or IPStatus.DestinationNetworkUnreachable => L.T("Adrese ulaşılamıyor"), _ => r.Status.ToString() });
                    }
            }
        }
        catch (PingException) { return new(false, null, L.T("Ping gönderilemedi")); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return new(false, null, L.T("Yanıt yok (süre doldu)")); }
        catch (Exception e) when (e is SocketException or HttpRequestException or IntegrationException) { return new(false, null, Net.Explain(e).Message); }
    }

    public static async Task<IPAddress?> ResolveAsync(string host, CancellationToken ct)
    {
        if (IPAddress.TryParse(host, out var ip)) return ip;
        try { var all = await Dns.GetHostAddressesAsync(host, ct); return all.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ?? all.FirstOrDefault(); } catch (SocketException) { return null; }
    }

    private static async Task<double?> TcpAsync(string host, int port, int timeoutMs, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct); limit.CancelAfter(timeoutMs);
        if (await ResolveAsync(host, limit.Token) is not { } ip) return null;
        using var s = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp); var sw = Stopwatch.StartNew();
        try { await s.ConnectAsync(new IPEndPoint(ip, port), limit.Token); return Math.Round(sw.Elapsed.TotalMilliseconds, 1); }
        catch (SocketException) { return null; }
    }

    private static async Task<ProbeResult> HttpAsync(string url, int timeoutMs, CancellationToken ct)
    {
        using var http = Net.Http(null, timeout: TimeSpan.FromMilliseconds(timeoutMs)); var sw = Stopwatch.StartNew();
        using var r = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        return new((int)r.StatusCode < 500, Math.Round(sw.Elapsed.TotalMilliseconds, 1), $"HTTP {(int)r.StatusCode}");
    }

    public async Task<PingSeries> SeriesAsync(string address, int count, IProgress<(int Index, double? Ms)>? progress, CancellationToken ct, int intervalMs = 400)
    {
        var samples = new List<double?>(); var target = new MonitorTarget { Address = address, Probe = ProbeKind.Ping };
        for (var i = 0; i < count; i++)
        {
            if (ct.IsCancellationRequested) break;
            try { var r = await ProbeAsync(target, 1500, ct); samples.Add(r.LatencyMs); progress?.Report((i, r.LatencyMs)); if (i < count - 1) await Task.Delay(intervalMs, ct); }
            catch (OperationCanceledException) { break; }
        }
        return Summarise(samples);
    }
    public static PingSeries Summarise(IReadOnlyList<double?> samples)
    {
        var ok = samples.OfType<double>().ToList();
        double? jitter = ok.Count > 1 ? ok.Zip(ok.Skip(1), (a, b) => Math.Abs(a - b)).Average() : null;
        return new(samples.Count, ok.Count, ok.Count > 0 ? ok.Min() : null, ok.Count > 0 ? ok.Average() : null, ok.Count > 0 ? ok.Max() : null, jitter, samples);
    }
}

/// <summary>Belirli bir DNS sunucusuna doğrudan sorgu; sistem önbelleği sonucu gizlemez.</summary>
public static class DnsTest
{
    public static IPAddress? SystemServer() => NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback).SelectMany(n => n.GetIPProperties().DnsAddresses).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);

    public static async Task<DnsResult> QueryAsync(IPAddress? server, string host, int timeoutMs, CancellationToken ct, int port = 53)
    {
        server ??= SystemServer();
        if (server is null) return new(false, 0, [], L.T("Tanımlı DNS sunucusu yok"));
        var id = (ushort)Random.Shared.Next(1, 65535); var query = Encode(id, host);
        using var udp = new UdpClient(server.AddressFamily); using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct); limit.CancelAfter(timeoutMs); var sw = Stopwatch.StartNew();
        try
        {
            udp.Connect(server, port); await udp.SendAsync(query, limit.Token);
            while (true)
            {
                var (code, answers) = Decode((await udp.ReceiveAsync(limit.Token)).Buffer, id);
                if (code < 0) continue; // someone else's answer
                var ms = Math.Round(sw.Elapsed.TotalMilliseconds, 1);
                return code == 0 && answers.Count > 0 ? new(true, ms, answers, L.T("{0} yanıtladı", server)) : new(false, ms, [], code == 3 ? L.T("Bu ad bulunamadı (NXDOMAIN)") : L.T("DNS hata kodu {0}", code));
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return new(false, timeoutMs, [], L.T("{0} yanıt vermedi", server)); }
        catch (SocketException e) { return new(false, sw.Elapsed.TotalMilliseconds, [], Net.Explain(e).Message); }
    }

    private static byte[] Encode(ushort id, string host)
    {
        var ms = new MemoryStream(); ms.Write([(byte)(id >> 8), (byte)id, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0]);
        foreach (var l in new System.Globalization.IdnMapping().GetAscii(host.Trim().TrimEnd('.')).Split('.')) { var b = System.Text.Encoding.ASCII.GetBytes(l); ms.WriteByte((byte)b.Length); ms.Write(b); }
        ms.Write([0, 0, 1, 0, 1]); return ms.ToArray();
    }
    private static (int Code, List<string> Answers) Decode(byte[] p, ushort id)
    {
        var list = new List<string>();
        if (p.Length < 12 || ((p[0] << 8) | p[1]) != id) return (-1, list);
        int code = p[3] & 15, qd = (p[4] << 8) | p[5], an = (p[6] << 8) | p[7], pos = 12;
        void Skip() { while (pos < p.Length) { int n = p[pos]; if (n == 0) { pos++; return; } if ((n & 0xC0) == 0xC0) { pos += 2; return; } pos += n + 1; } }
        for (var i = 0; i < qd; i++) { Skip(); pos += 4; }
        for (var i = 0; i < an; i++) { Skip(); if (pos + 10 > p.Length) break; int type = (p[pos] << 8) | p[pos + 1], len = (p[pos + 8] << 8) | p[pos + 9]; pos += 10; if (type == 1 && len == 4 && pos + 4 <= p.Length) list.Add(new IPAddress(p.AsSpan(pos, 4)).ToString()); pos += len; }
        return (code, list);
    }
}
