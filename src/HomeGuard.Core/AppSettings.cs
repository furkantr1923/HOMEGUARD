using System.Text.Json;

namespace HomeGuard.Core;

public sealed class SmtpSettings { public bool Enabled { get; set; } public string Host { get; set; } = ""; public int Port { get; set; } = 587; public string Username { get; set; } = ""; public string From { get; set; } = ""; public string To { get; set; } = ""; public const string SecretKey = "smtp:password"; }
public sealed class NotificationPreference { public bool Enabled { get; set; } = true; public bool Toast { get; set; } = true; public bool Email { get; set; } }
/// <summary>Kullanıcının açıkça "bu ağ benim / yönetme yetkim var" dediği yerel ağ.</summary>
public sealed class ApprovedNetwork { public string Range { get; set; } = ""; public string? GatewayMac { get; set; } public DateTime At { get; set; } }

public sealed class AppSettings
{
    public string Theme { get; set; } = "dark";
    public string Language { get; set; } = "tr";
    public long ActiveHomeId { get; set; }
    public bool FirstRunDone { get; set; }
    public bool StartWithWindows { get; set; }
    public bool CloseToTray { get; set; } = true;
    public bool Telemetry => false; // HomeGuard collects none; shown in Settings as a fact, not a switch
    public bool SpeedTestConsent { get; set; }
    public List<ApprovedNetwork> ApprovedNetworks { get; set; } = [];
    public bool AutoScan { get; set; }
    public int AutoScanMinutes { get; set; } = 30;
    public int ScanConcurrency { get; set; } = 12;
    public bool ScanPorts { get; set; } = true;
    public int MonitorSeconds { get; set; } = 30;
    public int HighLatencyMs { get; set; } = 150;
    public int OfflineAfterMinutes { get; set; } = 60;
    public int DevicePollSeconds { get; set; } = 60;
    public int StatePollSeconds { get; set; } = 20;
    public int RawMetricDays { get; set; } = 7;
    public int SummaryMetricDays { get; set; } = 365;
    public int HistoryDays { get; set; } = 180;
    public bool AutoBackup { get; set; } = true;
    public int BackupKeep { get; set; } = 10;
    public DateTime? LastBackupAt { get; set; }
    public List<string> DashboardWidgets { get; set; } = [];
    public Dictionary<NotificationKind, NotificationPreference> Notifications { get; set; } = [];
    public bool QuietHours { get; set; }
    public int QuietFrom { get; set; } = 23 * 60;
    public int QuietTo { get; set; } = 7 * 60;
    public SmtpSettings Smtp { get; set; } = new();
    public string? RouterType { get; set; }
    public string? RouterUser { get; set; }
    public string? RouterUrl { get; set; }
    public string? RouterFingerprint { get; set; }
    public const string RouterSecret = "router:password";
    public NotificationPreference For(NotificationKind k) => Notifications.TryGetValue(k, out var p) ? p : Notifications[k] = new();
}

public sealed class SettingsService(ISettingsStore store)
{
    private const string Key = "app";
    public static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };
    public AppSettings Current { get; private set; } = Load(store);
    public event Action? Changed;
    private static AppSettings Load(ISettingsStore store)
    {
        try { return store.Get(Key) is { } s ? JsonSerializer.Deserialize<AppSettings>(s, Json) ?? new() : new(); }
        catch (JsonException) { return new(); }
    }
    public void Save() { store.Set(Key, JsonSerializer.Serialize(Current, Json)); Changed?.Invoke(); }
    public void Reload() { Current = Load(store); Changed?.Invoke(); }
}

public static class AppInfo
{
    public const string Name = "HomeGuard";
    public static string Version => typeof(AppInfo).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "1.0.0";
}
