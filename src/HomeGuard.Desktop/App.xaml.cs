using System.Globalization;
using System.Windows.Markup;
using System.Windows.Threading;
using HomeGuard.Desktop.Media;
using HomeGuard.Desktop.ViewModels;
using HomeGuard.Desktop.Views;
using HomeGuard.Storage;

namespace HomeGuard.Desktop;

public partial class App : Application
{
    private Mutex? _single, _running; private EventWaitHandle? _show; private Tray? _tray; private bool _quitting;
    public static HomeGuardHost Host { get; private set; } = null!; public static IUi Ui { get; private set; } = null!;

    /// <summary>Taşınabilir kopya (yanında portable.txt) verisini kendi klasöründe, kurulu kopya kullanıcı profilinde tutar.</summary>
    public static string DataFolder() { if (Environment.GetEnvironmentVariable("HOMEGUARD_DATA") is { Length: > 0 } custom) return custom; var dir = Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory; return File.Exists(Path.Combine(dir, "portable.txt")) ? Path.Combine(dir, "Veri") : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HomeGuard"); }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e); ShutdownMode = ShutdownMode.OnExplicitShutdown; var folder = DataFolder(); var id = "HomeGuard_" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(folder.ToLowerInvariant())))[..12]; var background = Array.IndexOf(e.Args, "--run-task"); _single = new Mutex(true, id, out var first); _running = new Mutex(false, "HomeGuardRunning"); // the installer watches this one
        if (!first) { if (background < 0 && EventWaitHandle.TryOpenExisting(id + "_show", out var h)) h.Set(); Shutdown(); return; } // the open copy runs due tasks itself
        try { Host = new HomeGuardHost(new HostOptions(folder) { Protector = new DpapiProtector(), Executable = Environment.ProcessPath ?? "HomeGuard.exe", RecordingFolder = Environment.GetEnvironmentVariable("HOMEGUARD_DATA") is null && !File.Exists(Path.Combine(AppContext.BaseDirectory, "portable.txt")) ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "HomeGuard") : null }); }
        catch (Exception x) { System.Windows.MessageBox.Show($"HomeGuard açılamadı: {x.Message}\n\nVeri klasörü: {folder}", "HomeGuard", MessageBoxButton.OK, MessageBoxImage.Error); Shutdown(1); return; }
        L.Use(Host.Settings.Current.Language);
        if (background >= 0) { var code = 2; try { if (long.TryParse(e.Args.ElementAtOrDefault(background + 1), out var task)) code = await Task.Run(() => Host.RunTaskHeadlessAsync(task, default)); } catch (Exception x) { Host.Log.Error("Arka plan görevi başarısız", x); code = 1; } await Task.Run(async () => await Host.DisposeAsync()); Shutdown(code); return; }
        DispatcherUnhandledException += (_, a) => { a.Handled = true; Host.Log.Error("Arayüz hatası", a.Exception); Ui?.ShowError(a.Exception); }; TaskScheduler.UnobservedTaskException += (_, a) => { Host.Log.Error("Gözlenmeyen görev hatası", a.Exception); a.SetObserved(); };
        FrameworkElement.LanguageProperty.OverrideMetadata(typeof(FrameworkElement), new FrameworkPropertyMetadata(XmlLanguage.GetLanguage(L.Culture.IetfLanguageTag))); EventManager.RegisterClassHandler(typeof(System.Windows.Controls.DataGrid), UIElement.PreviewMouseWheelEvent, new System.Windows.Input.MouseWheelEventHandler(PassWheel)); Look.Apply(Host.Settings.Current.Theme); Ui = new UiService(Host.Log); Host.Cameras.Recorder = new VlcRecorder(); Host.Start();
        var test = Array.IndexOf(e.Args, "--selftest"); if (test >= 0) { Shutdown(await new SelfTest(Host, e.Args.ElementAtOrDefault(test + 1) ?? ".").RunAsync()); return; }
        var window = new MainWindow { DataContext = new MainViewModel(Host, Ui) }; MainWindow = window; _tray = new Tray(Host, Reveal, Quit); _show = new EventWaitHandle(false, EventResetMode.AutoReset, id + "_show"); _ = Task.Run(() => { while (_show.WaitOne()) Dispatcher.BeginInvoke(Reveal); });
        window.Closing += (_, a) => { if (_quitting) return; if (Host.Settings.Current.CloseToTray) { a.Cancel = true; window.Hide(); _tray.Minimised(); } else { a.Cancel = true; Quit(); } }; if (!e.Args.Contains("--tray")) window.Show();
    }
    private void Reveal() { if (MainWindow is not { } w) return; w.Show(); if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal; w.Activate(); }
    private async void Quit() { if (_quitting) return; if (Host.Cameras.RecordingCount > 0 && !Ui.Confirm(L.T("Kayıt sürüyor"), L.T("Çıkarsanız {0} kamera kaydı durdurulup kaydedilecek.", Host.Cameras.RecordingCount), L.T("Çık"))) return; _quitting = true; (MainWindow?.DataContext as MainViewModel)?.Page?.Leave(); MainWindow?.Hide(); _tray?.Dispose(); await Task.Run(async () => await Host.DisposeAsync()); Shutdown(); }

    /// <summary>Kaydıracak satırı olmayan tablo, tekerleği içinde bulunduğu sayfaya bırakır.</summary>
    private static void PassWheel(object sender, System.Windows.Input.MouseWheelEventArgs e) { var g = (System.Windows.Controls.DataGrid)sender; if (e.Handled || Scroller(g) is { ScrollableHeight: > 0 }) return; e.Handled = true; (System.Windows.Media.VisualTreeHelper.GetParent(g) as UIElement)?.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = UIElement.MouseWheelEvent, Source = g }); }
    private static System.Windows.Controls.ScrollViewer? Scroller(DependencyObject p) { for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(p); i++) { var c = System.Windows.Media.VisualTreeHelper.GetChild(p, i); if (c is System.Windows.Controls.ScrollViewer v || (v = Scroller(c)!) is not null) return v; } return null; }
}
