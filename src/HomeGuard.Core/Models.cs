namespace HomeGuard.Core;

public sealed class Home { public long Id { get; set; } public string Name { get; set; } = ""; public string Icon { get; set; } = "House"; public DateTime CreatedAt { get; set; } public bool IsDemo { get; set; } }
public sealed class Floor { public long Id { get; set; } public long HomeId { get; set; } public string Name { get; set; } = ""; public int Level { get; set; } }
public sealed class Room { public long Id { get; set; } public long FloorId { get; set; } public string Name { get; set; } = ""; public string Icon { get; set; } = "Sofa"; public string Color { get; set; } = "#8EA2FF"; public int SortOrder { get; set; } }
public sealed class DeviceGroup { public long Id { get; set; } public long HomeId { get; set; } public string Name { get; set; } = ""; public string Icon { get; set; } = "Layers"; }

/// <summary>Kayıtlı cihaz: ağda bulunan bir cihaz ya da bir entegrasyonun sunduğu akıllı ev varlığı.</summary>
public sealed class Device
{
    public long Id { get; set; }
    public long HomeId { get; set; }
    public long? RoomId { get; set; }
    public string Name { get; set; } = "";
    public string? CustomName { get; set; }
    public DeviceKind Kind { get; set; }
    public bool KindIsGuess { get; set; }
    public string? Ip { get; set; }
    public string? Mac { get; set; }
    public string? Vendor { get; set; }
    public string? Hostname { get; set; }
    public string? Model { get; set; }
    /// <summary>Marka/modelin nereden öğrenildiği: "UPnP bildirimi", "MAC öneki (tahmin)" gibi.</summary>
    public string? ModelSource { get; set; }
    public string? DiscoverySources { get; set; }
    public DeviceStatus Status { get; set; }
    public DateTime FirstSeen { get; set; }
    public DateTime? LastSeen { get; set; }
    public string Tags { get; set; } = "";
    public string Notes { get; set; } = "";
    public bool Favorite { get; set; }
    /// <summary>Kullanıcı "tanıyorum" dedi mi? Tanınmayan cihaz zararlı demek değildir.</summary>
    public bool Known { get; set; }
    public bool Monitor { get; set; } = true;
    public bool IsDemo { get; set; }
    public long? IntegrationId { get; set; }
    public string? ExternalId { get; set; }
    public Capability Capabilities { get; set; }
    /// <summary>Aynı fiziksel cihazın ağ kaydı (entegrasyon MAC bildirdiyse). Sayımlarda çift görünmesini önler.</summary>
    public long? LinkedDeviceId { get; set; }
    public bool OfflineNotified { get; set; }

    public string DisplayName => string.IsNullOrWhiteSpace(CustomName) ? Name : CustomName!;
    public bool IsSmart => IntegrationId is not null;
    /// <summary>MAC yoksa ve entegrasyon kimliği yoksa cihaz yalnızca IP ile tanınıyordur; kimlik kesin değildir.</summary>
    public bool IdentityIsCertain => Mac is not null || IsSmart;
    public IEnumerable<string> TagList => Tags.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

public sealed class DeviceHistoryEntry { public long Id { get; set; } public long DeviceId { get; set; } public DateTime At { get; set; } public string Kind { get; set; } = ""; public string? OldValue { get; set; } public string? NewValue { get; set; } }
public sealed class DeviceServicePort { public long DeviceId { get; set; } public int Port { get; set; } public string Service { get; set; } = ""; public DateTime LastSeen { get; set; } }

public sealed class NetworkScan
{
    public long Id { get; set; } public DateTime StartedAt { get; set; } public DateTime? FinishedAt { get; set; } public string Range { get; set; } = "";
    public string InterfaceName { get; set; } = ""; public int HostsProbed { get; set; } public int DevicesFound { get; set; } public int NewDevices { get; set; }
    public string Methods { get; set; } = ""; public string Outcome { get; set; } = "";
}

public sealed class MonitorTarget
{
    public long Id { get; set; } public string Name { get; set; } = ""; public string Address { get; set; } = ""; public ProbeKind Probe { get; set; } public int Port { get; set; }
    public TargetRole Role { get; set; } public bool Enabled { get; set; } = true; public long? DeviceId { get; set; }
}

public sealed class NetworkMetric
{
    public long Id { get; set; } public long TargetId { get; set; } public DateTime At { get; set; } public bool Success { get; set; } public double? LatencyMs { get; set; } public double LossPercent { get; set; }
    /// <summary>Kaç ölçümün ortalaması olduğu (eski kayıtlar saatlik özetlenir).</summary>
    public int Samples { get; set; } = 1;
}
public sealed class Outage { public long Id { get; set; } public TargetRole Role { get; set; } public string Name { get; set; } = ""; public DateTime StartedAt { get; set; } public DateTime? EndedAt { get; set; } public TimeSpan Duration => (EndedAt ?? DateTime.UtcNow) - StartedAt; }
public sealed class SpeedResult { public long Id { get; set; } public DateTime At { get; set; } public double DownloadMbps { get; set; } public double UploadMbps { get; set; } public double LatencyMs { get; set; } public double JitterMs { get; set; } public string Server { get; set; } = ""; }

public sealed class IntegrationRecord
{
    public long Id { get; set; } public long HomeId { get; set; } public string Type { get; set; } = ""; public string Name { get; set; } = "";
    /// <summary>Gizli olmayan ayarlar (JSON). Parola ve belirteçler <see cref="ISecretVault"/> içindedir.</summary>
    public string ConfigJson { get; set; } = "{}";
    public bool Enabled { get; set; } = true; public DateTime CreatedAt { get; set; } public DateTime? LastConnectedAt { get; set; } public bool IsDemo { get; set; }
    public string SecretKey(string field) => $"integration:{Id}:{field}";
}

public sealed class AutomationRule
{
    public long Id { get; set; } public long HomeId { get; set; } public string Name { get; set; } = ""; public string DefinitionJson { get; set; } = "{}"; public bool Enabled { get; set; } = true;
    public int CooldownSeconds { get; set; } = 10; public bool RiskAccepted { get; set; } public DateTime CreatedAt { get; set; } public DateTime? LastRunAt { get; set; } public bool IsDemo { get; set; }
}
public sealed class AutomationRun { public long Id { get; set; } public long RuleId { get; set; } public string RuleName { get; set; } = ""; public DateTime At { get; set; } public string Trigger { get; set; } = ""; public string Outcome { get; set; } = ""; public bool Success { get; set; } public string Detail { get; set; } = ""; public int DurationMs { get; set; } }

public sealed class ScheduledTask
{
    public long Id { get; set; } public string Name { get; set; } = ""; public TaskKind Kind { get; set; } public Recurrence Recurrence { get; set; }
    /// <summary>Yerel saat, gece yarısından itibaren dakika.</summary>
    public int TimeOfDayMinutes { get; set; }
    /// <summary>Pazartesi=1 … Pazar=64 bit maskesi.</summary>
    public int Days { get; set; } = 127;
    public DateTime? OnceAt { get; set; } public int IntervalMinutes { get; set; } = 60; public string PayloadJson { get; set; } = "{}"; public bool Enabled { get; set; } = true;
    public bool RunWhenClosed { get; set; } public DateTime? LastRunAt { get; set; } public string? LastOutcome { get; set; } public DateTime? NextRunAt { get; set; }
}

public sealed class Notification { public long Id { get; set; } public DateTime At { get; set; } public NotificationKind Kind { get; set; } public Severity Severity { get; set; } public string Title { get; set; } = ""; public string Message { get; set; } = ""; public bool IsRead { get; set; } public string? DedupKey { get; set; } public int RepeatCount { get; set; } public long? DeviceId { get; set; } public bool IsDemo { get; set; } }
public sealed class ActivityEvent { public long Id { get; set; } public DateTime At { get; set; } public EventCategory Category { get; set; } public Severity Severity { get; set; } public string Title { get; set; } = ""; public string Detail { get; set; } = ""; public long? DeviceId { get; set; } public bool IsDemo { get; set; } }
public sealed class SecurityEvent { public long Id { get; set; } public DateTime At { get; set; } public string CheckId { get; set; } = ""; public Severity Severity { get; set; } public string Title { get; set; } = ""; public string Detail { get; set; } = ""; public bool Resolved { get; set; } }

public sealed class CameraRecord
{
    public long Id { get; set; } public long HomeId { get; set; } public long? RoomId { get; set; } public string Name { get; set; } = ""; public string GroupName { get; set; } = "";
    /// <summary>ONVIF aygıt servisi adresi; yalnızca RTSP ile eklenen kamerada boştur.</summary>
    public string? OnvifUrl { get; set; } public string? RtspUrl { get; set; } public string? Username { get; set; } public string? Manufacturer { get; set; } public string? Model { get; set; } public string? Firmware { get; set; }
    public string? ProfileToken { get; set; } public bool RecordAudio { get; set; } public int RetentionDays { get; set; } = 7; public bool AuthorizationConfirmed { get; set; } public LinkState Status { get; set; } public string? StatusDetail { get; set; }
    public string FeaturesJson { get; set; } = "{}"; public bool IsDemo { get; set; } public DateTime CreatedAt { get; set; }
    public string SecretKey => $"camera:{Id}:password";
}
public sealed class CameraEvent { public long Id { get; set; } public long CameraId { get; set; } public DateTime At { get; set; } public string Kind { get; set; } = ""; public string Detail { get; set; } = ""; }
public sealed class CameraRecording { public long Id { get; set; } public long CameraId { get; set; } public DateTime StartedAt { get; set; } public DateTime? EndedAt { get; set; } public string FilePath { get; set; } = ""; public long SizeBytes { get; set; } public bool HasAudio { get; set; } }

public sealed class MqttDeviceDefinition
{
    public long Id { get; set; } public long IntegrationId { get; set; } public string Name { get; set; } = ""; public DeviceKind Kind { get; set; } = DeviceKind.Switch;
    public string StateTopic { get; set; } = ""; public string CommandTopic { get; set; } = "";
    /// <summary>Boşsa durum mesajı düz metindir; doluysa JSON içindeki alan yolu ("state", "ENERGY.Power").</summary>
    public string StatePath { get; set; } = "";
    public string PayloadOn { get; set; } = "ON"; public string PayloadOff { get; set; } = "OFF";
    public string BrightnessPath { get; set; } = ""; public string BrightnessTemplate { get; set; } = ""; public int BrightnessMax { get; set; } = 255;
    public string Unit { get; set; } = "";
}
public sealed class ReportRecord { public long Id { get; set; } public DateTime CreatedAt { get; set; } public string Kind { get; set; } = ""; public string Title { get; set; } = ""; public DateTime From { get; set; } public DateTime To { get; set; } public string FilePath { get; set; } = ""; public string Format { get; set; } = ""; }
