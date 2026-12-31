using Forms = System.Windows.Forms;

namespace HomeGuard.Desktop.Infrastructure;

/// <summary>Bildirim alanı simgesi ve Windows bildirimleri.</summary>
public sealed class Tray : IDisposable
{
    private readonly Forms.NotifyIcon _icon; private readonly IDisposable _subscription; private bool _told;
    public Tray(HomeGuardHost host, Action open, Action quit)
    {
        using var s = Application.GetResourceStream(new Uri("/HomeGuard;component/Assets/homeguard.ico", UriKind.Relative))!.Stream; var menu = new Forms.ContextMenuStrip(); menu.Items.Add(L.T("HomeGuard'ı aç"), null, (_, _) => open()); menu.Items.Add(L.T("Çıkış"), null, (_, _) => quit());
        _icon = new Forms.NotifyIcon { Icon = new System.Drawing.Icon(s), Text = "HomeGuard", Visible = true, ContextMenuStrip = menu }; _icon.DoubleClick += (_, _) => open(); _icon.BalloonTipClicked += (_, _) => open();
        _subscription = host.Bus.Subscribe<NotificationAdded>(e => { if (e.ShowToast) Application.Current?.Dispatcher.BeginInvoke(() => Show(e.Notification.Title, e.Notification.Message, e.Notification.Severity)); });
    }
    private void Show(string title, string text, Severity s) => _icon.ShowBalloonTip(6000, title.Length > 60 ? title[..60] : title, text.Length == 0 ? "HomeGuard" : text.Length > 240 ? text[..240] : text, s switch { Severity.Critical => Forms.ToolTipIcon.Error, Severity.Warning => Forms.ToolTipIcon.Warning, _ => Forms.ToolTipIcon.Info });
    public void Minimised() { if (_told) return; _told = true; Show(L.T("HomeGuard arka planda çalışıyor"), L.T("İzleme ve otomasyonlar sürüyor. Tamamen kapatmak için simgeye sağ tıklayıp Çıkış'ı seçin."), Severity.Info); }
    public void Dispose() { _subscription.Dispose(); _icon.Visible = false; _icon.Dispose(); }
}
