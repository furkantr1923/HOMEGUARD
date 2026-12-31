using System.Windows.Threading;
using HomeGuard.Desktop.Views;
using Microsoft.Win32;

namespace HomeGuard.Desktop.Infrastructure;

public enum ToastKind { Success, Info, Error }
public sealed record Toast(string Message, ToastKind Kind) { public string Icon => Kind switch { ToastKind.Success => "CircleCheck", ToastKind.Error => "TriangleAlert", _ => "Info" }; }

/// <summary>Görünüm modellerinin pencere katmanından isteyebileceği her şey. Testte sahte uygulaması kullanılır.</summary>
public interface IUi
{
    ObservableCollection<Toast> Toasts { get; }
    void Notify(string message, ToastKind kind = ToastKind.Success);
    void ShowError(Exception exception);
    bool Confirm(string title, string message, string? ok = null, bool danger = false);
    string? Prompt(string title, string label, string? ok = null, string? value = null);
    bool ShowDialog(DialogViewModel dialog);
    string? OpenFile(string title, string filter);
    string? SaveFile(string title, string name, string filter);
    void Open(string pathOrUrl);
}

public sealed class UiService(IAppLog log) : IUi
{
    public ObservableCollection<Toast> Toasts { get; } = [];
    private static Window? Owner => Application.Current.Windows.OfType<Window>().LastOrDefault(w => w.IsActive) ?? Application.Current.Windows.OfType<Window>().LastOrDefault(w => w.IsVisible);
    public void Notify(string message, ToastKind kind = ToastKind.Success)
    {
        var toast = new Toast(message, kind); Toasts.Add(toast); while (Toasts.Count > 3) Toasts.RemoveAt(0);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(kind == ToastKind.Error ? 8 : 4) }; timer.Tick += (_, _) => { timer.Stop(); Toasts.Remove(toast); }; timer.Start();
    }
    public void ShowError(Exception e)
    {
        if (e is AggregateException { InnerException: { } inner }) e = inner; var expected = e is IntegrationException or InvalidOperationException or InvalidDataException or IOException or UnauthorizedAccessException; if (!expected) log.Error("Beklenmeyen hata", e);
        ShowDialog(new MessageDialog(L.T("İşlem yapılamadı"), expected ? e.Message : L.T("Beklenmeyen bir hata oluştu; işlem tamamlanmadı. Ayrıntı günlük dosyasına yazıldı.\n\n{0}", e.Message), L.T("Tamam"), null, false, "TriangleAlert"));
    }
    public bool Confirm(string title, string message, string? ok = null, bool danger = false) => ShowDialog(new MessageDialog(title, message, ok ?? L.T("Onayla"), L.T("Vazgeç"), danger, danger ? "TriangleAlert" : "Info"));
    public string? Prompt(string title, string label, string? ok = null, string? value = null) { var d = new PromptDialog(title, label, ok ?? L.T("Kaydet"), value); return ShowDialog(d) ? d.Text.Trim() : null; }
    public bool ShowDialog(DialogViewModel dialog) { var w = new DialogWindow(dialog); if (Owner is { } o && o != w) w.Owner = o; else w.WindowStartupLocation = WindowStartupLocation.CenterScreen; return w.ShowDialog() == true; }
    public string? OpenFile(string title, string filter) { var d = new Microsoft.Win32.OpenFileDialog { Title = title, Filter = filter }; return d.ShowDialog(Owner) == true ? d.FileName : null; }
    public string? SaveFile(string title, string name, string filter) { var d = new Microsoft.Win32.SaveFileDialog { Title = title, FileName = name, Filter = filter, AddExtension = true }; return d.ShowDialog(Owner) == true ? d.FileName : null; }
    public void Open(string pathOrUrl) { try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(pathOrUrl) { UseShellExecute = true }); } catch (System.ComponentModel.Win32Exception e) { ShowError(new InvalidOperationException(L.T("Açılamadı: {0}", e.Message))); } }
}
