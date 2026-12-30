using System.Collections.Concurrent;
using System.Reflection;
using Dapper;
using HomeGuard.Core;

namespace HomeGuard.Storage;

/// <summary>Bütün depo sözleşmelerinin SQLite uygulaması.</summary>
public sealed class Store(Database db) : ISettingsStore, IHomeStore, IDeviceStore, INetworkStore, IIntegrationStore, IAutomationStore, ITaskStore, INotificationStore, IActivityStore, ISecurityStore, ICameraStore, IReportStore
{
    public Database Db => db;

    // ---- small generic layer: every entity maps 1:1 to its table ----
    private static readonly ConcurrentDictionary<Type, (string Insert, string Update)> Sql = new();
    private static (string Insert, string Update) For(Type t, string table) => Sql.GetOrAdd(t, _ =>
    {
        var names = t.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanWrite && p.Name != "Id").Select(p => p.Name).ToList();
        return ($"INSERT INTO {table}({string.Join(",", names.Select(n => $"\"{n}\""))}) VALUES({string.Join(",", names.Select(n => "@" + n))}); SELECT last_insert_rowid();", $"UPDATE {table} SET {string.Join(",", names.Select(n => $"\"{n}\"=@{n}"))} WHERE Id=@Id");
    });
    private long Upsert<T>(T item, string table, long id, Action<long> setId) where T : class
    {
        using var c = db.Open();
        var sql = For(typeof(T), table);
        if (id == 0) { id = c.ExecuteScalar<long>(sql.Insert, item); setId(id); }
        else c.Execute(sql.Update, item);
        return id;
    }
    private List<T> Q<T>(string sql, object? args = null) { using var c = db.Open(); return c.Query<T>(sql, args).AsList(); }
    private int X(string sql, object? args = null) { using var c = db.Open(); return c.Execute(sql, args); }

    // settings
    public string? Get(string key) => Q<string>("SELECT Value FROM Settings WHERE Key=@key", new { key }).FirstOrDefault();
    public void Set(string key, string? value) => X("INSERT INTO Settings(Key,Value) VALUES(@key,@value) ON CONFLICT(Key) DO UPDATE SET Value=@value", new { key, value });

    // homes
    public IReadOnlyList<Home> Homes() => Q<Home>("SELECT * FROM Homes ORDER BY IsDemo, Name");
    public IReadOnlyList<Floor> Floors(long homeId) => Q<Floor>("SELECT * FROM Floors WHERE HomeId=@homeId ORDER BY Level DESC, Id", new { homeId });
    public IReadOnlyList<Room> Rooms(long homeId) => Q<Room>("SELECT r.* FROM Rooms r JOIN Floors f ON f.Id=r.FloorId WHERE f.HomeId=@homeId ORDER BY f.Level DESC, r.SortOrder, r.Id", new { homeId });
    public IReadOnlyList<DeviceGroup> Groups(long homeId) => Q<DeviceGroup>("SELECT * FROM DeviceGroups WHERE HomeId=@homeId ORDER BY Name", new { homeId });
    public IReadOnlyList<(long GroupId, long DeviceId)> GroupMembers() => Q<(long, long)>("SELECT GroupId, DeviceId FROM DeviceGroupMembers");
    public long Save(Home h) => Upsert(h, "Homes", h.Id, i => h.Id = i);
    public long Save(Floor f) => Upsert(f, "Floors", f.Id, i => f.Id = i);
    public long Save(Room r) => Upsert(r, "Rooms", r.Id, i => r.Id = i);
    public long Save(DeviceGroup g, IEnumerable<long> deviceIds)
    {
        Upsert(g, "DeviceGroups", g.Id, i => g.Id = i);
        using var c = db.Open(); using var t = c.BeginTransaction();
        c.Execute("DELETE FROM DeviceGroupMembers WHERE GroupId=@Id", g, t);
        c.Execute("INSERT INTO DeviceGroupMembers VALUES(@g,@d)", deviceIds.Distinct().Select(d => new { g = g.Id, d }), t);
        t.Commit();
        return g.Id;
    }
    public void DeleteHome(long id) => X("DELETE FROM Homes WHERE Id=@id", new { id });
    public void DeleteFloor(long id) => X("DELETE FROM Floors WHERE Id=@id", new { id });
    public void DeleteRoom(long id) => X("DELETE FROM Rooms WHERE Id=@id", new { id });
    public void DeleteGroup(long id) => X("DELETE FROM DeviceGroups WHERE Id=@id", new { id });

    // devices
    public IReadOnlyList<Device> All() => Q<Device>("SELECT * FROM Devices ORDER BY Id");
    public Device? Find(long id) => Q<Device>("SELECT * FROM Devices WHERE Id=@id", new { id }).FirstOrDefault();
    public long Save(Device d) => Upsert(d, "Devices", d.Id, i => d.Id = i);
    public void Delete(long id) => X("DELETE FROM Devices WHERE Id=@id", new { id });
    public void AddHistory(long deviceId, string kind, string? oldValue, string? newValue) => X("INSERT INTO DeviceHistory(DeviceId,At,Kind,OldValue,NewValue) VALUES(@deviceId,@at,@kind,@oldValue,@newValue)", new { deviceId, at = DateTime.UtcNow, kind, oldValue, newValue });
    public IReadOnlyList<DeviceHistoryEntry> History(long deviceId, int limit = 200) => Q<DeviceHistoryEntry>("SELECT * FROM DeviceHistory WHERE DeviceId=@deviceId ORDER BY At DESC, Id DESC LIMIT @limit", new { deviceId, limit });
    public IReadOnlyList<DeviceServicePort> Ports(long? deviceId = null) => Q<DeviceServicePort>("SELECT * FROM DevicePorts WHERE @deviceId IS NULL OR DeviceId=@deviceId ORDER BY DeviceId, Port", new { deviceId });
    public void SavePorts(long deviceId, IEnumerable<DeviceServicePort> ports)
    {
        using var c = db.Open(); using var t = c.BeginTransaction();
        c.Execute("DELETE FROM DevicePorts WHERE DeviceId=@deviceId", new { deviceId }, t);
        c.Execute("INSERT INTO DevicePorts(DeviceId,Port,Service,LastSeen) VALUES(@DeviceId,@Port,@Service,@LastSeen)", ports, t);
        t.Commit();
    }

    // network
    public long Save(NetworkScan s) => Upsert(s, "NetworkScans", s.Id, i => s.Id = i);
    public IReadOnlyList<NetworkScan> Scans(int limit = 50) => Q<NetworkScan>("SELECT * FROM NetworkScans ORDER BY StartedAt DESC LIMIT @limit", new { limit });
    public IReadOnlyList<MonitorTarget> Targets() => Q<MonitorTarget>("SELECT * FROM MonitorTargets ORDER BY CASE Role WHEN 1 THEN 0 WHEN 2 THEN 1 WHEN 3 THEN 2 ELSE 3 END, Name");
    public long Save(MonitorTarget t) => Upsert(t, "MonitorTargets", t.Id, i => t.Id = i);
    public void DeleteTarget(long id) => X("DELETE FROM MonitorTargets WHERE Id=@id", new { id });
    public void AddMetrics(IEnumerable<NetworkMetric> metrics)
    {
        using var c = db.Open(); using var t = c.BeginTransaction();
        c.Execute("INSERT INTO NetworkMetrics(TargetId,At,Success,LatencyMs,LossPercent,Samples) VALUES(@TargetId,@At,@Success,@LatencyMs,@LossPercent,@Samples)", metrics, t);
        t.Commit();
    }
    public IReadOnlyList<NetworkMetric> Metrics(long targetId, DateTime from, DateTime to) => Q<NetworkMetric>("SELECT * FROM NetworkMetrics WHERE TargetId=@targetId AND At BETWEEN @from AND @to ORDER BY At", new { targetId, from, to });
    public long SaveOutage(Outage o) { using var c = db.Open(); if (o.Id == 0) return o.Id = c.ExecuteScalar<long>("INSERT INTO Outages(Role,Name,StartedAt,EndedAt) VALUES(@Role,@Name,@StartedAt,@EndedAt); SELECT last_insert_rowid()", o); c.Execute("UPDATE Outages SET EndedAt=@EndedAt WHERE Id=@Id", o); return o.Id; }
    public IReadOnlyList<Outage> Outages(DateTime from, DateTime to) => Q<Outage>("SELECT * FROM Outages WHERE StartedAt<=@to AND (EndedAt IS NULL OR EndedAt>=@from) ORDER BY StartedAt DESC", new { from, to });
    public Outage? OpenOutage(TargetRole role) => Q<Outage>("SELECT * FROM Outages WHERE EndedAt IS NULL AND Role=@role ORDER BY Id DESC LIMIT 1", new { role }).FirstOrDefault();
    public void AddSpeed(SpeedResult r) => Upsert(r, "SpeedResults", 0, i => r.Id = i);
    public IReadOnlyList<SpeedResult> Speeds(DateTime from, DateTime to) => Q<SpeedResult>("SELECT * FROM SpeedResults WHERE At BETWEEN @from AND @to ORDER BY At DESC", new { from, to });

    // integrations
    public IReadOnlyList<IntegrationRecord> Integrations() => Q<IntegrationRecord>("SELECT * FROM Integrations ORDER BY Name");
    public long Save(IntegrationRecord r) => Upsert(r, "Integrations", r.Id, i => r.Id = i);
    public void DeleteIntegration(long id) => X("DELETE FROM Integrations WHERE Id=@id", new { id });
    public IReadOnlyList<MqttDeviceDefinition> MqttDevices(long integrationId) => Q<MqttDeviceDefinition>("SELECT * FROM MqttDevices WHERE IntegrationId=@integrationId ORDER BY Name", new { integrationId });
    public long Save(MqttDeviceDefinition d) => Upsert(d, "MqttDevices", d.Id, i => d.Id = i);
    public void DeleteMqttDevice(long id) => X("DELETE FROM MqttDevices WHERE Id=@id", new { id });

    // automation & tasks
    public IReadOnlyList<AutomationRule> Rules() => Q<AutomationRule>("SELECT * FROM AutomationRules ORDER BY Name");
    public long Save(AutomationRule r) => Upsert(r, "AutomationRules", r.Id, i => r.Id = i);
    public void DeleteRule(long id) => X("DELETE FROM AutomationRules WHERE Id=@id", new { id });
    public long AddRun(AutomationRun r) => Upsert(r, "AutomationRuns", 0, i => r.Id = i);
    public IReadOnlyList<AutomationRun> Runs(long? ruleId, DateTime from, int limit = 500) => Q<AutomationRun>("SELECT * FROM AutomationRuns WHERE (@ruleId IS NULL OR RuleId=@ruleId) AND At>=@from ORDER BY At DESC, Id DESC LIMIT @limit", new { ruleId, from, limit });
    public IReadOnlyList<ScheduledTask> Tasks() => Q<ScheduledTask>("SELECT * FROM ScheduledTasks ORDER BY Name");
    public long Save(ScheduledTask t) => Upsert(t, "ScheduledTasks", t.Id, i => t.Id = i);
    public void DeleteTask(long id) => X("DELETE FROM ScheduledTasks WHERE Id=@id", new { id });

    // notifications, activity, security
    public long Add(Notification n) => Upsert(n, "Notifications", 0, i => n.Id = i);
    public void Update(Notification n) => Upsert(n, "Notifications", n.Id, _ => { });
    public IReadOnlyList<Notification> Notifications(int limit = 300) => Q<Notification>("SELECT * FROM Notifications ORDER BY At DESC, Id DESC LIMIT @limit", new { limit });
    public Notification? FindRecent(string dedupKey, DateTime since) => Q<Notification>("SELECT * FROM Notifications WHERE DedupKey=@dedupKey AND At>=@since ORDER BY At DESC LIMIT 1", new { dedupKey, since }).FirstOrDefault();
    public void MarkRead(long? id) => X("UPDATE Notifications SET IsRead=1 WHERE @id IS NULL OR Id=@id", new { id });
    public void ClearNotifications() => X("DELETE FROM Notifications");
    public long Add(ActivityEvent e) => Upsert(e, "ActivityEvents", 0, i => e.Id = i);
    public IReadOnlyList<ActivityEvent> Activity(DateTime from, DateTime to, EventCategory? category = null, int limit = 1000) => Q<ActivityEvent>("SELECT * FROM ActivityEvents WHERE At BETWEEN @from AND @to AND (@category IS NULL OR Category=@category) ORDER BY At DESC, Id DESC LIMIT @limit", new { from, to, category = (int?)category, limit });
    public void Add(SecurityEvent e) => Upsert(e, "SecurityEvents", 0, i => e.Id = i);
    public IReadOnlyList<SecurityEvent> SecurityEvents(DateTime from, DateTime to) => Q<SecurityEvent>("SELECT * FROM SecurityEvents WHERE At BETWEEN @from AND @to ORDER BY At DESC", new { from, to });
    public void Resolve(string checkId) => X("UPDATE SecurityEvents SET Resolved=1 WHERE CheckId=@checkId AND Resolved=0", new { checkId });

    // cameras & reports
    public IReadOnlyList<CameraRecord> Cameras() => Q<CameraRecord>("SELECT * FROM Cameras ORDER BY GroupName, Name");
    public long Save(CameraRecord c) => Upsert(c, "Cameras", c.Id, i => c.Id = i);
    public void DeleteCamera(long id) => X("DELETE FROM Cameras WHERE Id=@id", new { id });
    public void Add(CameraEvent e) => Upsert(e, "CameraEvents", 0, i => e.Id = i);
    public IReadOnlyList<CameraEvent> CameraEvents(long? cameraId, int limit = 200) => Q<CameraEvent>("SELECT * FROM CameraEvents WHERE @cameraId IS NULL OR CameraId=@cameraId ORDER BY At DESC, Id DESC LIMIT @limit", new { cameraId, limit });
    public long Save(CameraRecording r) => Upsert(r, "CameraRecordings", r.Id, i => r.Id = i);
    public IReadOnlyList<CameraRecording> Recordings(long? cameraId = null) => Q<CameraRecording>("SELECT * FROM CameraRecordings WHERE @cameraId IS NULL OR CameraId=@cameraId ORDER BY StartedAt DESC", new { cameraId });
    public void DeleteRecording(long id) => X("DELETE FROM CameraRecordings WHERE Id=@id", new { id });
    public long Save(ReportRecord r) => Upsert(r, "Reports", r.Id, i => r.Id = i);
    public IReadOnlyList<ReportRecord> Reports() => Q<ReportRecord>("SELECT * FROM Reports ORDER BY CreatedAt DESC");
    public void DeleteReport(long id) => X("DELETE FROM Reports WHERE Id=@id", new { id });
}

/// <summary>Büyümeyi sınırlar: ham ölçümler saatlik özetlere indirilir, eski kayıtlar silinir.</summary>
public sealed class Retention(Database db)
{
    public (int Summarised, int Deleted) Run(AppSettings s, DateTime utcNow)
    {
        using var c = db.Open(); using var t = c.BeginTransaction();
        var raw = Database.Text(new DateTime(utcNow.AddDays(-s.RawMetricDays).Date.Ticks, DateTimeKind.Utc)); // whole hours only, so an hour is never summarised twice
        var summarised = c.Execute("""
            CREATE TEMP TABLE Hourly AS SELECT TargetId, substr(At,1,13)||':00:00.000Z' At, MAX(Success) Success, SUM(LatencyMs*Samples)/NULLIF(SUM(CASE WHEN LatencyMs IS NULL THEN 0 ELSE Samples END),0) LatencyMs, SUM(LossPercent*Samples)/SUM(Samples) LossPercent, SUM(Samples) Samples
              FROM NetworkMetrics WHERE At<@raw GROUP BY TargetId, substr(At,1,13);
            DELETE FROM NetworkMetrics WHERE At<@raw;
            INSERT INTO NetworkMetrics(TargetId,At,Success,LatencyMs,LossPercent,Samples) SELECT TargetId,At,Success,LatencyMs,LossPercent,Samples FROM Hourly;
            DROP TABLE Hourly;
            """, new { raw }, t);
        var old = new { summary = utcNow.AddDays(-s.SummaryMetricDays), history = utcNow.AddDays(-s.HistoryDays) };
        var deleted = c.Execute("""
            DELETE FROM NetworkMetrics WHERE At<@summary; DELETE FROM SpeedResults WHERE At<@summary; DELETE FROM Outages WHERE EndedAt IS NOT NULL AND EndedAt<@summary;
            DELETE FROM DeviceHistory WHERE At<@history; DELETE FROM NetworkScans WHERE StartedAt<@history; DELETE FROM AutomationRuns WHERE At<@history;
            DELETE FROM Notifications WHERE At<@history; DELETE FROM ActivityEvents WHERE At<@history; DELETE FROM SecurityEvents WHERE At<@history; DELETE FROM CameraEvents WHERE At<@history;
            """, old, t);
        t.Commit();
        c.Execute("PRAGMA optimize; PRAGMA wal_checkpoint(TRUNCATE);");
        return (summarised, deleted);
    }
}
