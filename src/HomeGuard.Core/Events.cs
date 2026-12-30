using System.Collections.Concurrent;

namespace HomeGuard.Core;

/// <summary>Modüller birbirini doğrudan tanımaz; olaylar bu yoldan akar.</summary>
public abstract record HomeEvent { public DateTime At { get; init; } = DateTime.UtcNow; /// <summary>Bir otomasyonun yol açtığı olaylarda zincir derinliği; döngüyü kesmek için kullanılır.</summary>
    public int ChainDepth { get; init; } }
public sealed record DeviceDiscovered(Device Device) : HomeEvent;
public sealed record DeviceStatusChanged(Device Device, DeviceStatus Old, DeviceStatus New) : HomeEvent;
public sealed record DeviceAddressChanged(Device Device, string? OldIp, string? NewIp) : HomeEvent;
public sealed record DeviceMissing(Device Device, TimeSpan Since) : HomeEvent;
public sealed record DevicesChanged : HomeEvent;
public sealed record EntityStateChanged(Device Device, EntityState? Old, EntityState New) : HomeEvent;
public sealed record InternetChanged(bool Online, TimeSpan? OutageDuration = null) : HomeEvent;
public sealed record GatewayChanged(bool Online, string Address) : HomeEvent;
public sealed record HighLatency(string Target, double LatencyMs, double ThresholdMs) : HomeEvent;
public sealed record MetricsUpdated : HomeEvent;
public sealed record ScanFinished(NetworkScan Scan) : HomeEvent;
public sealed record IntegrationStateChanged(IntegrationRecord Integration, LinkState State, string? Detail) : HomeEvent;
public sealed record CameraStatusChanged(CameraRecord Camera, LinkState Old) : HomeEvent;
public sealed record CameraMotion(CameraRecord Camera, string Kind, bool Active) : HomeEvent;
public sealed record AutomationFinished(AutomationRun Run) : HomeEvent;
public sealed record NotificationAdded(Notification Notification, bool ShowToast) : HomeEvent;
public sealed record ActivityLogged(ActivityEvent Event) : HomeEvent;

public interface IEventBus { void Publish(HomeEvent e); IDisposable Subscribe<T>(Action<T> handler) where T : HomeEvent; }

public sealed class EventBus(IAppLog? log = null) : IEventBus
{
    private readonly ConcurrentDictionary<Guid, Action<HomeEvent>> _handlers = new();
    public void Publish(HomeEvent e)
    {
        foreach (var h in _handlers.Values)
            try { h(e); } catch (Exception x) { log?.Error($"Olay işleyicisi hata verdi: {e.GetType().Name}", x); } // one faulty listener must not silence the others
    }
    public IDisposable Subscribe<T>(Action<T> handler) where T : HomeEvent
    {
        var id = Guid.NewGuid();
        _handlers[id] = e => { if (e is T t) handler(t); };
        return new Unsubscriber(() => _handlers.TryRemove(id, out _));
    }
    private sealed class Unsubscriber(Action dispose) : IDisposable { public void Dispose() => dispose(); }
}
