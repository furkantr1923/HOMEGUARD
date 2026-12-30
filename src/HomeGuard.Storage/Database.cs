using System.Data;
using System.Globalization;
using Dapper;
using HomeGuard.Core;
using Microsoft.Data.Sqlite;

namespace HomeGuard.Storage;

/// <summary>SQLite bağlantısı ve sürümlü şema geçişleri.</summary>
public sealed class Database
{
    static Database()
    {
        SqlMapper.RemoveTypeMap(typeof(DateTime)); SqlMapper.RemoveTypeMap(typeof(DateTime?));
        SqlMapper.AddTypeHandler(new UtcHandler());
    }
    public string FilePath { get; }
    private readonly string _connection;

    public Database(string filePath)
    {
        FilePath = filePath;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(filePath))!);
        _connection = new SqliteConnectionStringBuilder { DataSource = filePath, ForeignKeys = true, DefaultTimeout = 15 }.ToString();
        Migrate();
    }

    public SqliteConnection Open() { var c = new SqliteConnection(_connection); c.Open(); return c; }

    public int SchemaVersion { get { using var c = Open(); return c.ExecuteScalar<int>("PRAGMA user_version"); } }

    private void Migrate()
    {
        using var c = Open();
        c.Execute("PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL;");
        var version = c.ExecuteScalar<int>("PRAGMA user_version");
        if (version > Migrations.All.Count) throw new InvalidOperationException(L.T("Veritabanı daha yeni bir HomeGuard sürümüne ait. Uygulamayı güncelleyin."));
        for (var i = version; i < Migrations.All.Count; i++)
        {
            using var t = c.BeginTransaction();
            c.Execute(Migrations.All[i], transaction: t);
            c.Execute($"PRAGMA user_version={i + 1}", transaction: t);
            t.Commit();
        }
    }

    public string? CheckIntegrity() { using var c = Open(); var r = c.ExecuteScalar<string>("PRAGMA quick_check"); var fk = c.Query("PRAGMA foreign_key_check").Count(); return r == "ok" && fk == 0 ? null : r == "ok" ? $"foreign_key_check: {fk}" : r; }

    private sealed class UtcHandler : SqlMapper.TypeHandler<DateTime>
    {
        public override void SetValue(IDbDataParameter p, DateTime v) { p.DbType = DbType.String; p.Value = Text(v); }
        public override DateTime Parse(object v) => DateTime.Parse((string)v, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
    }
    public static string Text(DateTime v) => (v.Kind == DateTimeKind.Local ? v.ToUniversalTime() : v).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
}

public static class Migrations
{
    /// <summary>Yayınlanmış bir geçiş hiç değiştirilmez; yeni sürüm listenin sonuna eklenir.</summary>
    public static readonly IReadOnlyList<string> All =
    [
        """
        CREATE TABLE Homes(Id INTEGER PRIMARY KEY, Name TEXT NOT NULL CHECK(length(trim(Name))>0), Icon TEXT NOT NULL, CreatedAt TEXT NOT NULL, IsDemo INTEGER NOT NULL DEFAULT 0);
        CREATE TABLE Floors(Id INTEGER PRIMARY KEY, HomeId INTEGER NOT NULL REFERENCES Homes(Id) ON DELETE CASCADE, Name TEXT NOT NULL CHECK(length(trim(Name))>0), Level INTEGER NOT NULL DEFAULT 0);
        CREATE TABLE Rooms(Id INTEGER PRIMARY KEY, FloorId INTEGER NOT NULL REFERENCES Floors(Id) ON DELETE CASCADE, Name TEXT NOT NULL CHECK(length(trim(Name))>0), Icon TEXT NOT NULL, Color TEXT NOT NULL, SortOrder INTEGER NOT NULL DEFAULT 0);
        CREATE TABLE Integrations(Id INTEGER PRIMARY KEY, HomeId INTEGER NOT NULL REFERENCES Homes(Id) ON DELETE CASCADE, Type TEXT NOT NULL, Name TEXT NOT NULL, ConfigJson TEXT NOT NULL, Enabled INTEGER NOT NULL DEFAULT 1, CreatedAt TEXT NOT NULL, LastConnectedAt TEXT, IsDemo INTEGER NOT NULL DEFAULT 0);
        CREATE TABLE Devices(
          Id INTEGER PRIMARY KEY, HomeId INTEGER NOT NULL REFERENCES Homes(Id) ON DELETE CASCADE, RoomId INTEGER REFERENCES Rooms(Id) ON DELETE SET NULL,
          Name TEXT NOT NULL, CustomName TEXT, Kind INTEGER NOT NULL, KindIsGuess INTEGER NOT NULL DEFAULT 0, Ip TEXT, Mac TEXT, Vendor TEXT, Hostname TEXT, Model TEXT, ModelSource TEXT, DiscoverySources TEXT,
          Status INTEGER NOT NULL DEFAULT 0, FirstSeen TEXT NOT NULL, LastSeen TEXT, Tags TEXT NOT NULL DEFAULT '', Notes TEXT NOT NULL DEFAULT '', Favorite INTEGER NOT NULL DEFAULT 0, Known INTEGER NOT NULL DEFAULT 0, Monitor INTEGER NOT NULL DEFAULT 1, IsDemo INTEGER NOT NULL DEFAULT 0,
          IntegrationId INTEGER REFERENCES Integrations(Id) ON DELETE CASCADE, ExternalId TEXT, Capabilities INTEGER NOT NULL DEFAULT 0, LinkedDeviceId INTEGER REFERENCES Devices(Id) ON DELETE SET NULL, OfflineNotified INTEGER NOT NULL DEFAULT 0);
        CREATE UNIQUE INDEX UX_Devices_Mac ON Devices(HomeId, Mac) WHERE Mac IS NOT NULL AND IntegrationId IS NULL;
        CREATE UNIQUE INDEX UX_Devices_External ON Devices(IntegrationId, ExternalId) WHERE IntegrationId IS NOT NULL;
        CREATE INDEX IX_Devices_Ip ON Devices(HomeId, Ip);
        CREATE TABLE DeviceHistory(Id INTEGER PRIMARY KEY, DeviceId INTEGER NOT NULL REFERENCES Devices(Id) ON DELETE CASCADE, At TEXT NOT NULL, Kind TEXT NOT NULL, OldValue TEXT, NewValue TEXT);
        CREATE INDEX IX_DeviceHistory ON DeviceHistory(DeviceId, At);
        CREATE TABLE DevicePorts(DeviceId INTEGER NOT NULL REFERENCES Devices(Id) ON DELETE CASCADE, Port INTEGER NOT NULL, Service TEXT NOT NULL, LastSeen TEXT NOT NULL, PRIMARY KEY(DeviceId, Port));
        CREATE TABLE DeviceGroups(Id INTEGER PRIMARY KEY, HomeId INTEGER NOT NULL REFERENCES Homes(Id) ON DELETE CASCADE, Name TEXT NOT NULL CHECK(length(trim(Name))>0), Icon TEXT NOT NULL);
        CREATE TABLE DeviceGroupMembers(GroupId INTEGER NOT NULL REFERENCES DeviceGroups(Id) ON DELETE CASCADE, DeviceId INTEGER NOT NULL REFERENCES Devices(Id) ON DELETE CASCADE, PRIMARY KEY(GroupId, DeviceId));
        CREATE TABLE NetworkScans(Id INTEGER PRIMARY KEY, StartedAt TEXT NOT NULL, FinishedAt TEXT, Range TEXT NOT NULL, InterfaceName TEXT NOT NULL, HostsProbed INTEGER NOT NULL, DevicesFound INTEGER NOT NULL, NewDevices INTEGER NOT NULL, Methods TEXT NOT NULL, Outcome TEXT NOT NULL);
        CREATE TABLE MonitorTargets(Id INTEGER PRIMARY KEY, Name TEXT NOT NULL, Address TEXT NOT NULL, Probe INTEGER NOT NULL, Port INTEGER NOT NULL DEFAULT 0, Role INTEGER NOT NULL DEFAULT 0, Enabled INTEGER NOT NULL DEFAULT 1, DeviceId INTEGER REFERENCES Devices(Id) ON DELETE CASCADE);
        CREATE TABLE NetworkMetrics(Id INTEGER PRIMARY KEY, TargetId INTEGER NOT NULL REFERENCES MonitorTargets(Id) ON DELETE CASCADE, At TEXT NOT NULL, Success INTEGER NOT NULL, LatencyMs REAL, LossPercent REAL NOT NULL, Samples INTEGER NOT NULL DEFAULT 1);
        CREATE INDEX IX_NetworkMetrics ON NetworkMetrics(TargetId, At);
        CREATE TABLE Outages(Id INTEGER PRIMARY KEY, Role INTEGER NOT NULL, Name TEXT NOT NULL, StartedAt TEXT NOT NULL, EndedAt TEXT);
        CREATE TABLE SpeedResults(Id INTEGER PRIMARY KEY, At TEXT NOT NULL, DownloadMbps REAL NOT NULL, UploadMbps REAL NOT NULL, LatencyMs REAL NOT NULL, JitterMs REAL NOT NULL, Server TEXT NOT NULL);
        CREATE TABLE MqttDevices(Id INTEGER PRIMARY KEY, IntegrationId INTEGER NOT NULL REFERENCES Integrations(Id) ON DELETE CASCADE, Name TEXT NOT NULL, Kind INTEGER NOT NULL, StateTopic TEXT NOT NULL, CommandTopic TEXT NOT NULL, StatePath TEXT NOT NULL, PayloadOn TEXT NOT NULL, PayloadOff TEXT NOT NULL, BrightnessPath TEXT NOT NULL, BrightnessTemplate TEXT NOT NULL, BrightnessMax INTEGER NOT NULL, Unit TEXT NOT NULL);
        CREATE TABLE AutomationRules(Id INTEGER PRIMARY KEY, HomeId INTEGER NOT NULL REFERENCES Homes(Id) ON DELETE CASCADE, Name TEXT NOT NULL CHECK(length(trim(Name))>0), DefinitionJson TEXT NOT NULL, Enabled INTEGER NOT NULL, CooldownSeconds INTEGER NOT NULL, RiskAccepted INTEGER NOT NULL DEFAULT 0, CreatedAt TEXT NOT NULL, LastRunAt TEXT, IsDemo INTEGER NOT NULL DEFAULT 0);
        CREATE TABLE AutomationRuns(Id INTEGER PRIMARY KEY, RuleId INTEGER NOT NULL REFERENCES AutomationRules(Id) ON DELETE CASCADE, RuleName TEXT NOT NULL, At TEXT NOT NULL, "Trigger" TEXT NOT NULL, Outcome TEXT NOT NULL, Success INTEGER NOT NULL, Detail TEXT NOT NULL, DurationMs INTEGER NOT NULL);
        CREATE INDEX IX_AutomationRuns ON AutomationRuns(RuleId, At);
        CREATE TABLE ScheduledTasks(Id INTEGER PRIMARY KEY, Name TEXT NOT NULL, Kind INTEGER NOT NULL, Recurrence INTEGER NOT NULL, TimeOfDayMinutes INTEGER NOT NULL, Days INTEGER NOT NULL, OnceAt TEXT, IntervalMinutes INTEGER NOT NULL, PayloadJson TEXT NOT NULL, Enabled INTEGER NOT NULL, RunWhenClosed INTEGER NOT NULL, LastRunAt TEXT, LastOutcome TEXT, NextRunAt TEXT);
        CREATE TABLE Notifications(Id INTEGER PRIMARY KEY, At TEXT NOT NULL, Kind INTEGER NOT NULL, Severity INTEGER NOT NULL, Title TEXT NOT NULL, Message TEXT NOT NULL, IsRead INTEGER NOT NULL, DedupKey TEXT, RepeatCount INTEGER NOT NULL DEFAULT 0, DeviceId INTEGER REFERENCES Devices(Id) ON DELETE SET NULL, IsDemo INTEGER NOT NULL DEFAULT 0);
        CREATE INDEX IX_Notifications ON Notifications(At);
        CREATE TABLE ActivityEvents(Id INTEGER PRIMARY KEY, At TEXT NOT NULL, Category INTEGER NOT NULL, Severity INTEGER NOT NULL, Title TEXT NOT NULL, Detail TEXT NOT NULL, DeviceId INTEGER REFERENCES Devices(Id) ON DELETE SET NULL, IsDemo INTEGER NOT NULL DEFAULT 0);
        CREATE INDEX IX_ActivityEvents ON ActivityEvents(At);
        CREATE TABLE SecurityEvents(Id INTEGER PRIMARY KEY, At TEXT NOT NULL, CheckId TEXT NOT NULL, Severity INTEGER NOT NULL, Title TEXT NOT NULL, Detail TEXT NOT NULL, Resolved INTEGER NOT NULL DEFAULT 0);
        CREATE TABLE Cameras(Id INTEGER PRIMARY KEY, HomeId INTEGER NOT NULL REFERENCES Homes(Id) ON DELETE CASCADE, RoomId INTEGER REFERENCES Rooms(Id) ON DELETE SET NULL, Name TEXT NOT NULL, GroupName TEXT NOT NULL DEFAULT '', OnvifUrl TEXT, RtspUrl TEXT, Username TEXT, Manufacturer TEXT, Model TEXT, Firmware TEXT, ProfileToken TEXT, RecordAudio INTEGER NOT NULL DEFAULT 0, RetentionDays INTEGER NOT NULL DEFAULT 7, AuthorizationConfirmed INTEGER NOT NULL DEFAULT 0, Status INTEGER NOT NULL DEFAULT 0, StatusDetail TEXT, FeaturesJson TEXT NOT NULL DEFAULT '{}', IsDemo INTEGER NOT NULL DEFAULT 0, CreatedAt TEXT NOT NULL);
        CREATE TABLE CameraEvents(Id INTEGER PRIMARY KEY, CameraId INTEGER NOT NULL REFERENCES Cameras(Id) ON DELETE CASCADE, At TEXT NOT NULL, Kind TEXT NOT NULL, Detail TEXT NOT NULL);
        CREATE TABLE CameraRecordings(Id INTEGER PRIMARY KEY, CameraId INTEGER NOT NULL REFERENCES Cameras(Id) ON DELETE CASCADE, StartedAt TEXT NOT NULL, EndedAt TEXT, FilePath TEXT NOT NULL, SizeBytes INTEGER NOT NULL DEFAULT 0, HasAudio INTEGER NOT NULL DEFAULT 0);
        CREATE TABLE Reports(Id INTEGER PRIMARY KEY, CreatedAt TEXT NOT NULL, Kind TEXT NOT NULL, Title TEXT NOT NULL, "From" TEXT NOT NULL, "To" TEXT NOT NULL, FilePath TEXT NOT NULL, Format TEXT NOT NULL);
        CREATE TABLE Settings(Key TEXT PRIMARY KEY, Value TEXT);
        CREATE TABLE Secrets(Key TEXT PRIMARY KEY, Cipher BLOB NOT NULL);
        """,
        """
        CREATE INDEX IX_SecurityEvents ON SecurityEvents(At);
        CREATE INDEX IX_CameraEvents ON CameraEvents(CameraId, At);
        CREATE INDEX IX_Outages ON Outages(StartedAt);
        """
    ];
}
