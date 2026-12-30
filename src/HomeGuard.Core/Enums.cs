namespace HomeGuard.Core;

/// <summary>Cihaz türü. Ağ keşfinden gelen değerler tahmindir; <see cref="Device.KindIsGuess"/> bunu belirtir.</summary>
public enum DeviceKind
{
    Unknown, Router, AccessPoint, Computer, Server, Nas, Phone, Tablet, Printer, Tv, MediaPlayer, GameConsole, Camera,
    Light, Plug, Switch, Sensor, BinarySensor, Climate, Cover, Fan, Lock, Hub, IoT, Other
}

public enum DeviceStatus { Unknown, Online, Offline }

/// <summary>Keşif, izleme ve kontrol birbirinden ayrı yeteneklerdir; ekranda da ayrı gösterilir.</summary>
public enum SupportLevel { Discovered, Monitorable, Controllable, Partial, Disconnected, NotConfigured, Unsupported }

[Flags]
public enum Capability
{
    None = 0, OnOff = 1, Brightness = 2, Color = 4, ColorTemperature = 8, TargetTemperature = 16, Position = 32, OpenClose = 64,
    FanSpeed = 128, Lock = 256, MediaPlayback = 512, Volume = 1024, ReadValue = 2048, ReadBinary = 4096, Energy = 8192, Snapshot = 16384, Mode = 32768,
    Controls = OnOff | Brightness | Color | ColorTemperature | TargetTemperature | Position | OpenClose | FanSpeed | Lock | MediaPlayback | Volume | Mode
}

public enum CommandKind
{
    TurnOn, TurnOff, Toggle, SetBrightness, SetColor, SetColorTemperature, SetTemperature, SetMode, Open, Close, Stop, SetPosition,
    SetFanSpeed, Lock, Unlock, Play, Pause, SetVolume
}

/// <summary>"Gönderildi" ile "cihaz gerçekten değişti" aynı şey değildir.</summary>
public enum CommandOutcome { Confirmed, Unconfirmed, Failed }

public enum LinkState { NotConfigured, Disabled, Connecting, Connected, Disconnected, AuthenticationFailed, CertificateNotTrusted }

public enum Severity { Info, Warning, Critical }

public enum NotificationKind
{
    NewDevice, UnknownDevice, DeviceOffline, InternetOutage, HighLatency, SensorAlert, AutomationError, CameraProblem, RouterProblem,
    IntegrationProblem, Automation, System, Security
}

public enum EventCategory { Network, Device, SmartHome, Automation, Camera, Security, Integration, System }

public enum ProbeKind { Ping, Tcp, Dns, Http }
public enum TargetRole { Custom, Gateway, Internet, Dns, Device }

public enum TaskKind { NetworkScan, DeviceCommand, GroupCommand, RunAutomation, Backup, Report, SpeedTest }
public enum Recurrence { Once, Daily, Weekly, Interval }
