namespace HomeGuard.Core;

/// <summary>Parola ve erişim belirteçleri için kasa. Değerler Windows DPAPI ile, oturum açmış kullanıcıya bağlı şifrelenir.</summary>
public interface ISecretVault { void Set(string key, string? value); string? Get(string key); void Remove(string prefix); }

public interface ISettingsStore { string? Get(string key); void Set(string key, string? value); }

public interface IHomeStore
{
    IReadOnlyList<Home> Homes(); IReadOnlyList<Floor> Floors(long homeId); IReadOnlyList<Room> Rooms(long homeId); IReadOnlyList<DeviceGroup> Groups(long homeId); IReadOnlyList<(long GroupId, long DeviceId)> GroupMembers();
    long Save(Home h); long Save(Floor f); long Save(Room r); long Save(DeviceGroup g, IEnumerable<long> deviceIds);
    void DeleteHome(long id); void DeleteFloor(long id); void DeleteRoom(long id); void DeleteGroup(long id);
}

public interface IDeviceStore
{
    IReadOnlyList<Device> All(); Device? Find(long id); long Save(Device d); void Delete(long id);
    void AddHistory(long deviceId, string kind, string? oldValue, string? newValue); IReadOnlyList<DeviceHistoryEntry> History(long deviceId, int limit = 200);
    IReadOnlyList<DeviceServicePort> Ports(long? deviceId = null); void SavePorts(long deviceId, IEnumerable<DeviceServicePort> ports);
}

public interface INetworkStore
{
    long Save(NetworkScan s); IReadOnlyList<NetworkScan> Scans(int limit = 50);
    IReadOnlyList<MonitorTarget> Targets(); long Save(MonitorTarget t); void DeleteTarget(long id);
    void AddMetrics(IEnumerable<NetworkMetric> metrics); IReadOnlyList<NetworkMetric> Metrics(long targetId, DateTime from, DateTime to);
    long SaveOutage(Outage o); IReadOnlyList<Outage> Outages(DateTime from, DateTime to); Outage? OpenOutage(TargetRole role);
    void AddSpeed(SpeedResult r); IReadOnlyList<SpeedResult> Speeds(DateTime from, DateTime to);
}

public interface IIntegrationStore { IReadOnlyList<IntegrationRecord> Integrations(); long Save(IntegrationRecord r); void DeleteIntegration(long id); IReadOnlyList<MqttDeviceDefinition> MqttDevices(long integrationId); long Save(MqttDeviceDefinition d); void DeleteMqttDevice(long id); }
public interface IAutomationStore { IReadOnlyList<AutomationRule> Rules(); long Save(AutomationRule r); void DeleteRule(long id); long AddRun(AutomationRun r); IReadOnlyList<AutomationRun> Runs(long? ruleId, DateTime from, int limit = 500); }
public interface ITaskStore { IReadOnlyList<ScheduledTask> Tasks(); long Save(ScheduledTask t); void DeleteTask(long id); }
public interface INotificationStore { long Add(Notification n); void Update(Notification n); IReadOnlyList<Notification> Notifications(int limit = 300); Notification? FindRecent(string dedupKey, DateTime since); void MarkRead(long? id); void ClearNotifications(); }
public interface IActivityStore { long Add(ActivityEvent e); IReadOnlyList<ActivityEvent> Activity(DateTime from, DateTime to, EventCategory? category = null, int limit = 1000); }
public interface ISecurityStore { void Add(SecurityEvent e); IReadOnlyList<SecurityEvent> SecurityEvents(DateTime from, DateTime to); void Resolve(string checkId); }
public interface ICameraStore { IReadOnlyList<CameraRecord> Cameras(); long Save(CameraRecord c); void DeleteCamera(long id); void Add(CameraEvent e); IReadOnlyList<CameraEvent> CameraEvents(long? cameraId, int limit = 200); long Save(CameraRecording r); IReadOnlyList<CameraRecording> Recordings(long? cameraId = null); void DeleteRecording(long id); }
public interface IReportStore { long Save(ReportRecord r); IReadOnlyList<ReportRecord> Reports(); void DeleteReport(long id); }

/// <summary>Akıllı cihaz kontrolünün diğer modüllere açılan yüzü.</summary>
public interface IDeviceControl
{
    EntityState? StateOf(long deviceId);
    Task<CommandResult> SendAsync(long deviceId, DeviceCommand command, string source, int chainDepth = 0, CancellationToken ct = default);
    Task<GroupCommandResult> SendGroupAsync(IEnumerable<long> deviceIds, DeviceCommand command, string source, int chainDepth = 0, CancellationToken ct = default);
}

public interface INotifier { void Notify(NotificationKind kind, Severity severity, string title, string message, string? dedupKey = null, long? deviceId = null, bool demo = false); }

public interface IClock { DateTime UtcNow { get; } DateTime Now { get; } }
public sealed class SystemClock : IClock { public DateTime UtcNow => DateTime.UtcNow; public DateTime Now => DateTime.Now; }

/// <summary>Son olaylar ve işlem geçmişi.</summary>
public sealed class ActivityLog(IActivityStore store, IEventBus bus, IClock clock)
{
    public void Add(EventCategory category, string title, string detail = "", Severity severity = Severity.Info, long? deviceId = null, bool demo = false)
    {
        var e = new ActivityEvent { At = clock.UtcNow, Category = category, Severity = severity, Title = title, Detail = detail, DeviceId = deviceId, IsDemo = demo };
        e.Id = store.Add(e);
        bus.Publish(new ActivityLogged(e));
    }
}
