using System.Net;
using System.Net.Mail;
using HomeGuard.Core;

namespace HomeGuard.Notifications;

public interface IMailer { Task SendAsync(SmtpSettings settings, string? password, string subject, string body, CancellationToken ct); }

/// <summary>Kullanıcının kendi SMTP hesabıyla isteğe bağlı e-posta. Bağlantı her zaman STARTTLS ile şifrelenir.</summary>
public sealed class SmtpMailer : IMailer
{
    public async Task SendAsync(SmtpSettings s, string? password, string subject, string body, CancellationToken ct)
    {
        using var client = new SmtpClient(s.Host, s.Port) { EnableSsl = true, Timeout = 15000, Credentials = s.Username.Length > 0 ? new NetworkCredential(s.Username, password) : null };
        using var m = new MailMessage(s.From.Length > 0 ? s.From : s.Username, s.To, subject, body);
        try { await client.SendMailAsync(m, ct); } catch (SmtpException e) { throw new IntegrationException(L.T("E-posta gönderilemedi: {0}", e.InnerException?.Message ?? e.Message), LinkState.Disconnected, e); }
    }
}

/// <summary>Bildirim tercihleri, tekrar önleme, sessiz saatler ve geçmiş. Ayrıca sistem olaylarını bildirime çevirir.</summary>
public sealed class NotificationService : INotifier, IDisposable
{
    private readonly INotificationStore _store; private readonly SettingsService _settings; private readonly IEventBus _bus; private readonly IMailer _mailer; private readonly ISecretVault _vault; private readonly IClock _clock; private readonly IAppLog _log; private readonly List<IDisposable> _subscriptions = [];

    public NotificationService(INotificationStore store, SettingsService settings, IEventBus bus, IMailer mailer, ISecretVault vault, IClock clock, IAppLog log)
    {
        (_store, _settings, _bus, _mailer, _vault, _clock, _log) = (store, settings, bus, mailer, vault, clock, log);
        void On<T>(Action<T> h) where T : HomeEvent => _subscriptions.Add(bus.Subscribe(h));
        On<DeviceDiscovered>(e => { var unknown = e.Device.Kind == DeviceKind.Unknown && e.Device.Vendor is null; Notify(unknown ? NotificationKind.UnknownDevice : NotificationKind.NewDevice, unknown ? Severity.Warning : Severity.Info, unknown ? L.T("Tanımlanamayan yeni cihaz: {0}", e.Device.DisplayName) : L.T("Ağda yeni cihaz: {0}", e.Device.DisplayName), L.T("{0} · Tanıyorsanız cihaz ayrıntısında “Tanıyorum” olarak işaretleyin.", $"{e.Device.Ip} {e.Device.Vendor}".Trim()), $"new:{e.Device.Id}", e.Device.Id); });
        On<DeviceMissing>(e => Notify(NotificationKind.DeviceOffline, Severity.Warning, L.T("{0} çevrimdışı", e.Device.DisplayName), L.T("{0} süredir ağda görünmüyor.", Duration(e.Since)), $"offline:{e.Device.Id}", e.Device.Id, e.Device.IsDemo));
        On<InternetChanged>(e => { if (e.Online) { if (e.OutageDuration is { } d) Notify(NotificationKind.InternetOutage, Severity.Info, L.T("İnternet geri geldi"), L.T("Kesinti {0} sürdü.", Duration(d)), null); } else Notify(NotificationKind.InternetOutage, Severity.Critical, L.T("İnternet bağlantısı kesildi"), L.T("Kontrol noktalarının hiçbiri yanıt vermiyor. Yerel ağ çalışmaya devam ediyor olabilir."), "internet"); });
        On<GatewayChanged>(e => { if (!e.Online) Notify(NotificationKind.RouterProblem, Severity.Critical, L.T("Router'a ulaşılamıyor"), L.T("{0} yanıt vermiyor. Router yeniden başlıyor ya da bağlantı kopmuş olabilir.", e.Address), "gateway"); });
        On<HighLatency>(e => Notify(NotificationKind.HighLatency, Severity.Warning, L.T("Yüksek gecikme: {0}", e.Target), L.T("Ölçülen {0:0} ms, sınırınız {1:0} ms.", e.LatencyMs, e.ThresholdMs), $"latency:{e.Target}"));
        On<CameraStatusChanged>(e => { if (e.Old == LinkState.Connected && e.Camera.Status != LinkState.Connected) Notify(NotificationKind.CameraProblem, Severity.Warning, L.T("Kamera bağlantısı koptu: {0}", e.Camera.Name), e.Camera.StatusDetail ?? "", $"camera:{e.Camera.Id}"); });
        On<IntegrationStateChanged>(e => { if (e.State is LinkState.AuthenticationFailed or LinkState.CertificateNotTrusted) Notify(NotificationKind.IntegrationProblem, Severity.Warning, L.T("{0} bağlanamıyor", e.Integration.Name), e.Detail ?? "", $"integration:{e.Integration.Id}"); });
        On<AutomationFinished>(e => { if (!e.Run.Success) Notify(NotificationKind.AutomationError, Severity.Warning, L.T("Otomasyon hatası: {0}", e.Run.RuleName), e.Run.Detail, $"rule:{e.Run.RuleId}"); });
        On<EntityStateChanged>(e => { if (e.Old is { Available: true } && e.New is { Available: true, On: true } && e.Old.On == false && IsAlarm(e.Device)) Notify(NotificationKind.SensorAlert, Severity.Critical, L.T("Sensör uyarısı: {0}", e.Device.DisplayName), L.T("Sensör etkin durum bildirdi."), $"sensor:{e.Device.Id}", e.Device.Id, e.Device.IsDemo); });
    }
    private static bool IsAlarm(Device d) => d.Kind == DeviceKind.BinarySensor && d.TagList.Any(t => t.Equals("alarm", StringComparison.OrdinalIgnoreCase));

    public static TimeSpan Window(NotificationKind k) => k switch { NotificationKind.HighLatency or NotificationKind.IntegrationProblem => TimeSpan.FromHours(2), NotificationKind.AutomationError or NotificationKind.CameraProblem => TimeSpan.FromMinutes(30), NotificationKind.NewDevice => TimeSpan.FromDays(1), NotificationKind.SensorAlert => TimeSpan.FromMinutes(2), _ => TimeSpan.FromMinutes(10) };

    public void Notify(NotificationKind kind, Severity severity, string title, string message, string? dedupKey = null, long? deviceId = null, bool demo = false)
    {
        var p = _settings.Current.For(kind); if (!p.Enabled) return; var now = _clock.UtcNow;
        if (dedupKey is not null && _store.FindRecent(dedupKey, now - Window(kind)) is { } same) { same.RepeatCount++; same.IsRead = false; _store.Update(same); _bus.Publish(new NotificationAdded(same, false)); return; }
        var n = new Notification { At = now, Kind = kind, Severity = severity, Title = title, Message = message, DedupKey = dedupKey, DeviceId = deviceId, IsDemo = demo }; _store.Add(n);
        _bus.Publish(new NotificationAdded(n, p.Toast && (severity == Severity.Critical || !Quiet(_clock.Now))));
        if (p.Email && _settings.Current.Smtp is { Enabled: true } smtp && !demo) _ = Task.Run(async () => { try { await _mailer.SendAsync(smtp, _vault.Get(SmtpSettings.SecretKey), $"HomeGuard: {title}", $"{message}\n\n{now.ToLocalTime():dd.MM.yyyy HH:mm}", default); } catch (Exception e) { _log.Error("E-posta bildirimi gönderilemedi", e); } });
    }
    public bool Quiet(DateTime local)
    {
        var s = _settings.Current; if (!s.QuietHours) return false; var m = local.Hour * 60 + local.Minute;
        return s.QuietFrom <= s.QuietTo ? m >= s.QuietFrom && m < s.QuietTo : m >= s.QuietFrom || m < s.QuietTo;
    }
    private static string Duration(TimeSpan t) => t.TotalMinutes < 1 ? L.T("{0} sn", (int)t.TotalSeconds) : t.TotalHours < 1 ? L.T("{0} dk", (int)t.TotalMinutes) : t.TotalDays < 1 ? L.T("{0} sa {1} dk", (int)t.TotalHours, t.Minutes) : L.T("{0} gün {1} sa", (int)t.TotalDays, t.Hours);
    public void Dispose() { foreach (var s in _subscriptions) s.Dispose(); }
}
