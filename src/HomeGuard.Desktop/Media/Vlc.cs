using System.Runtime.InteropServices;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using HomeGuard.Onvif;
using LibVLCSharp.Shared;
using VlcMedia = LibVLCSharp.Shared.Media;
using VlcPlayer = LibVLCSharp.Shared.MediaPlayer;

namespace HomeGuard.Desktop.Media;

/// <summary>LibVLC motoru. Kimlik bilgisi adrese yazılmaz, ayrı seçenek olarak verilir.</summary>
public static class Vlc
{
    private static readonly Lazy<LibVLC> Instance = new(() => { try { LibVLCSharp.Shared.Core.Initialize(); return new LibVLC("--no-video-title-show", "--quiet", "--no-osd", "--no-stats", "--no-snapshot-preview"); } catch (Exception e) when (e is VLCException or DllNotFoundException) { throw new IntegrationException(L.T("Görüntü motoru yüklenemedi. HomeGuard'ı yeniden kurmayı deneyin."), LinkState.Disconnected, e); } });
    public static LibVLC Engine => Instance.Value;
    public static VlcMedia Open(string url, string? user, string? password, params string[] options)
    {
        var file = !url.Contains("://"); var m = file ? new VlcMedia(Engine, url, FromType.FromPath) : new VlcMedia(Engine, new Uri(url)); if (!file) { m.AddOption(":network-caching=400"); m.AddOption(":rtsp-tcp"); if (!string.IsNullOrEmpty(user)) { m.AddOption($":rtsp-user={user}"); m.AddOption($":rtsp-pwd={password}"); } }
        foreach (var o in options) m.AddOption(o); return m;
    }
}

/// <summary>Görüntüyü WPF bitmap'ine çizer; pencere üstüne pencere sorunu yaşanmaz, aynı sayfada çok sayıda kamera durabilir.</summary>
public sealed class VlcView : Grid, IDisposable
{
    private const int W = 960, H = 540; private readonly System.Windows.Controls.Image _image = new() { Stretch = Stretch.Uniform }; private VlcPlayer? _player; private IntPtr _buffer; private WriteableBitmap? _bitmap; private int _queued; private readonly Lock _gate = new();
    public event Action<string>? StateChanged; /// <summary>En az bir görüntü karesi çözüldü.</summary>
    public bool HasFrame { get; private set; } public VlcView() { ClipToBounds = true; Children.Add(_image); }
    private void Say(string s) => Dispatcher.BeginInvoke(() => StateChanged?.Invoke(s));
    public void Play(string url, string? user, string? password)
    {
        Stop(); HasFrame = false; _bitmap = new WriteableBitmap(W, H, 96, 96, PixelFormats.Bgr32, null); _image.Source = _bitmap; _buffer = Marshal.AllocHGlobal(W * H * 4); var p = new VlcPlayer(Vlc.Engine) { EnableHardwareDecoding = true }; p.SetVideoFormat("RV32", W, H, W * 4); p.SetVideoCallbacks((_, planes) => { Marshal.WriteIntPtr(planes, _buffer); return IntPtr.Zero; }, null, (_, _) => Frame());
        p.Buffering += (_, e) => { if (e.Cache < 100 && !HasFrame) Say(L.T("Yükleniyor %{0:0}", e.Cache)); }; p.Playing += (_, _) => Say(""); p.EncounteredError += (_, _) => Say(L.T("Görüntü açılamadı")); p.EndReached += (_, _) => Say(L.T("Yayın bitti")); _player = p; Say(L.T("Bağlanıyor…")); using var m = Vlc.Open(url, user, password, url.Contains("://") ? ":no-audio" : ":audio"); p.Play(m);
    }
    private void Frame() { if (Interlocked.Exchange(ref _queued, 1) == 1) return; Dispatcher.BeginInvoke(() => { _queued = 0; if (!HasFrame) { HasFrame = true; StateChanged?.Invoke(""); } lock (_gate) if (_buffer != IntPtr.Zero) _bitmap?.WritePixels(new Int32Rect(0, 0, W, H), _buffer, W * H * 4, W * 4); }); }
    public void Stop() { var p = _player; if (p is null) return; _player = null; var b = _buffer; Task.Run(() => { p.Stop(); p.Dispose(); Dispatcher.BeginInvoke(() => { lock (_gate) { Marshal.FreeHGlobal(b); if (_buffer == b) _buffer = IntPtr.Zero; } }); }); _image.Source = null; }
    public void Dispose() => Stop();
}

/// <summary>Kullanıcının başlattığı kayıt. Yayın yeniden kodlanmadan dosyaya yazılır; ses istenmediyse akışa hiç alınmaz.</summary>
public sealed class VlcRecorder : IRecorder
{
    public async Task<IRecordingSession> StartAsync(string url, string? user, string? password, string file, bool audio, CancellationToken ct)
    {
        var options = new List<string> { $":sout=#standard{{access=file,mux=ts,dst='{file.Replace("\\", "/").Replace("'", "\\'")}'}}", ":sout-keep" }; if (!audio) { options.Add(":no-audio"); options.Add(":no-sout-audio"); } var p = new VlcPlayer(Vlc.Engine); var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously); p.Playing += (_, _) => started.TrySetResult(true); p.EncounteredError += (_, _) => started.TrySetResult(false); using var m = Vlc.Open(url, user, password, [.. options]); p.Play(m);
        var ok = false; try { ok = await started.Task.WaitAsync(TimeSpan.FromSeconds(12), ct); } catch (TimeoutException) { } if (!ok) { await Task.Run(p.Stop, CancellationToken.None); p.Dispose(); throw new IntegrationException(L.T("Kameradan görüntü alınamadığı için kayıt başlamadı.")); } return new Session(p, file);
    }
    private sealed class Session(VlcPlayer p, string file) : IRecordingSession { public string FilePath => file; public DateTime StartedAt { get; } = DateTime.UtcNow; public async ValueTask DisposeAsync() { await Task.Run(p.Stop); p.Dispose(); await Task.Delay(200); } }
}
