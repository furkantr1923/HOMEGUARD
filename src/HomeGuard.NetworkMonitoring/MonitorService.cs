using System.Collections.Concurrent;
using HomeGuard.Core;

namespace HomeGuard.NetworkMonitoring;

public sealed record LiveStatus(MonitorTarget Target, ProbeResult? Last, DateTime? At, double LossPercent, double? AverageMs, int ConsecutiveFailures);

/// <summary>
/// Hedefleri düzenli aralıkla ölçer. Tek bir kayıp paket "kesinti" sayılmaz: arka arkaya üç başarısız ölçüm kesintiyi başlatır,
/// arka arkaya iki başarılı ölçüm bitirir. İnternet için birden fazla kontrol noktasından biri yanıt veriyorsa bağlantı vardır.
/// </summary>
public sealed class MonitorService(INetworkStore store, IProber prober, IEventBus bus, ActivityLog activity, SettingsService settings, IClock clock, IAppLog log) : IAsyncDisposable
{
    public const int DownAfter = 3, UpAfter = 2;
    private readonly ConcurrentDictionary<long, Queue<ProbeResult>> _recent = new();
    private readonly ConcurrentDictionary<long, (ProbeResult Result, DateTime At)> _last = new();
    private readonly Dictionary<TargetRole, (bool? Up, int Streak)> _roles = [];
    private readonly Dictionary<long, DateTime> _latencyWarned = [];
    private CancellationTokenSource? _stop; private Task? _loop; private readonly SemaphoreSlim _turn = new(1, 1);

    /// <summary>null: henüz ölçülmedi.</summary>
    public bool? InternetUp => Role(TargetRole.Internet);
    public bool? GatewayUp => Role(TargetRole.Gateway);
    public bool? DnsUp => Role(TargetRole.Dns);
    private bool? Role(TargetRole r) { lock (_roles) return _roles.TryGetValue(r, out var v) ? v.Up : null; }

    public IReadOnlyList<MonitorTarget> Targets => store.Targets();
    public IReadOnlyList<LiveStatus> Live() => [.. store.Targets().Select(t =>
    {
        var recent = _recent.TryGetValue(t.Id, out var q) ? Snapshot(q) : [];
        var ok = recent.Where(r => r.LatencyMs is not null).Select(r => r.LatencyMs!.Value).ToList();
        (ProbeResult Result, DateTime At)? last = _last.TryGetValue(t.Id, out var l) ? l : null;
        return new LiveStatus(t, last?.Result, last?.At, recent.Length == 0 ? 0 : recent.Count(r => !r.Success) * 100.0 / recent.Length, ok.Count > 0 ? ok.Average() : null, recent.Reverse().TakeWhile(r => !r.Success).Count());
    })];
    private static ProbeResult[] Snapshot(Queue<ProbeResult> q) { lock (q) return [.. q]; }

    /// <summary>İlk açılışta ağ geçidi, DNS ve iki bağımsız internet noktası eklenir. Kullanıcı hepsini değiştirebilir.</summary>
    public void EnsureDefaults(string? gateway)
    {
        var all = store.Targets();
        var gw = all.FirstOrDefault(t => t.Role == TargetRole.Gateway);
        if (gateway is not null) { if (gw is null) store.Save(new MonitorTarget { Name = L.T("Ağ geçidi"), Address = gateway, Role = TargetRole.Gateway }); else if (gw.Address != gateway) { gw.Address = gateway; store.Save(gw); } }
        if (all.Count > 0) return;
        store.Save(new MonitorTarget { Name = "Cloudflare (1.1.1.1)", Address = "1.1.1.1", Role = TargetRole.Internet, Probe = ProbeKind.Ping });
        store.Save(new MonitorTarget { Name = "Quad9 (9.9.9.9:443)", Address = "9.9.9.9", Port = 443, Role = TargetRole.Internet, Probe = ProbeKind.Tcp });
        store.Save(new MonitorTarget { Name = L.T("DNS çözümleme"), Address = "example.com", Role = TargetRole.Dns, Probe = ProbeKind.Dns });
    }

    public void Start()
    {
        if (_loop is not null) return;
        _stop = new(); var ct = _stop.Token;
        _loop = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try { await RunOnceAsync(ct); } catch (OperationCanceledException) { break; } catch (Exception e) { log.Error("Ağ ölçümü başarısız", e); }
                // while something is failing the interval is shortened a little (never below 5 s) so an outage is timed accurately
                var failing = Live().Any(l => l.Target.Enabled && l.Target.Role is TargetRole.Internet or TargetRole.Gateway && l.ConsecutiveFailures is > 0 and <= DownAfter);
                try { await Task.Delay(TimeSpan.FromSeconds(failing ? Math.Max(5, settings.Current.MonitorSeconds / 3) : Math.Clamp(settings.Current.MonitorSeconds, 5, 3600)), ct); } catch (OperationCanceledException) { break; }
            }
        });
    }

    public async Task RunOnceAsync(CancellationToken ct = default)
    {
        await _turn.WaitAsync(ct);
        try
        {
            var targets = store.Targets().Where(t => t.Enabled).ToList(); if (targets.Count == 0) return;
            var results = await Task.WhenAll(targets.Select(async t => (Target: t, Result: await prober.ProbeAsync(t, 2000, ct))));
            var now = clock.UtcNow;
            foreach (var (t, r) in results) { _last[t.Id] = (r, now); var q = _recent.GetOrAdd(t.Id, _ => new()); lock (q) { q.Enqueue(r); while (q.Count > 20) q.Dequeue(); } }
            store.AddMetrics(results.Select(x => new NetworkMetric { TargetId = x.Target.Id, At = now, Success = x.Result.Success, LatencyMs = x.Result.LatencyMs, LossPercent = x.Result.Success ? 0 : 100 }));
            foreach (var role in new[] { TargetRole.Gateway, TargetRole.Internet, TargetRole.Dns }) { var group = results.Where(x => x.Target.Role == role).ToList(); if (group.Count > 0) Evaluate(role, group.Any(x => x.Result.Success), group[0].Target, now); }
            foreach (var (t, r) in results) if (r.LatencyMs > settings.Current.HighLatencyMs && t.Role != TargetRole.Dns) WarnLatency(t, now);
            bus.Publish(new MetricsUpdated());
        }
        finally { _turn.Release(); }
    }

    private void Evaluate(TargetRole role, bool ok, MonitorTarget target, DateTime now)
    {
        bool? before; bool? after;
        lock (_roles)
        {
            var (up, streak) = _roles.GetValueOrDefault(role);
            before = up;
            streak = up == ok ? 0 : streak + 1; // consecutive results that contradict the current verdict
            if (up is null ? ok || streak >= DownAfter : streak >= (ok ? UpAfter : DownAfter)) { up = ok; streak = 0; }
            _roles[role] = (up, streak); after = up;
        }
        if (after == before || after is null) return;
        var name = role switch { TargetRole.Internet => L.T("İnternet"), TargetRole.Gateway => L.T("Ağ geçidi"), _ => "DNS" };
        TimeSpan? duration = null; var open = store.OpenOutage(role);
        if (after == false)
        {
            if (open is null) store.SaveOutage(new Outage { Role = role, Name = name, StartedAt = now });
            activity.Add(EventCategory.Network, role == TargetRole.Internet ? L.T("İnternet bağlantısı kesildi") : role == TargetRole.Gateway ? L.T("Ağ geçidine ulaşılamıyor") : L.T("DNS yanıt vermiyor"), target.Address, Severity.Warning);
        }
        else if (open is not null)
        {
            open.EndedAt = now; store.SaveOutage(open); duration = open.Duration;
            activity.Add(EventCategory.Network, L.T("{0} bağlantısı geri geldi", name), L.T("Kesinti süresi: {0}", Text(open.Duration)));
        }
        if (role == TargetRole.Internet && (before is not null || after == false)) bus.Publish(new InternetChanged(after.Value, duration));
        if (role == TargetRole.Gateway && (before is not null || after == false)) bus.Publish(new GatewayChanged(after.Value, target.Address));
    }
    public static string Text(TimeSpan t) => t.TotalMinutes < 1 ? L.T("{0} sn", (int)t.TotalSeconds) : t.TotalHours < 1 ? L.T("{0} dk {1} sn", (int)t.TotalMinutes, t.Seconds) : t.TotalDays < 1 ? L.T("{0} sa {1} dk", (int)t.TotalHours, t.Minutes) : L.T("{0} gün {1} sa", (int)t.TotalDays, t.Hours);

    private void WarnLatency(MonitorTarget t, DateTime now)
    {
        var q = Snapshot(_recent[t.Id]).TakeLast(3).ToList();
        if (q.Count < 3 || q.Any(r => r.LatencyMs is null || r.LatencyMs <= settings.Current.HighLatencyMs)) return; // three in a row, not a single spike
        if (_latencyWarned.TryGetValue(t.Id, out var last) && now - last < TimeSpan.FromMinutes(30)) return;
        _latencyWarned[t.Id] = now;
        var average = q.Average(r => r.LatencyMs!.Value);
        activity.Add(EventCategory.Network, L.T("Yüksek gecikme: {0}", t.Name), $"{average:0} ms", Severity.Warning);
        bus.Publish(new HighLatency(t.Name, average, settings.Current.HighLatencyMs));
    }

    public void ResetRole(TargetRole role) { lock (_roles) _roles.Remove(role); }
    public async ValueTask DisposeAsync() { if (_stop is null) return; await _stop.CancelAsync(); if (_loop is not null) await _loop; _stop.Dispose(); _stop = null; _loop = null; }
}

/// <summary>Kayıtlı yerel cihazların hâlâ ağda olup olmadığını düşük hızda yoklar.</summary>
public sealed class PresenceService(Func<IReadOnlyList<Device>> devices, Func<Device, CancellationToken, Task<bool>> isThere, Action<long, bool> report, Func<TimeSpan> interval, IAppLog log) : IAsyncDisposable
{
    private readonly Dictionary<long, int> _misses = [];
    private CancellationTokenSource? _stop; private Task? _loop;

    public void Start()
    {
        if (_loop is not null) return;
        _stop = new(); var ct = _stop.Token;
        _loop = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try { await RunOnceAsync(ct); await Task.Delay(interval(), ct); } catch (OperationCanceledException) { break; } catch (Exception e) { log.Error("Cihaz erişim denetimi başarısız", e); try { await Task.Delay(30_000, ct); } catch (OperationCanceledException) { break; } }
            }
        });
    }
    public Task RunOnceAsync(CancellationToken ct = default) => Parallel.ForEachAsync(devices(), new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = ct }, async (d, t) =>
    {
        var there = await isThere(d, t); int misses;
        lock (_misses) misses = _misses[d.Id] = there ? 0 : _misses.GetValueOrDefault(d.Id) + 1;
        if (there) report(d.Id, true); else if (misses >= 3) report(d.Id, false); // phones sleep: one missed answer is not "offline"
    });
    public async ValueTask DisposeAsync() { if (_stop is null) return; await _stop.CancelAsync(); if (_loop is not null) await _loop; _stop.Dispose(); _stop = null; _loop = null; }
}
