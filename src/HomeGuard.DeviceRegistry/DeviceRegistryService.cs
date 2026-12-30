using System.Collections.Concurrent;
using HomeGuard.Core;

namespace HomeGuard.DeviceRegistry;

public sealed record MergeSummary(int Seen, int Added, int Updated, IReadOnlyList<Device> NewDevices);

/// <summary>
/// Cihaz kimliği ve geçmişi. Kesin kimlik MAC adresi ya da entegrasyon kimliğidir. Yalnızca IP ile görülen cihaz "geçici" kayıttır:
/// MAC öğrenildiğinde aynı kayda yazılır, böylece bir cihaz iki kez görünmez; ama IP aynı diye iki ayrı MAC birleştirilmez.
/// </summary>
public sealed class DeviceRegistryService
{
    private readonly IDeviceStore _store; private readonly IEventBus _bus; private readonly ActivityLog _activity; private readonly IClock _clock;
    private readonly ConcurrentDictionary<long, Device> _cache = new();
    private readonly Lock _gate = new();

    public DeviceRegistryService(IDeviceStore store, IEventBus bus, ActivityLog activity, IClock clock) { _store = store; _bus = bus; _activity = activity; _clock = clock; Reload(); }

    public void Reload() { lock (_gate) { _cache.Clear(); foreach (var d in _store.All()) _cache[d.Id] = d; } _bus.Publish(new DevicesChanged()); }
    public IReadOnlyList<Device> All => [.. _cache.Values.OrderBy(d => d.Id)];
    public IReadOnlyList<Device> InHome(long homeId) => [.. _cache.Values.Where(d => d.HomeId == homeId).OrderByDescending(d => d.Favorite).ThenBy(d => d.DisplayName, StringComparer.Create(L.Turkish, true))];
    public Device? Find(long id) => _cache.GetValueOrDefault(id);

    // ---------- network observations ----------
    /// <param name="announce">İlk taramada false: evdeki bütün cihazlar için tek tek "yeni cihaz" bildirimi üretilmez.</param>
    public MergeSummary Apply(long homeId, IEnumerable<HostObservation> observations, bool announce = true)
    {
        int seen = 0, updated = 0; var added = new List<Device>(); var events = new List<HomeEvent>();
        lock (_gate)
            foreach (var o in observations)
            {
                seen++;
                var d = Match(homeId, o);
                if (d is null) { d = Create(homeId, o); added.Add(d); if (announce) events.Add(new DeviceDiscovered(d)); }
                else if (Merge(d, o, events)) updated++;
                if (o.Ports is not null) _store.SavePorts(d.Id, o.Ports.Select(p => new DeviceServicePort { DeviceId = d.Id, Port = p.Port, Service = p.Service, LastSeen = _clock.UtcNow }));
            }
        foreach (var d in added) _activity.Add(EventCategory.Device, L.T("Yeni cihaz bulundu: {0}", d.DisplayName), $"{d.Ip}{(d.Mac is null ? "" : $" · {d.Mac}")}", Severity.Info, d.Id, d.IsDemo);
        foreach (var e in events) _bus.Publish(e);
        _bus.Publish(new DevicesChanged());
        return new(seen, added.Count, updated, added);
    }

    private Device? Match(long homeId, HostObservation o)
    {
        var ip = o.Ip.ToString();
        var network = _cache.Values.Where(d => d.HomeId == homeId && !d.IsSmart).ToList();
        if (o.Mac is not null)
            return network.FirstOrDefault(d => d.Mac == o.Mac)
                ?? network.FirstOrDefault(d => d.Mac is null && d.Ip == ip && (d.Hostname is null || o.Hostname is null || d.Hostname.Equals(o.Hostname, StringComparison.OrdinalIgnoreCase))); // provisional record gains its real identity
        // Without a MAC the answer can only be attached to whichever record currently holds the address; no identity data is taken from it.
        return network.FirstOrDefault(d => d.Mac is null && d.Ip == ip) ?? network.Where(d => d.Ip == ip).OrderByDescending(d => d.LastSeen).FirstOrDefault();
    }

    private Device Create(long homeId, HostObservation o)
    {
        var now = _clock.UtcNow;
        var d = new Device
        {
            HomeId = homeId, Name = NameFor(o), Kind = o.Kind, KindIsGuess = o.KindIsGuess, Ip = o.Ip.ToString(), Mac = o.Mac, Vendor = o.Manufacturer ?? o.Vendor, Hostname = o.Hostname, Model = o.Model, ModelSource = o.ModelSource,
            DiscoverySources = string.Join(", ", o.Sources), Status = DeviceStatus.Online, FirstSeen = now, LastSeen = now, Known = o.IsSelf || o.IsGateway
        };
        _store.Save(d); _cache[d.Id] = d;
        ReleaseAddress(d);
        _store.AddHistory(d.Id, "İlk görülme", null, d.Ip);
        return d;
    }

    private bool Merge(Device d, HostObservation o, List<HomeEvent> events)
    {
        var changed = false; var ip = o.Ip.ToString();
        var trusted = o.Mac is not null || d.Mac is null; // a MAC-less answer must not rewrite the details of an identified device
        if (d.Mac is null && o.Mac is not null) { d.Mac = o.Mac; _store.AddHistory(d.Id, "MAC öğrenildi", null, o.Mac); changed = true; }
        if (d.Ip != ip) { var old = d.Ip; d.Ip = ip; _store.AddHistory(d.Id, "IP değişti", old, ip); events.Add(new DeviceAddressChanged(d, old, ip)); changed = true; }
        if (trusted)
        {
            changed |= Take(d.Hostname, o.Hostname, v => { if (d.Hostname is not null) _store.AddHistory(d.Id, "Ana makine adı değişti", d.Hostname, v); d.Hostname = v; });
            changed |= Take(d.Vendor, o.Manufacturer ?? (d.ModelSource is null ? o.Vendor : d.Vendor ?? o.Vendor), v => d.Vendor = v);
            if (o.Model is not null) { changed |= Take(d.Model, o.Model, v => d.Model = v); d.ModelSource = o.ModelSource; }
            if (o.Kind != DeviceKind.Unknown && o.Kind != d.Kind && (d.KindIsGuess || d.Kind == DeviceKind.Unknown) && (!o.KindIsGuess || d.Kind == DeviceKind.Unknown || o.Ports is not null)) { d.Kind = o.Kind; d.KindIsGuess = o.KindIsGuess; changed = true; }
            var name = NameFor(o);
            if (!IsPlaceholder(name) && name != d.Name) { d.Name = name; changed = true; } else if (IsPlaceholder(d.Name) && name != d.Name) { d.Name = name; changed = true; }
            var sources = string.Join(", ", (d.DiscoverySources ?? "").Split(", ", StringSplitOptions.RemoveEmptyEntries).Union(o.Sources).Order());
            if (sources != d.DiscoverySources) { d.DiscoverySources = sources; changed = true; }
        }
        SetOnline(d, events);
        _store.Save(d);
        ReleaseAddress(d);
        return changed;
        static bool Take(string? old, string? value, Action<string> set) { if (string.IsNullOrWhiteSpace(value) || value == old) return false; set(value); return true; }
    }

    /// <summary>Bir IP aynı anda tek cihazda olabilir: adresi devralan kesin kimlikli cihaz, eski sahibinin kaydından düşürür.</summary>
    private void ReleaseAddress(Device owner)
    {
        if (owner.Mac is null) return;
        foreach (var other in _cache.Values.Where(x => x.Id != owner.Id && x.HomeId == owner.HomeId && !x.IsSmart && x.Mac is not null && x.Ip == owner.Ip).ToList())
        {
            _store.AddHistory(other.Id, "IP bırakıldı", other.Ip, null);
            other.Ip = null; _store.Save(other);
        }
    }

    private static string NameFor(HostObservation o) => o.FriendlyName ?? o.Hostname ?? (o.IsGateway ? L.T("Router / Modem") : (o.Manufacturer ?? o.Vendor) is { } v ? $"{Shorten(v)} ({o.Ip})" : L.T("Cihaz {0}", o.Ip));
    private static bool IsPlaceholder(string name) => name.EndsWith(')') || name.StartsWith("Cihaz ") || name.StartsWith("Device ") || name is "Router / Modem";
    private static string Shorten(string vendor) { var w = vendor.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries); return w.Length > 2 ? string.Join(' ', w.Take(2)) : vendor.TrimEnd('.', ','); }

    // ---------- presence ----------
    private void SetOnline(Device d, List<HomeEvent> events)
    {
        var old = d.Status; d.LastSeen = _clock.UtcNow; d.Status = DeviceStatus.Online; d.OfflineNotified = false;
        if (old == DeviceStatus.Online) return;
        if (old == DeviceStatus.Offline) _store.AddHistory(d.Id, "Çevrimiçi oldu", null, d.Ip);
        events.Add(new DeviceStatusChanged(d, old, DeviceStatus.Online));
    }

    public void ReportPresence(long id, bool online, int chainDepth = 0)
    {
        var events = new List<HomeEvent>();
        lock (_gate)
        {
            if (Find(id) is not { } d) return;
            if (online) SetOnline(d, events);
            else if (d.Status != DeviceStatus.Offline)
            {
                var old = d.Status; d.Status = DeviceStatus.Offline;
                _store.AddHistory(d.Id, "Çevrimdışı oldu", d.Ip, null);
                events.Add(new DeviceStatusChanged(d, old, DeviceStatus.Offline) { ChainDepth = chainDepth });
            }
            _store.Save(d);
        }
        foreach (var e in events) _bus.Publish(e);
    }

    /// <summary>Uzun süredir görünmeyen cihazlar için bir kez uyarı üretir.</summary>
    public IReadOnlyList<Device> CheckMissing(TimeSpan limit)
    {
        var list = new List<Device>();
        lock (_gate)
            foreach (var d in _cache.Values.Where(d => d.Monitor && !d.OfflineNotified && d.Status == DeviceStatus.Offline && d.LastSeen is { } s && _clock.UtcNow - s >= limit)) { d.OfflineNotified = true; _store.Save(d); list.Add(d); }
        foreach (var d in list) _bus.Publish(new DeviceMissing(d, _clock.UtcNow - d.LastSeen!.Value));
        return list;
    }

    // ---------- integration entities ----------
    public (int Added, int Updated) ApplyEntities(IntegrationRecord integration, IEnumerable<RemoteEntity> entities, Func<RemoteEntity, bool> include, IReadOnlyList<Room>? rooms = null)
    {
        int added = 0, updated = 0;
        lock (_gate)
            foreach (var e in entities)
            {
                var d = _cache.Values.FirstOrDefault(x => x.IntegrationId == integration.Id && x.ExternalId == e.ExternalId);
                if (d is null && !include(e)) continue;
                var isNew = d is null;
                d ??= new Device { HomeId = integration.HomeId, IntegrationId = integration.Id, ExternalId = e.ExternalId, FirstSeen = _clock.UtcNow, Known = true, IsDemo = integration.IsDemo, DiscoverySources = integration.Name };
                var before = (d.Name, d.Kind, d.Capabilities, d.Model, d.LinkedDeviceId, d.Ip);
                d.Name = e.Name; d.Kind = e.Kind; d.KindIsGuess = false; d.Capabilities = e.Capabilities; d.Model = e.Model ?? d.Model; d.Vendor = e.Vendor ?? d.Vendor; d.ModelSource = e.Model is null ? d.ModelSource : integration.Name; d.Ip = e.Ip ?? d.Ip;
                var mac = Mac.Normalize(e.Mac);
                if (mac is not null) d.LinkedDeviceId = _cache.Values.FirstOrDefault(x => !x.IsSmart && x.HomeId == d.HomeId && x.Mac == mac)?.Id;
                if (isNew && e.Area is { } area) d.RoomId = rooms?.FirstOrDefault(r => string.Equals(r.Name, area, StringComparison.CurrentCultureIgnoreCase))?.Id;
                if (isNew) { d.Status = e.State.Available ? DeviceStatus.Online : DeviceStatus.Offline; d.LastSeen = e.State.Available ? _clock.UtcNow : null; }
                else if (before == (d.Name, d.Kind, d.Capabilities, d.Model, d.LinkedDeviceId, d.Ip)) continue;
                _store.Save(d); _cache[d.Id] = d;
                if (isNew) added++; else updated++;
            }
        if (added + updated > 0) _bus.Publish(new DevicesChanged());
        return (added, updated);
    }

    // ---------- user edits ----------
    public void Save(Device d)
    {
        lock (_gate)
        {
            if (d.IsSmart is false && d.Mac is not null && _cache.Values.Any(x => x.Id != d.Id && x.HomeId == d.HomeId && !x.IsSmart && x.Mac == d.Mac)) throw new InvalidOperationException(L.T("Bu MAC adresiyle kayıtlı bir cihaz zaten var."));
            if (d.Id == 0) d.FirstSeen = _clock.UtcNow;
            _store.Save(d); _cache[d.Id] = d;
        }
        _bus.Publish(new DevicesChanged());
    }
    public void MoveToRoom(long id, long? roomId)
    {
        if (Find(id) is not { } d || d.RoomId == roomId) return;
        d.RoomId = roomId; _store.Save(d); _store.AddHistory(id, "Oda değişti", null, roomId?.ToString()); _bus.Publish(new DevicesChanged());
    }
    public void Delete(long id) { lock (_gate) { _store.Delete(id); _cache.TryRemove(id, out _); foreach (var x in _cache.Values.Where(x => x.LinkedDeviceId == id)) x.LinkedDeviceId = null; } _bus.Publish(new DevicesChanged()); }

    /// <summary>Kullanıcı iki kaydın aynı cihaz olduğunu söylediğinde: geçici kayıt hedefe katılır. İki farklı MAC birleştirilemez.</summary>
    public void MergeInto(long sourceId, long targetId)
    {
        lock (_gate)
        {
            var s = Find(sourceId) ?? throw new InvalidOperationException(L.T("Cihaz bulunamadı.")); var t = Find(targetId) ?? throw new InvalidOperationException(L.T("Cihaz bulunamadı."));
            if (s.IsSmart || t.IsSmart || sourceId == targetId) throw new InvalidOperationException(L.T("Yalnızca ağ cihazları birleştirilebilir."));
            if (s.Mac is not null && t.Mac is not null) throw new InvalidOperationException(L.T("İki kaydın MAC adresi farklı; bunlar ayrı cihazlar."));
            t.CustomName ??= s.CustomName; t.RoomId ??= s.RoomId; t.Notes = string.Join("\n", new[] { t.Notes, s.Notes }.Where(n => n.Length > 0)); t.Tags = string.Join(", ", t.TagList.Union(s.TagList)); t.Favorite |= s.Favorite; t.FirstSeen = t.FirstSeen < s.FirstSeen ? t.FirstSeen : s.FirstSeen;
            var mac = t.Mac ?? s.Mac; if (s.LastSeen > t.LastSeen) { t.Ip = s.Ip; t.LastSeen = s.LastSeen; t.Status = s.Status; }
            _store.Delete(s.Id); _cache.TryRemove(s.Id, out _);
            t.Mac = mac; _store.Save(t); _store.AddHistory(t.Id, "Kayıt birleştirildi", s.DisplayName, t.DisplayName);
        }
        _bus.Publish(new DevicesChanged());
    }

    /// <summary>Cihazın şu anda gerçekten ne kadar desteklendiği.</summary>
    public static SupportLevel SupportOf(Device d, LinkState? integration, bool brandHasIntegration)
    {
        if (d.IsSmart)
        {
            if (integration is LinkState.NotConfigured) return SupportLevel.NotConfigured;
            if (integration is not (LinkState.Connected or null) || d.Status == DeviceStatus.Offline) return SupportLevel.Disconnected;
            var controls = d.Capabilities & Capability.Controls;
            return controls != 0 ? SupportLevel.Controllable : (d.Capabilities & (Capability.ReadValue | Capability.ReadBinary | Capability.Snapshot)) != 0 ? SupportLevel.Monitorable : SupportLevel.Partial;
        }
        if (d.Status == DeviceStatus.Offline) return SupportLevel.Disconnected;
        if (brandHasIntegration) return SupportLevel.NotConfigured;
        return d.Ip is not null && d.Monitor ? SupportLevel.Monitorable : SupportLevel.Discovered;
    }
}
