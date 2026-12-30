using System.Collections.Concurrent;
using HomeGuard.Core;
using HomeGuard.DeviceRegistry;

namespace HomeGuard.SmartHome;

/// <summary>
/// Entegrasyon bağlantılarını ayakta tutar, cihazların son bildirilen durumunu saklar ve komutları doğrulayarak gönderir.
/// Bir komut ancak cihaz yeni durumu kendisi bildirdiğinde "onaylandı" sayılır.
/// </summary>
public sealed class SmartHomeService(IIntegrationStore store, IHomeStore homes, DeviceRegistryService registry, Func<IntegrationRecord, ISmartIntegration> factory, ISecretVault vault, IEventBus bus, ActivityLog activity, SettingsService settings, IClock clock, IAppLog log) : IDeviceControl, IAsyncDisposable
{
    private sealed record Live(ISmartIntegration Integration, CancellationTokenSource Stop) { public Task? Loop { get; set; } public SemaphoreSlim Wake { get; } = new(0, 1); }
    private readonly ConcurrentDictionary<long, Live> _live = new(); private readonly ConcurrentDictionary<long, EntityState> _states = new(); private readonly ConcurrentDictionary<long, (int Depth, DateTime Until)> _causes = new(); private readonly ConcurrentDictionary<long, ConcurrentQueue<EntityState>> _watching = new();
    public TimeSpan VerifyTimeout { get; set; } = TimeSpan.FromSeconds(6);
    public TimeSpan FirstRetry { get; set; } = TimeSpan.FromSeconds(5);

    public IReadOnlyList<IntegrationRecord> Records => store.Integrations();
    public ISmartIntegration? Find(long id) => _live.TryGetValue(id, out var l) ? l.Integration : null;
    public LinkState LinkOf(IntegrationRecord r) => !r.Enabled ? LinkState.Disabled : Find(r.Id)?.State ?? LinkState.Disconnected;
    public EntityState? StateOf(long deviceId) => _states.GetValueOrDefault(deviceId);

    public void Start() { foreach (var r in store.Integrations().Where(r => r.Enabled && !_live.ContainsKey(r.Id))) Launch(r); }

    // ---------- life cycle ----------
    /// <summary>Ayarları bağlanarak dener; başarılıysa kaydedip çalıştırır. Başarısız ayar kaydedilmez.</summary>
    public async Task<IReadOnlyList<RemoteEntity>> AddOrUpdateAsync(IntegrationRecord r, IReadOnlyDictionary<string, string?> secrets, CancellationToken ct)
    {
        var isNew = r.Id == 0; var previous = isNew ? null : store.Integrations().FirstOrDefault(x => x.Id == r.Id); var oldSecrets = secrets.Keys.ToDictionary(k => k, k => isNew ? null : vault.Get(r.SecretKey(k)));
        if (isNew) r.CreatedAt = clock.UtcNow;
        await StopAsync(r.Id); store.Save(r); foreach (var (k, v) in secrets) if (v is not null) vault.Set(r.SecretKey(k), v);
        var integration = factory(r);
        try
        {
            await integration.ConnectAsync(ct); var entities = await integration.ListAsync(ct);
            r.LastConnectedAt = clock.UtcNow; store.Save(r); Launch(r, integration);
            if (isNew) activity.Add(EventCategory.Integration, L.T("Entegrasyon eklendi: {0}", r.Name), IntegrationCatalog.Find(r.Type)?.Name ?? r.Type, demo: r.IsDemo);
            return entities;
        }
        catch
        {
            await integration.DisposeAsync();
            if (isNew) { store.DeleteIntegration(r.Id); vault.Remove($"integration:{r.Id}:"); r.Id = 0; }
            else { store.Save(previous!); foreach (var (k, v) in oldSecrets) vault.Set(r.SecretKey(k), v); if (previous!.Enabled) Launch(previous); }
            throw;
        }
    }

    public (int Added, int Updated) Import(IntegrationRecord r, IEnumerable<RemoteEntity> entities, Func<RemoteEntity, bool> include)
    {
        var list = entities.ToList(); var result = registry.ApplyEntities(r, list, include, homes.Rooms(r.HomeId));
        foreach (var e in list) Update(r.Id, e.ExternalId, e.State);
        return result;
    }

    public async Task SetEnabledAsync(IntegrationRecord r, bool enabled) { r.Enabled = enabled; store.Save(r); await StopAsync(r.Id); if (enabled) Launch(r); else { MarkUnavailable(r.Id); bus.Publish(new IntegrationStateChanged(r, LinkState.Disabled, null)); } }
    public async Task DeleteAsync(IntegrationRecord r) { await StopAsync(r.Id); store.DeleteIntegration(r.Id); vault.Remove($"integration:{r.Id}:"); registry.Reload(); activity.Add(EventCategory.Integration, L.T("Entegrasyon kaldırıldı: {0}", r.Name)); }
    /// <summary>Bekleyen yeniden denemeyi hemen yapar.</summary>
    public void Refresh(long? id = null) { foreach (var (key, l) in _live) if (id is null || key == id) try { l.Wake.Release(); } catch (SemaphoreFullException) { } }

    private void Launch(IntegrationRecord r, ISmartIntegration? connected = null)
    {
        var integration = connected ?? factory(r); var live = new Live(integration, new());
        integration.EntityChanged += (_, id, s) => Update(r.Id, id, s);
        integration.StateChanged += i => { bus.Publish(new IntegrationStateChanged(r, i.State, i.StateDetail)); if (i.State is LinkState.Disconnected or LinkState.AuthenticationFailed or LinkState.CertificateNotTrusted) MarkUnavailable(r.Id); };
        _live[r.Id] = live; live.Loop = Task.Run(() => SuperviseAsync(r, live, live.Stop.Token));
        if (connected is not null) bus.Publish(new IntegrationStateChanged(r, connected.State, null));
    }

    private async Task SuperviseAsync(IntegrationRecord r, Live live, CancellationToken ct)
    {
        var i = live.Integration; var wait = FirstRetry; var announced = i.State == LinkState.Connected;
        while (!ct.IsCancellationRequested)
        {
            TimeSpan pause;
            try
            {
                if (i.State != LinkState.Connected)
                {
                    await i.ConnectAsync(ct); r.LastConnectedAt = clock.UtcNow; store.Save(r);
                    if (announced) activity.Add(EventCategory.Integration, L.T("{0} yeniden bağlandı", r.Name), demo: r.IsDemo); announced = true;
                }
                var entities = await i.ListAsync(ct); registry.ApplyEntities(r, entities, _ => false); foreach (var e in entities) Update(r.Id, e.ExternalId, e.State);
                wait = FirstRetry; pause = i.PushesState ? TimeSpan.FromMinutes(5) : TimeSpan.FromSeconds(Math.Clamp(settings.Current.StatePollSeconds, 5, 3600));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception e)
            {
                log.Warn($"Entegrasyon hatası ({r.Name}): {e.Message}"); MarkUnavailable(r.Id);
                // wrong credentials will not become right by retrying; hammering the service could lock the account
                pause = i.State is LinkState.AuthenticationFailed or LinkState.CertificateNotTrusted or LinkState.NotConfigured ? TimeSpan.FromMinutes(30) : wait;
                wait = TimeSpan.FromSeconds(Math.Min(300, wait.TotalSeconds * 2));
            }
            try
            {
                // a pushed integration that drops wakes the loop early
                var until = DateTime.UtcNow + pause; while (DateTime.UtcNow < until && !ct.IsCancellationRequested) { if (await live.Wake.WaitAsync(TimeSpan.FromSeconds(Math.Clamp((until - DateTime.UtcNow).TotalSeconds, .05, 2)), ct)) break; if (i.PushesState && i.State == LinkState.Disconnected && pause > wait) { pause = wait; until = DateTime.UtcNow + wait; } }
            }
            catch (OperationCanceledException) { break; }
        }
    }

    /// <summary>Kaydı değiştirmeden bağlantıyı kapatır; <see cref="Start"/> yeniden açar.</summary>
    public Task SuspendAsync(long id) => StopAsync(id);
    private async Task StopAsync(long id)
    {
        if (!_live.TryRemove(id, out var l)) return;
        await l.Stop.CancelAsync(); if (l.Loop is not null) try { await l.Loop.WaitAsync(TimeSpan.FromSeconds(10)); } catch (TimeoutException) { }
        await l.Integration.DisposeAsync();
    }

    // ---------- state ----------
    private IEnumerable<Device> DevicesOf(long integrationId) => registry.All.Where(d => d.IntegrationId == integrationId);
    private void Update(long integrationId, string externalId, EntityState state) { if (DevicesOf(integrationId).FirstOrDefault(d => d.ExternalId == externalId) is { } d) Update(d, state); }
    private void Update(Device d, EntityState state)
    {
        var old = _states.GetValueOrDefault(d.Id); _states[d.Id] = state; if (_watching.TryGetValue(d.Id, out var watch)) watch.Enqueue(state); var depth = _causes.TryGetValue(d.Id, out var c) && c.Until > clock.UtcNow ? c.Depth : 0;
        if ((d.Status == DeviceStatus.Online) != state.Available) registry.ReportPresence(d.Id, state.Available, depth);
        if (!state.SameAs(old)) bus.Publish(new EntityStateChanged(d, old, state) { ChainDepth = depth });
    }
    private void MarkUnavailable(long integrationId) { foreach (var d in DevicesOf(integrationId)) if (_states.GetValueOrDefault(d.Id) is not { Available: false }) Update(d, (_states.GetValueOrDefault(d.Id) ?? new()) with { Available = false }); }

    /// <summary>Elle yenileme: cihazın durumunu şimdi okur.</summary>
    public async Task<EntityState?> RefreshAsync(long deviceId, CancellationToken ct)
    {
        if (registry.Find(deviceId) is not { IntegrationId: { } iid, ExternalId: { } ext } d || Find(iid) is not { State: LinkState.Connected } i) return StateOf(deviceId);
        if (await i.ReadAsync(ext, ct) is { } s) Update(d, s); return StateOf(deviceId);
    }
    public async Task<byte[]?> SnapshotAsync(long deviceId, CancellationToken ct) => registry.Find(deviceId) is { IntegrationId: { } iid, ExternalId: { } ext } && Find(iid) is ISnapshotSource s ? await s.SnapshotAsync(ext, ct) : null;

    // ---------- control ----------
    public static string? Validate(Device d, DeviceCommand c)
    {
        if (!d.IsSmart || (d.Capabilities & c.Requires) == 0) return L.T("{0} bu komutu desteklemiyor.", d.DisplayName);
        return c.Kind switch
        {
            CommandKind.SetBrightness or CommandKind.SetPosition or CommandKind.SetFanSpeed or CommandKind.SetVolume when c.Number is null or < 0 or > 100 => L.T("Değer 0 ile 100 arasında olmalı."),
            CommandKind.SetTemperature when c.Number is null or < 5 or > 35 => L.T("Hedef sıcaklık 5 ile 35 °C arasında olmalı."), CommandKind.SetColorTemperature when c.Number is null or < 1500 or > 10000 => L.T("Renk sıcaklığı 1500 ile 10000 K arasında olmalı."),
            CommandKind.SetColor when c.Text is not { Length: 7 } => L.T("Renk #RRGGBB biçiminde olmalı."), _ => null
        };
    }

    public async Task<CommandResult> SendAsync(long deviceId, DeviceCommand command, string source, int chainDepth = 0, CancellationToken ct = default)
    {
        if (registry.Find(deviceId) is not { } d) return new(CommandOutcome.Failed, L.T("Cihaz bulunamadı."));
        var before = StateOf(d.Id); if (command.Kind == CommandKind.Toggle && before?.On is { } on) command = new(on ? CommandKind.TurnOff : CommandKind.TurnOn);
        var result = await RunAsync(d, command, before, chainDepth, ct);
        activity.Add(EventCategory.SmartHome, $"{d.DisplayName}: {command}", $"{Labels.Of(result.Outcome)} · {source}{(result.Outcome == CommandOutcome.Confirmed ? "" : $" · {result.Message}")}", result.Outcome == CommandOutcome.Failed ? Severity.Warning : Severity.Info, d.Id, d.IsDemo);
        return result;
    }

    private async Task<CommandResult> RunAsync(Device d, DeviceCommand command, EntityState? before, int depth, CancellationToken ct)
    {
        if (Validate(d, command) is { } invalid) return new(CommandOutcome.Failed, invalid);
        if (Find(d.IntegrationId!.Value) is not { State: LinkState.Connected } i) return new(CommandOutcome.Failed, L.T("Entegrasyon bağlı değil; komut gönderilmedi."));
        var slow = d.Kind is DeviceKind.Cover; var timeout = slow ? VerifyTimeout * 4 : VerifyTimeout; _causes[d.Id] = (depth, clock.UtcNow + timeout + TimeSpan.FromSeconds(5));
        var reports = new ConcurrentQueue<EntityState>(); _watching[d.Id] = reports; // every report counts, even one that is replaced a moment later
        try
        {
            await i.SendAsync(d.ExternalId!, command, ct);
            var until = DateTime.UtcNow + timeout; var delay = 120; EntityState? state = null; bool? reflected = null;
            while (DateTime.UtcNow < until)
            {
                await Task.Delay(delay, ct); delay = Math.Min(delay * 2, i.PushesState ? 250 : 1000);
                state = i.PushesState ? StateOf(d.Id) ?? await i.ReadAsync(d.ExternalId!, ct) : await i.ReadAsync(d.ExternalId!, ct);
                while (reports.TryDequeue(out var report)) if (command.IsReflectedIn(report, before) == true) return new(CommandOutcome.Confirmed, L.T("Cihaz yeni durumu bildirdi."), report);
                if (state is null) continue; if (!i.PushesState) Update(d, state);
                if (!state.Available) return new(CommandOutcome.Failed, L.T("Komut gönderildi ancak cihaz erişilemez durumda."), state);
                reflected = command.IsReflectedIn(state, before); if (reflected == true) return new(CommandOutcome.Confirmed, L.T("Cihaz yeni durumu bildirdi."), state);
            }
            return new(CommandOutcome.Unconfirmed, reflected is null ? L.T("Komut kabul edildi, ancak cihaz bu özelliğin durumunu bildirmiyor.") : L.T("Komut kabul edildi, ancak cihaz yeni durumu bildirmedi."), state);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return new(CommandOutcome.Unconfirmed, L.T("Bekleme iptal edildi; sonuç bilinmiyor.")); }
        catch (Exception e) { return new(CommandOutcome.Failed, Net.Explain(e).Message); }
        finally { _watching.TryRemove(new(d.Id, reports)); }
    }

    public async Task<GroupCommandResult> SendGroupAsync(IEnumerable<long> deviceIds, DeviceCommand command, string source, int chainDepth = 0, CancellationToken ct = default)
    {
        var list = deviceIds.Distinct().Select(registry.Find).OfType<Device>().Where(d => d.IsSmart && (d.Capabilities & command.Requires) != 0).ToList(); var results = new ConcurrentDictionary<long, CommandResult>();
        await Parallel.ForEachAsync(list, new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = ct }, async (d, t) => results[d.Id] = await SendAsync(d.Id, command, source, chainDepth, t));
        return new([.. list.Select(d => (d, results[d.Id]))]);
    }

    public async ValueTask DisposeAsync() => await Task.WhenAll(_live.Keys.ToList().Select(StopAsync));
}
