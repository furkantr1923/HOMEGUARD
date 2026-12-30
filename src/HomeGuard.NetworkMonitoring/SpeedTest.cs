using System.Diagnostics;
using System.Globalization;
using HomeGuard.Core;

namespace HomeGuard.NetworkMonitoring;

public sealed record SpeedProgress(string Phase, double Fraction, double Mbps);

/// <summary>
/// Cloudflare'in herkese açık hız testi uç noktalarıyla gerçek aktarım ölçümü. Sunucuyu Cloudflare en yakın veri merkezinden seçer;
/// konum kodu (ör. IST) yanıtın içinden okunup sonuçla birlikte gösterilir. Test yalnızca kullanıcı onayıyla ve elle/zamanlanmış başlar.
/// </summary>
public sealed class SpeedTest(string baseUrl = "https://speed.cloudflare.com", TimeSpan? phase = null, bool useProxy = false)
{
    private readonly TimeSpan _phase = phase ?? TimeSpan.FromSeconds(8);
    private static readonly Dictionary<string, string> Cities = new() { ["IST"] = "İstanbul", ["ESB"] = "Ankara", ["ADB"] = "İzmir", ["FRA"] = "Frankfurt", ["AMS"] = "Amsterdam", ["VIE"] = "Viyana", ["SOF"] = "Sofya", ["ATH"] = "Atina", ["OTP"] = "Bükreş", ["LHR"] = "Londra", ["CDG"] = "Paris", ["MXP"] = "Milano", ["WAW"] = "Varşova", ["BUD"] = "Budapeşte" };

    public async Task<SpeedResult> RunAsync(IProgress<SpeedProgress>? progress, CancellationToken ct)
    {
        using var http = Net.Http(baseUrl, timeout: TimeSpan.FromSeconds(30), useProxy: useProxy);
        var colo = "?";
        try
        {
            var trace = await http.GetStringAsync("cdn-cgi/trace", ct);
            colo = trace.Split('\n').FirstOrDefault(l => l.StartsWith("colo="))?[5..].Trim() ?? "?";
            var latencies = new List<double>();
            for (var i = 0; i < 12; i++) { var sw = Stopwatch.StartNew(); using var r = await http.GetAsync("__down?bytes=0", ct); await r.EnsureOkAsync(ct); if (i > 1) latencies.Add(sw.Elapsed.TotalMilliseconds); progress?.Report(new(L.T("Gecikme"), (i + 1) / 12.0, 0)); }
            latencies.Sort();
            var down = await TransferAsync(L.T("İndirme"), async (count, t) =>
            {
                using var r = await http.GetAsync("__down?bytes=25000000", HttpCompletionOption.ResponseHeadersRead, t); await r.EnsureOkAsync(t);
                await using var s = await r.Content.ReadAsStreamAsync(t); var buffer = new byte[128 * 1024]; int n; while ((n = await s.ReadAsync(buffer, t)) > 0) count(n);
            }, progress, ct);
            var up = await TransferAsync(L.T("Yükleme"), async (count, t) => { using var content = new CountingContent(8_000_000, count); using var r = await http.PostAsync("__up", content, t); await r.EnsureOkAsync(t); }, progress, ct);
            var jitter = latencies.Zip(latencies.Skip(1), (a, b) => b - a).DefaultIfEmpty(0).Average();
            return new SpeedResult { At = DateTime.UtcNow, DownloadMbps = Math.Round(down, 1), UploadMbps = Math.Round(up, 1), LatencyMs = Math.Round(latencies[latencies.Count / 2], 1), JitterMs = Math.Round(jitter, 1), Server = $"Cloudflare · {(Cities.TryGetValue(colo, out var city) ? $"{city} ({colo})" : colo)}" };
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested) { throw Net.Explain(e); }
    }

    /// <summary>Dört paralel aktarım; ilk %25'lik ısınma süresi hesaba katılmaz.</summary>
    private async Task<double> TransferAsync(string name, Func<Action<int>, CancellationToken, Task> one, IProgress<SpeedProgress>? progress, CancellationToken ct)
    {
        long total = 0; using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct); limit.CancelAfter(_phase); var sw = Stopwatch.StartNew(); Exception? failure = null;
        var workers = Enumerable.Range(0, 4).Select(async _ => { while (!limit.IsCancellationRequested) try { await one(n => Interlocked.Add(ref total, n), limit.Token); } catch (Exception) when (limit.IsCancellationRequested) { return; } catch (Exception e) { failure = e; return; } }).ToList();
        var warm = _phase * .25; long warmBytes = 0; TimeSpan warmAt = default; double mbps = 0;
        while (sw.Elapsed < _phase && !workers.All(w => w.IsCompleted))
        {
            await Task.Delay(100, ct);
            if (warmAt == default && sw.Elapsed >= warm) { warmAt = sw.Elapsed; warmBytes = Interlocked.Read(ref total); }
            var seconds = (sw.Elapsed - warmAt).TotalSeconds; if (seconds > .15) mbps = (Interlocked.Read(ref total) - warmBytes) * 8 / 1e6 / seconds;
            progress?.Report(new(name, Math.Min(1, sw.Elapsed / _phase), mbps));
        }
        await Task.WhenAll(workers);
        if (Interlocked.Read(ref total) == 0) throw failure ?? new IntegrationException(L.T("Test sunucusu veri göndermedi."));
        return mbps;
    }

    private sealed class CountingContent(int size, Action<int> count) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context) => SerializeToStreamAsync(stream, context, default);
        protected override async Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context, CancellationToken ct) { var b = new byte[64 * 1024]; for (var left = size; left > 0; left -= b.Length) { var n = Math.Min(left, b.Length); await stream.WriteAsync(b.AsMemory(0, n), ct); count(n); } }
        protected override bool TryComputeLength(out long length) { length = size; return true; }
    }
}
