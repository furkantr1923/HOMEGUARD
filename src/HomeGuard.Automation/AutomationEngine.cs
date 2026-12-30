using System.Collections.Concurrent;
using System.Diagnostics;
using HomeGuard.Core;

namespace HomeGuard.Automation;

public interface IServiceCaller { Task CallAsync(long integrationId, string target, string payload, CancellationToken ct); }

/// <summary>
/// Olay güdümlü kural motoru. Döngüye karşı dört katman vardır: kayıt sırasında çevrim denetimi, kural başına bekleme süresi,
/// olay zincirinde derinlik sınırı ve kısa sürede aşırı çalışan kuralı durduran sigorta.
/// </summary>
public sealed class AutomationEngine(IAutomationStore store, IHomeStore homes, Func<long, Device?> device, IDeviceControl control, INotifier notifier, IServiceCaller services, Func<bool?> internet, IEventBus bus, ActivityLog activity, IClock clock, IAppLog log) : IAsyncDisposable
{
    public const int MaxChain = 4, FuseRuns = 20; public static readonly TimeSpan FuseWindow = TimeSpan.FromMinutes(5);
    private readonly List<IDisposable> _subscriptions = []; private readonly ConcurrentDictionary<long, byte> _running = new(); private readonly ConcurrentDictionary<long, DateTime> _lastRun = new(); private readonly ConcurrentDictionary<long, Queue<DateTime>> _fuse = new(); private readonly ConcurrentDictionary<long, string> _timeFired = new();
    private IReadOnlyList<(AutomationRule Rule, RuleDefinition Definition)> _rules = []; private CancellationTokenSource? _stop; private Task? _timer;

    public void Start(bool withTimer = true)
    {
        Reload(); if (_stop is not null) return; _stop = new(); var ct = _stop.Token;
        void On<T>(Action<T> h) where T : HomeEvent => _subscriptions.Add(bus.Subscribe(h));
        On<EntityStateChanged>(OnState); On<DeviceStatusChanged>(e => { if (e.Old != DeviceStatus.Unknown) Fire(t => t.DeviceId == e.Device.Id && t.Kind == (e.New == DeviceStatus.Online ? TriggerKind.DeviceOnline : TriggerKind.DeviceOffline), e.New == DeviceStatus.Online ? L.T("{0} çevrimiçi oldu", e.Device.DisplayName) : L.T("{0} çevrimdışı oldu", e.Device.DisplayName), e.ChainDepth); });
        On<InternetChanged>(e => Fire(t => t.Kind == (e.Online ? TriggerKind.InternetUp : TriggerKind.InternetDown), e.Online ? L.T("İnternet geri geldi") : L.T("İnternet kesildi"), 0));
        On<CameraMotion>(e => { if (e is { Active: true, Kind: "Hareket" }) Fire(t => t.Kind == TriggerKind.CameraMotion, L.T("{0} hareket bildirdi", e.Camera.Name), 0); });
        if (withTimer) _timer = Task.Run(async () => { using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10)); try { while (await timer.WaitForNextTickAsync(ct)) Tick(); } catch (OperationCanceledException) { } });
    }
    public void Reload() => _rules = [.. store.Rules().Select(r => (r, RuleDefinition.Parse(r.DefinitionJson)))];

    /// <summary>Saat tetikleyicileri. Aynı kural aynı dakikada bir kez çalışır.</summary>
    public void Tick()
    {
        var now = clock.Now; var minute = now.Hour * 60 + now.Minute; var stamp = now.ToString("yyyyMMddHHmm");
        foreach (var (rule, d) in _rules) if (rule.Enabled && d.Triggers.FirstOrDefault(t => t.Kind == TriggerKind.Time && t.TimeMinutes == minute && Compare.InDays(t.Days, now.DayOfWeek)) is not null && _timeFired.GetValueOrDefault(rule.Id) != stamp) { _timeFired[rule.Id] = stamp; Launch(rule, d, L.T("Saat {0}", now.ToString("HH:mm")), 0); }
    }

    private void OnState(EntityStateChanged e)
    {
        if (e.Old is null || !e.New.Available || !e.Old.Available) return; // the first report after a connection is not a change in the house
        Fire(t => t.DeviceId == e.Device.Id && t.Kind switch
        {
            TriggerKind.MotionDetected => e.New.On == true && e.Old.On != true,
            TriggerKind.SensorChanged when t.Op == Comparison.Changed => !Equals(e.Old.Field(t.Field), e.New.Field(t.Field)),
            TriggerKind.SensorChanged or TriggerKind.StateBecomes => Compare.Holds(e.New.Field(t.Field), t.Op == Comparison.Changed ? Comparison.Equal : t.Op, t.Value) && !Compare.Holds(e.Old.Field(t.Field), t.Op == Comparison.Changed ? Comparison.Equal : t.Op, t.Value), // only when the threshold is crossed
            _ => false
        }, L.T("{0} durumu değişti", e.Device.DisplayName), e.ChainDepth);
    }

    private void Fire(Func<TriggerDef, bool> match, string trigger, int depth) { foreach (var (rule, d) in _rules) if (rule.Enabled && d.Triggers.Any(match)) Launch(rule, d, trigger, depth); }
    private void Launch(AutomationRule rule, RuleDefinition d, string trigger, int depth) => _ = Task.Run(async () => { try { await RunAsync(rule, d, trigger, depth, false, _stop?.Token ?? default); } catch (OperationCanceledException) { } catch (Exception e) { log.Error($"Otomasyon çalıştırılamadı: {rule.Name}", e); } });

    /// <summary>Elle çalıştırma: koşullar değerlendirilmez, bekleme süresi uygulanmaz.</summary>
    public Task<AutomationRun?> RunNowAsync(long ruleId, string source, int depth = 0, CancellationToken ct = default) => _rules.FirstOrDefault(r => r.Rule.Id == ruleId) is { Rule: { } rule } x ? RunAsync(rule, x.Definition, source, depth, true, ct) : Task.FromResult<AutomationRun?>(null);

    private async Task<AutomationRun?> RunAsync(AutomationRule rule, RuleDefinition d, string trigger, int depth, bool manual, CancellationToken ct)
    {
        var now = clock.UtcNow;
        if (depth > MaxChain) return Record(rule, trigger, L.T("Durduruldu"), false, L.T("Otomasyonlar birbirini art arda tetikledi; zincir {0}. adımda kesildi.", MaxChain), 0);
        if (!manual && _lastRun.TryGetValue(rule.Id, out var last) && now - last < TimeSpan.FromSeconds(rule.CooldownSeconds)) return null;
        if (!_running.TryAdd(rule.Id, 0)) return null; // still busy with the previous trigger
        try
        {
            if (!manual && !Holds(d.Conditions)) return null;
            _lastRun[rule.Id] = now;
            var q = _fuse.GetOrAdd(rule.Id, _ => new()); lock (q) { while (q.Count > 0 && now - q.Peek() > FuseWindow) q.Dequeue(); q.Enqueue(now); }
            if (q.Count > FuseRuns) { rule.Enabled = false; store.Save(rule); q.Clear(); return Record(rule, trigger, L.T("Otomatik durduruldu"), false, L.T("Kural {0} dakikada {1} defadan fazla çalıştı. Döngü olasılığına karşı kapatıldı; tetikleyicisini gözden geçirin.", FuseWindow.TotalMinutes, FuseRuns), 0); }
            var sw = Stopwatch.StartNew(); var lines = new List<string>(); int failed = 0, unsure = 0;
            foreach (var a in d.Actions)
            {
                try { var (ok, text) = await DoAsync(rule, a, depth, ct); lines.Add(text); if (ok is false) failed++; else if (ok is null) unsure++; }
                catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested) { failed++; lines.Add(Net.Explain(e).Message); }
            }
            rule.LastRunAt = now; store.Save(rule);
            return Record(rule, trigger, failed > 0 ? failed == d.Actions.Count ? L.T("Başarısız") : L.T("Kısmen başarılı") : unsure > 0 ? L.T("Çalıştı, doğrulanamadı") : L.T("Başarılı"), failed == 0, string.Join("\n", lines), (int)sw.ElapsedMilliseconds);
        }
        finally { _running.TryRemove(rule.Id, out _); }
    }

    private async Task<(bool? Ok, string Text)> DoAsync(AutomationRule rule, ActionDef a, int depth, CancellationToken ct)
    {
        switch (a.Kind)
        {
            case ActionKind.DeviceCommand:
                {
                    if (a.DeviceId is not { } id || device(id) is not { } d) return (false, L.T("Eylemdeki cihaz artık yok."));
                    if (a.ToCommand().IsRisky(d.Kind) && !rule.RiskAccepted) return (false, L.T("{0}: riskli eylem onaylanmadığı için çalıştırılmadı.", d.DisplayName));
                    var r = await control.SendAsync(id, a.ToCommand(), L.T("Otomasyon: {0}", rule.Name), depth + 1, ct); return (r.Outcome == CommandOutcome.Confirmed ? true : r.Outcome == CommandOutcome.Failed ? false : null, $"{d.DisplayName}: {a.ToCommand()} · {Labels.Of(r.Outcome)}{(r.Ok ? "" : $" ({r.Message})")}");
                }
            case ActionKind.GroupCommand:
                {
                    var ids = homes.GroupMembers().Where(m => m.GroupId == a.GroupId).Select(m => m.DeviceId).ToList(); var c = a.ToCommand();
                    if (!rule.RiskAccepted && ids.Select(device).Any(d => d is not null && c.IsRisky(d.Kind))) return (false, L.T("Grup: riskli eylem onaylanmadığı için çalıştırılmadı."));
                    var r = await control.SendGroupAsync(ids, c, L.T("Otomasyon: {0}", rule.Name), depth + 1, ct); return r.Items.Count == 0 ? (false, L.T("Grupta bu komutu destekleyen cihaz yok.")) : (r.Failed > 0 ? false : r.Unconfirmed > 0 ? null : true, L.T("Grup: {0}", r.Summary));
                }
            case ActionKind.Notify: notifier.Notify(NotificationKind.Automation, Severity.Info, a.Text, a.Message.Length > 0 ? a.Message : L.T("“{0}” otomasyonu çalıştı.", rule.Name), $"auto:{rule.Id}:{a.Text}", demo: rule.IsDemo); return (true, L.T("Bildirim gönderildi: {0}", a.Text));
            case ActionKind.RunAutomation: { if (a.RuleId is not { } id) return (false, L.T("Çalıştırılacak otomasyon artık yok.")); var r = await RunNowAsync(id, L.T("Otomasyon: {0}", rule.Name), depth + 1, ct); return r is null ? (false, L.T("Otomasyon çalıştırılamadı (silinmiş ya da şu anda çalışıyor).")) : (r.Success, $"{r.RuleName}: {r.Outcome}"); }
            case ActionKind.ServiceCall: if (!rule.RiskAccepted) return (false, L.T("Servis çağrısı onaylanmadığı için çalıştırılmadı.")); await services.CallAsync(a.IntegrationId!.Value, a.Text, a.Message, ct); return (null, L.T("Servis çağrısı gönderildi: {0}", a.Text)); // no device state to check afterwards
            default: await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(a.WaitSeconds, 1, 3600)), ct); return (true, L.T("{0} sn beklendi", a.WaitSeconds));
        }
    }

    public bool Holds(ConditionGroup g)
    {
        if (g.IsEmpty) return true;
        var results = g.Items.Select(Holds).Concat(g.Groups.Where(x => !x.IsEmpty).Select(Holds)); return g.Any ? results.Any(x => x) : results.All(x => x);
    }
    private bool Holds(ConditionDef c)
    {
        var now = clock.Now;
        return c.Kind switch
        {
            ConditionKind.TimeRange => Compare.InDays(c.Days, now.DayOfWeek) && Compare.InRange(c.FromMinutes, c.ToMinutes, now.Hour * 60 + now.Minute), ConditionKind.Internet => internet() is { } up && up == (c.Value == "true"),
            ConditionKind.DeviceOnline => c.DeviceId is { } id && device(id) is { } d && d.Status != DeviceStatus.Unknown && (d.Status == DeviceStatus.Online) == (c.Value == "true"),
            _ => c.DeviceId is { } sid && control.StateOf(sid) is { Available: true } s && Compare.Holds(s.Field(c.Field), c.Op, c.Value) // an unknown state never satisfies a condition
        };
    }

    private AutomationRun Record(AutomationRule rule, string trigger, string outcome, bool success, string detail, int ms)
    {
        var run = new AutomationRun { RuleId = rule.Id, RuleName = rule.Name, At = clock.UtcNow, Trigger = trigger, Outcome = outcome, Success = success, Detail = detail, DurationMs = ms }; store.AddRun(run);
        activity.Add(EventCategory.Automation, L.T("Otomasyon: {0}", rule.Name), $"{trigger} → {outcome}", success ? Severity.Info : Severity.Warning, demo: rule.IsDemo); bus.Publish(new AutomationFinished(run)); return run;
    }

    /// <summary>Kuralı denetleyip kaydeder. Riskli eylem varsa açık onay olmadan kaydetmez.</summary>
    public void Save(AutomationRule rule, RuleDefinition d, bool riskAccepted)
    {
        var problems = RuleInspector.Problems(rule, d, store.Rules(), device); if (problems.Count > 0) throw new InvalidOperationException(string.Join("\n", problems));
        var risks = RuleInspector.Risks(d, device, g => [.. homes.GroupMembers().Where(m => m.GroupId == g).Select(m => device(m.DeviceId)).OfType<Device>()]); if (risks.Count > 0 && !riskAccepted) throw new InvalidOperationException(L.T("Bu otomasyon riskli eylem içeriyor; kaydetmek için onaylayın."));
        rule.RiskAccepted = risks.Count > 0; rule.DefinitionJson = d.ToJson(); if (rule.Id == 0) rule.CreatedAt = clock.UtcNow; store.Save(rule); Reload();
    }
    public void SetEnabled(AutomationRule rule, bool enabled) { rule.Enabled = enabled; store.Save(rule); if (_fuse.TryGetValue(rule.Id, out var q)) lock (q) q.Clear(); Reload(); }
    public void Delete(long id) { store.DeleteRule(id); Reload(); }
    public async ValueTask DisposeAsync() { foreach (var s in _subscriptions) s.Dispose(); _subscriptions.Clear(); if (_stop is null) return; await _stop.CancelAsync(); if (_timer is not null) await _timer; _stop = null; }
}
