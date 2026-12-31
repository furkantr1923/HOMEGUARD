using System.Windows.Threading;

namespace HomeGuard.Desktop.Infrastructure;

/// <summary>Görünüm modellerinin ortak bağlamı.</summary>
public sealed record Context(HomeGuardHost Host, IUi Ui, INavigator Navigator);
public interface INavigator { void Go(string page, object? argument = null); void ReloadHomes(); }
public sealed record Option<T>(string Name, T Value) { public override string ToString() => Name; }

public abstract partial class ViewModelBase(Context ctx) : ObservableObject
{
    protected Context Ctx { get; } = ctx; protected HomeGuardHost Host => Ctx.Host; protected IUi Ui => Ctx.Ui;
    [ObservableProperty] public partial bool IsBusy { get; set; }

    /// <summary>İşi arayüz iş parçacığının dışında çalıştırır; hata mesaja dönüşür, uygulama kapanmaz.</summary>
    protected async Task<bool> Run(Func<CancellationToken, Task> work, string? success = null, CancellationToken ct = default)
    {
        IsBusy = true;
        try { await Task.Run(() => work(ct), ct); if (success is not null) Ui.Notify(success); return true; }
        catch (OperationCanceledException) { return false; }
        catch (Exception e) { IsBusy = false; Ui.ShowError(e); return false; }
        finally { IsBusy = false; }
    }
    protected Task<bool> Run(Action work, string? success = null) => Run(_ => { work(); return Task.CompletedTask; }, success);
    protected bool Try(Action work) { try { work(); return true; } catch (Exception e) { Ui.ShowError(e); return false; } }
}

/// <summary>Gezilebilir sayfa. Açıkken ilgili olayları dinler; kapanınca aboneliği bırakır.</summary>
public abstract class PageViewModel(Context ctx) : ViewModelBase(ctx)
{
    private readonly List<IDisposable> _subscriptions = []; private DispatcherTimer? _throttle; private bool _dirty; protected bool IsActive { get; private set; }
    public async Task EnterAsync() { IsActive = true; Subscribe(); await RefreshAsync(); }
    public virtual void Leave() { IsActive = false; foreach (var s in _subscriptions) s.Dispose(); _subscriptions.Clear(); _throttle?.Stop(); _throttle = null; }
    protected virtual void Subscribe() { }
    public abstract Task RefreshAsync();
    public virtual void Receive(object argument) { }
    protected static Dispatcher Dispatcher => Application.Current.Dispatcher;
    protected void On<T>(Action<T> handler) where T : HomeEvent => _subscriptions.Add(Host.Bus.Subscribe<T>(e => Dispatcher.BeginInvoke(() => { if (IsActive) handler(e); })));
    /// <summary>Sık gelen olayları birleştirir: sayfa saniyede en çok iki kez yenilenir.</summary>
    protected void RefreshOn<T>() where T : HomeEvent => On<T>(_ => MarkDirty());
    protected void MarkDirty()
    {
        _dirty = true; if (_throttle is not null) return;
        _throttle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) }; _throttle.Tick += async (_, _) => { if (!_dirty) { _throttle?.Stop(); _throttle = null; return; } _dirty = false; if (IsActive) try { await RefreshAsync(); } catch (Exception e) { Host.Log.Error("Sayfa yenilenemedi", e); } }; _throttle.Start();
    }
}

public abstract partial class DialogViewModel(Context? ctx) : ViewModelBase(ctx!)
{
    public string Title { get; protected set; } = ""; public double Width { get; protected set; } = 520; public event Action<bool>? CloseRequested;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasError))] public partial string? Error { get; set; }
    public bool HasError => !string.IsNullOrEmpty(Error);
    protected void Close(bool result) => CloseRequested?.Invoke(result);
    [RelayCommand] private void Cancel() => Close(false);
    public virtual Task LoadAsync() => Task.CompletedTask; public virtual void Closed() { }
    /// <summary>Kaydetme hatası iletişim kutusunun içinde gösterilir; girilen bilgiler kaybolmaz.</summary>
    protected async Task Save(Func<CancellationToken, Task> work) { Error = null; IsBusy = true; try { await Task.Run(() => work(default)); IsBusy = false; Close(true); } catch (Exception e) { IsBusy = false; if (!Handle(e)) Error = e is IntegrationException or InvalidOperationException ? e.Message : Net.Explain(e).Message; } }
    protected virtual bool Handle(Exception e) => false;
}

public sealed partial class MessageDialog(string heading, string message, string ok, string? cancel, bool danger, string icon) : DialogViewModel(null)
{
    public string Heading { get; } = heading; public string Message { get; } = message; public string OkText { get; } = ok; public string? CancelText { get; } = cancel; public bool Danger { get; } = danger; public string Icon { get; } = icon;
    [RelayCommand] private void Ok() => Close(true);
}
public sealed partial class PromptDialog : DialogViewModel
{
    public PromptDialog(string title, string label, string ok, string? value) : base(null) { (Title, FieldLabel, OkText) = (title, label, ok); Text = value ?? ""; }
    public string FieldLabel { get; } public string OkText { get; }
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(OkCommand))] public partial string Text { get; set; } = "";
    private bool CanOk => Text.Trim().Length > 0; [RelayCommand(CanExecute = nameof(CanOk))] private void Ok() => Close(true);
}

/// <summary>Koleksiyonu, seçimi ve kaydırmayı bozmadan yeni içerikle eşitler.</summary>
public static class CollectionExtensions
{
    public static void Sync<T>(this ObservableCollection<T> c, IReadOnlyList<T> items)
    {
        for (var i = 0; i < items.Count; i++) { if (i < c.Count && EqualityComparer<T>.Default.Equals(c[i], items[i])) continue; var at = -1; for (var k = i + 1; k < c.Count; k++) if (EqualityComparer<T>.Default.Equals(c[k], items[i])) { at = k; break; } if (at >= 0) c.Move(at, i); else if (i < c.Count && !items.Skip(i).Contains(c[i])) c[i] = items[i]; else c.Insert(i, items[i]); }
        while (c.Count > items.Count) c.RemoveAt(c.Count - 1);
    }
}
