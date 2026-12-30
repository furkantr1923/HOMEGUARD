using System.Globalization;

namespace HomeGuard.Core;

/// <summary>Bir akıllı cihazın en son bildirilen gerçek durumu. Bilinmeyen alanlar boştur; hiçbir değer varsayılmaz.</summary>
public sealed record EntityState
{
    public bool Available { get; init; } = true;
    public bool? On { get; init; }
    public double? Brightness { get; init; }
    public string? Color { get; init; }
    public double? ColorTemperature { get; init; }
    public double? Value { get; init; }
    public string? Unit { get; init; }
    public double? TargetTemperature { get; init; }
    public double? CurrentTemperature { get; init; }
    public double? Humidity { get; init; }
    public double? Position { get; init; }
    public double? FanSpeed { get; init; }
    public double? Volume { get; init; }
    public double? PowerWatts { get; init; }
    public double? EnergyKwh { get; init; }
    public double? Battery { get; init; }
    public string? Mode { get; init; }
    public string Raw { get; init; } = "";
    public DateTime At { get; init; } = DateTime.UtcNow;

    public static EntityState Unavailable(string why = "") => new() { Available = false, Raw = why };

    /// <summary>Otomasyon koşullarında kullanılan alan adları.</summary>
    public object? Field(string name) => name switch
    {
        "on" => On, "value" => Value, "brightness" => Brightness, "temperature" => CurrentTemperature ?? Value, "target" => TargetTemperature, "humidity" => Humidity,
        "position" => Position, "power" => PowerWatts, "energy" => EnergyKwh, "battery" => Battery, "mode" => Mode, "available" => Available, _ => Raw
    };

    /// <summary>Kullanıcıya görünen bir fark var mı? Zaman damgası sayılmaz.</summary>
    public bool SameAs(EntityState? other) => other is not null && this with { At = default } == other with { At = default };
}

public sealed record DeviceCommand(CommandKind Kind, double? Number = null, string? Text = null)
{
    public override string ToString() => Kind switch
    {
        CommandKind.TurnOn => L.T("Aç"), CommandKind.TurnOff => L.T("Kapat"), CommandKind.Toggle => L.T("Değiştir"), CommandKind.SetBrightness => L.T("Parlaklık %{0}", N), CommandKind.SetColor => L.T("Renk {0}", Text ?? ""),
        CommandKind.SetColorTemperature => L.T("Renk sıcaklığı {0} K", N), CommandKind.SetTemperature => L.T("Hedef {0} °C", N), CommandKind.SetMode => L.T("Mod: {0}", Text ?? ""), CommandKind.Open => L.T("Perdeyi/kapıyı aç"), CommandKind.Close => L.T("Perdeyi/kapıyı kapat"),
        CommandKind.Stop => L.T("Durdur"), CommandKind.SetPosition => L.T("Konum %{0}", N), CommandKind.SetFanSpeed => L.T("Fan hızı %{0}", N), CommandKind.Lock => L.T("Kilitle"), CommandKind.Unlock => L.T("Kilidi aç"),
        CommandKind.Play => L.T("Oynat"), CommandKind.Pause => L.T("Duraklat"), CommandKind.SetVolume => L.T("Ses %{0}", N), _ => Kind.ToString()
    };
    private string N => (Number ?? 0).ToString("0.#", CultureInfo.CurrentCulture);

    public Capability Requires => Kind switch
    {
        CommandKind.TurnOn or CommandKind.TurnOff or CommandKind.Toggle => Capability.OnOff, CommandKind.SetBrightness => Capability.Brightness, CommandKind.SetColor => Capability.Color,
        CommandKind.SetColorTemperature => Capability.ColorTemperature, CommandKind.SetTemperature => Capability.TargetTemperature, CommandKind.SetMode => Capability.Mode, CommandKind.Open or CommandKind.Close or CommandKind.Stop => Capability.OpenClose,
        CommandKind.SetPosition => Capability.Position, CommandKind.SetFanSpeed => Capability.FanSpeed, CommandKind.Lock or CommandKind.Unlock => Capability.Lock, CommandKind.Play or CommandKind.Pause => Capability.MediaPlayback, _ => Capability.Volume
    };

    /// <summary>Fiziksel güvenliği ya da ısıtmayı etkileyen komutlar otomasyonda açık onay ister.</summary>
    public bool IsRisky(DeviceKind kind) => Kind is CommandKind.Unlock || kind is DeviceKind.Lock || kind is DeviceKind.Climate || (kind is DeviceKind.Cover && Kind is CommandKind.Open or CommandKind.SetPosition);

    /// <summary>Bildirilen durum bu komutun sonucuyla uyuşuyor mu? null: durumdan anlaşılamaz.</summary>
    public bool? IsReflectedIn(EntityState s, EntityState? before)
    {
        static bool Near(double? a, double? b, double tol) => a is { } x && b is { } y && Math.Abs(x - y) <= tol;
        return Kind switch
        {
            CommandKind.TurnOn => s.On is null ? null : s.On == true, CommandKind.TurnOff => s.On is null ? null : s.On == false,
            CommandKind.Toggle => s.On is null || before?.On is null ? null : s.On != before.On,
            CommandKind.SetBrightness => s.Brightness is null ? null : Near(s.Brightness, Number, 2), CommandKind.SetColor => s.Color is null || Text is null ? null : Colors.Near(s.Color, Text),
            CommandKind.SetColorTemperature => s.ColorTemperature is null ? null : Near(s.ColorTemperature, Number, 120), CommandKind.SetTemperature => s.TargetTemperature is null ? null : Near(s.TargetTemperature, Number, .3),
            CommandKind.SetMode => s.Mode is null ? null : string.Equals(s.Mode, Text, StringComparison.OrdinalIgnoreCase),
            CommandKind.Open => s.Position is { } p ? p > 0 : s.On, CommandKind.Close => s.Position is { } q ? q <= 1 : s.On is { } o ? !o : null, CommandKind.SetPosition => s.Position is null ? null : Near(s.Position, Number, 3),
            CommandKind.SetFanSpeed => s.FanSpeed is null ? null : Near(s.FanSpeed, Number, 5), CommandKind.Lock => s.On is null ? null : s.On == true, CommandKind.Unlock => s.On is null ? null : s.On == false,
            CommandKind.Play => s.Mode is null ? null : s.Mode == "playing", CommandKind.Pause => s.Mode is null ? null : s.Mode != "playing", CommandKind.SetVolume => s.Volume is null ? null : Near(s.Volume, Number, 2), _ => null
        };
    }
}

public sealed record CommandResult(CommandOutcome Outcome, string Message, EntityState? State = null) { public bool Ok => Outcome == CommandOutcome.Confirmed; }
public sealed record GroupCommandResult(IReadOnlyList<(Device Device, CommandResult Result)> Items)
{
    public int Confirmed => Items.Count(i => i.Result.Outcome == CommandOutcome.Confirmed);
    public int Unconfirmed => Items.Count(i => i.Result.Outcome == CommandOutcome.Unconfirmed);
    public int Failed => Items.Count(i => i.Result.Outcome == CommandOutcome.Failed);
    public string Summary => L.T("{0} onaylandı, {1} yanıt vermedi, {2} başarısız", Confirmed, Unconfirmed, Failed);
}

/// <summary>Bir entegrasyonun bildirdiği varlık.</summary>
public sealed record RemoteEntity(string ExternalId, string Name, DeviceKind Kind, Capability Capabilities, EntityState State)
{
    public string? Area { get; init; }
    public string? Mac { get; init; }
    public string? Ip { get; init; }
    public string? Model { get; init; }
    public string? Vendor { get; init; }
    /// <summary>İlk eklemede önerilen seçim (HA'daki yüzlerce tanılama sensörü önerilmez).</summary>
    public bool Suggested { get; init; } = true;
}

/// <summary>Akıllı ev entegrasyonu: her marka/protokol bu sözleşmenin ayrı bir uygulamasıdır.</summary>
public interface ISmartIntegration : IAsyncDisposable
{
    IntegrationRecord Record { get; }
    LinkState State { get; }
    string? StateDetail { get; }
    /// <summary>Durum değişikliklerini kendisi bildiriyorsa sorgulama yapılmaz.</summary>
    bool PushesState { get; }
    event Action<ISmartIntegration>? StateChanged;
    event Action<ISmartIntegration, string, EntityState>? EntityChanged;
    Task ConnectAsync(CancellationToken ct);
    Task<IReadOnlyList<RemoteEntity>> ListAsync(CancellationToken ct);
    Task<EntityState?> ReadAsync(string externalId, CancellationToken ct);
    /// <summary>Komutu gönderir. Servis reddederse <see cref="IntegrationException"/> fırlatır; dönmesi yalnızca "kabul edildi" demektir.</summary>
    Task SendAsync(string externalId, DeviceCommand command, CancellationToken ct);
}

public interface ISnapshotSource { Task<byte[]?> SnapshotAsync(string externalId, CancellationToken ct); }

public class IntegrationException(string message, LinkState state = LinkState.Disconnected, Exception? inner = null) : Exception(message, inner) { public LinkState State { get; } = state; }

/// <summary>Sunucu sertifikası doğrulanamadı. Parmak izi kullanıcıya gösterilir; onaylanırsa yalnızca o sertifikaya güvenilir.</summary>
public sealed class CertificateNotTrustedException(string host, string subject, string fingerprint, string reason)
    : IntegrationException(L.T("{0} sunucusunun sertifikası doğrulanamadı ({1}).", host, reason), LinkState.CertificateNotTrusted)
{
    public string Host { get; } = host; public string Subject { get; } = subject; public string Fingerprint { get; } = fingerprint; public string Reason { get; } = reason;
}

public abstract class SmartIntegrationBase(IntegrationRecord record) : ISmartIntegration
{
    public IntegrationRecord Record { get; } = record;
    public LinkState State { get; private set; } = LinkState.Disconnected;
    public string? StateDetail { get; private set; }
    public virtual bool PushesState => false;
    public event Action<ISmartIntegration>? StateChanged;
    public event Action<ISmartIntegration, string, EntityState>? EntityChanged;
    protected void SetState(LinkState state, string? detail = null) { if (State == state && StateDetail == detail) return; State = state; StateDetail = detail; StateChanged?.Invoke(this); }
    protected void Push(string externalId, EntityState state) => EntityChanged?.Invoke(this, externalId, state);
    public async Task ConnectAsync(CancellationToken ct)
    {
        SetState(LinkState.Connecting);
        try { await OpenAsync(ct); SetState(LinkState.Connected); }
        catch (IntegrationException e) { SetState(e.State, e.Message); throw; }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { SetState(LinkState.Disconnected); throw; }
        catch (Exception e) { var x = Net.Explain(e); SetState(x.State, x.Message); throw x; }
    }
    protected abstract Task OpenAsync(CancellationToken ct);
    public abstract Task<IReadOnlyList<RemoteEntity>> ListAsync(CancellationToken ct);
    public virtual async Task<EntityState?> ReadAsync(string externalId, CancellationToken ct) => (await ListAsync(ct)).FirstOrDefault(e => e.ExternalId == externalId)?.State;
    public abstract Task SendAsync(string externalId, DeviceCommand command, CancellationToken ct);
    public virtual ValueTask DisposeAsync() { SetState(LinkState.Disconnected); return ValueTask.CompletedTask; }
}
