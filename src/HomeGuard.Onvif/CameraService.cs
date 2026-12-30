using System.Collections.Concurrent;
using System.Text.Json;
using HomeGuard.Core;

namespace HomeGuard.Onvif;

public interface IRecordingSession : IAsyncDisposable { string FilePath { get; } DateTime StartedAt { get; } }
/// <summary>Görüntüyü çözen ve dosyaya yazan motor (masaüstünde LibVLC).</summary>
public interface IRecorder { Task<IRecordingSession> StartAsync(string rtspUrl, string? user, string? password, string file, bool audio, CancellationToken ct); }

/// <summary>
/// Kameralar yalnızca kullanıcı ekler; her ekleme "bu kameraya erişim yetkim var" onayı ister. Kayıt kendiliğinden başlamaz,
/// sürdüğü her an arayüzde görünür ve ses kaydı ayrıca açılmadıkça kapalıdır.
/// </summary>
public sealed class CameraService(ICameraStore store, ISecretVault vault, IEventBus bus, ActivityLog activity, IClock clock, IAppLog log, string recordingFolder) : IAsyncDisposable
{
    private readonly ConcurrentDictionary<long, CancellationTokenSource> _watchers = new(); private readonly ConcurrentDictionary<long, (IRecordingSession Session, CameraRecording Record)> _recording = new(); private readonly ConcurrentDictionary<long, bool> _motion = new();
    private CancellationTokenSource? _stop; private Task? _loop;
    public IRecorder? Recorder { get; set; }
    public string RecordingFolder => recordingFolder;
    public event Action? RecordingChanged;
    public IReadOnlyList<CameraRecord> Cameras => store.Cameras();
    public bool IsRecording(long id) => _recording.ContainsKey(id);
    public int RecordingCount => _recording.Count;
    public bool Motion(long id) => _motion.GetValueOrDefault(id);
    public static CameraFeatures? Features(CameraRecord c) => c.FeaturesJson is "{}" or "" ? null : JsonSerializer.Deserialize<CameraFeatures>(c.FeaturesJson);

    /// <summary>Kamerayı doğrular ve kaydeder. Doğrulanamayan kamera kaydedilmez.</summary>
    public async Task<CameraRecord> AddAsync(CameraRecord c, string? password, CancellationToken ct)
    {
        if (!c.AuthorizationConfirmed) throw new IntegrationException(L.T("Devam etmek için kameraya erişim yetkiniz olduğunu onaylayın."), LinkState.NotConfigured);
        await VerifyAsync(c, password, ct);
        var isNew = c.Id == 0; if (isNew) c.CreatedAt = clock.UtcNow;
        store.Save(c); vault.Set(c.SecretKey, password);
        if (isNew) activity.Add(EventCategory.Camera, L.T("Kamera eklendi: {0}", c.Name), $"{c.Manufacturer} {c.Model}".Trim());
        Watch(c); return c;
    }

    private async Task VerifyAsync(CameraRecord c, string? password, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(c.OnvifUrl))
        {
            var url = c.OnvifUrl!.Contains("://") ? c.OnvifUrl : $"http://{c.OnvifUrl}"; if (new Uri(url).AbsolutePath is "/" or "") url = url.TrimEnd('/') + "/onvif/device_service";
            using var client = new OnvifClient(url, c.Username, password); var info = await client.ConnectAsync(ct);
            c.OnvifUrl = url; c.Manufacturer = info.Manufacturer; c.Model = info.Model; c.Firmware = info.Firmware; c.FeaturesJson = JsonSerializer.Serialize(info.Features);
            if (info.Profiles.Count == 0) throw new IntegrationException(L.T("Kamera hiçbir görüntü profili bildirmedi."), LinkState.Connected);
            if (info.Profiles.All(p => p.Token != c.ProfileToken)) c.ProfileToken = info.Profiles[0].Token;
            c.RtspUrl = await client.StreamUriAsync(c.ProfileToken!, ct);
        }
        if (string.IsNullOrWhiteSpace(c.RtspUrl)) throw new IntegrationException(L.T("ONVIF ya da RTSP adresi girin."), LinkState.NotConfigured);
        var (clean, user, pass) = RtspProbe.Split(c.RtspUrl!); c.RtspUrl = clean.ToString(); c.Username ??= user; // credentials never stay inside the stored address
        await RtspProbe.CheckAsync(c.RtspUrl, c.Username, password ?? pass, ct);
        c.Status = LinkState.Connected; c.StatusDetail = null;
    }

    public string? Password(CameraRecord c) => vault.Get(c.SecretKey);

    public async Task CheckAsync(CameraRecord c, CancellationToken ct)
    {
        var old = c.Status; if (c.IsDemo) return;
        try { await RtspProbe.CheckAsync(c.RtspUrl!, c.Username, Password(c), ct); c.Status = LinkState.Connected; c.StatusDetail = null; }
        catch (IntegrationException e) { c.Status = e.State == LinkState.Connected ? LinkState.Disconnected : e.State; c.StatusDetail = e.Message; }
        if (c.Status == old && c.Status == LinkState.Connected) return;
        store.Save(c); if (c.Status == old) return;
        store.Add(new CameraEvent { CameraId = c.Id, At = clock.UtcNow, Kind = c.Status == LinkState.Connected ? "Bağlandı" : "Bağlantı koptu", Detail = c.StatusDetail ?? "" });
        bus.Publish(new CameraStatusChanged(c, old));
    }

    public void Start()
    {
        if (_loop is not null) return; _stop = new(); var ct = _stop.Token;
        foreach (var c in store.Cameras()) Watch(c);
        foreach (var r in store.Recordings().Where(r => r.EndedAt is null)) { r.EndedAt = File.Exists(r.FilePath) ? File.GetLastWriteTimeUtc(r.FilePath) : r.StartedAt; r.SizeBytes = File.Exists(r.FilePath) ? new FileInfo(r.FilePath).Length : 0; store.Save(r); } // interrupted by a crash or power cut
        _loop = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
                try { foreach (var c in store.Cameras()) await CheckAsync(c, ct); Purge(); await Task.Delay(TimeSpan.FromMinutes(1), ct); }
                catch (OperationCanceledException) { break; }
                catch (Exception e) { log.Error("Kamera denetimi başarısız", e); try { await Task.Delay(60_000, ct); } catch (OperationCanceledException) { break; } }
        });
    }

    private void Watch(CameraRecord c)
    {
        if (_watchers.TryRemove(c.Id, out var old)) old.Cancel();
        if (c.IsDemo || string.IsNullOrEmpty(c.OnvifUrl) || Features(c) is not { Events: true }) return;
        var stop = new CancellationTokenSource(); _watchers[c.Id] = stop; var ct = stop.Token;
        _ = Task.Run(async () =>
        {
            var wait = 15;
            while (!ct.IsCancellationRequested)
                try
                {
                    using var client = new OnvifClient(c.OnvifUrl!, c.Username, Password(c)); await client.ConnectAsync(ct); wait = 15;
                    await client.ReadEventsAsync((kind, active, initial) =>
                    {
                        var before = _motion.GetValueOrDefault(c.Id); if (kind == "Hareket") _motion[c.Id] = active;
                        if (initial || (kind == "Hareket" && before == active)) return;
                        if (active) store.Add(new CameraEvent { CameraId = c.Id, At = clock.UtcNow, Kind = kind });
                        bus.Publish(new CameraMotion(c, kind, active));
                    }, ct);
                }
                catch (OperationCanceledException) { break; }
                catch (IntegrationException) { try { await Task.Delay(TimeSpan.FromSeconds(wait), ct); } catch (OperationCanceledException) { break; } wait = Math.Min(wait * 2, 600); }
        });
    }

    public async Task StartRecordingAsync(CameraRecord c, CancellationToken ct)
    {
        if (_recording.ContainsKey(c.Id)) return;
        var recorder = Recorder ?? throw new IntegrationException(L.T("Görüntü motoru kullanılamıyor."));
        var folder = Path.Combine(recordingFolder, Safe(c.Name)); Directory.CreateDirectory(folder); var file = Path.Combine(folder, $"{clock.Now:yyyy-MM-dd_HH-mm-ss}.ts");
        var session = await recorder.StartAsync(c.RtspUrl!, c.Username, Password(c), file, c.RecordAudio, ct);
        var record = new CameraRecording { CameraId = c.Id, StartedAt = clock.UtcNow, FilePath = file, HasAudio = c.RecordAudio }; store.Save(record); _recording[c.Id] = (session, record);
        store.Add(new CameraEvent { CameraId = c.Id, At = clock.UtcNow, Kind = "Kayıt başladı", Detail = c.RecordAudio ? "Ses kaydı açık" : "" });
        activity.Add(EventCategory.Camera, L.T("Kayıt başladı: {0}", c.Name)); RecordingChanged?.Invoke();
    }
    public async Task StopRecordingAsync(long cameraId)
    {
        if (!_recording.TryRemove(cameraId, out var r)) return;
        await r.Session.DisposeAsync(); var info = new FileInfo(r.Record.FilePath); r.Record.EndedAt = clock.UtcNow; r.Record.SizeBytes = info.Exists ? info.Length : 0;
        if (r.Record.SizeBytes == 0) { store.DeleteRecording(r.Record.Id); File.Delete(r.Record.FilePath); } else store.Save(r.Record);
        store.Add(new CameraEvent { CameraId = cameraId, At = clock.UtcNow, Kind = "Kayıt durdu", Detail = r.Record.SizeBytes == 0 ? "Görüntü alınamadığı için dosya oluşmadı" : "" }); RecordingChanged?.Invoke();
        if (r.Record.SizeBytes == 0) throw new IntegrationException(L.T("Kameradan görüntü gelmediği için kayıt oluşmadı."));
    }
    public void DeleteRecording(CameraRecording r) { if (File.Exists(r.FilePath)) File.Delete(r.FilePath); store.DeleteRecording(r.Id); RecordingChanged?.Invoke(); }

    /// <summary>Her kameranın saklama süresini aşan kayıtlar silinir (0 = süresiz).</summary>
    public int Purge()
    {
        var n = 0;
        foreach (var c in store.Cameras().Where(c => c.RetentionDays > 0)) foreach (var r in store.Recordings(c.Id).Where(r => r.EndedAt is { } e && e < clock.UtcNow.AddDays(-c.RetentionDays)).ToList())
                try { DeleteRecording(r); n++; } catch (IOException e) { log.Warn("Eski kayıt silinemedi", e); }
        return n;
    }
    public async Task DeleteAsync(CameraRecord c) { if (IsRecording(c.Id)) try { await StopRecordingAsync(c.Id); } catch (IntegrationException) { } if (_watchers.TryRemove(c.Id, out var w)) await w.CancelAsync(); store.DeleteCamera(c.Id); vault.Remove($"camera:{c.Id}:"); _motion.TryRemove(c.Id, out _); }
    private static string Safe(string name) { var s = string.Concat(name.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) || ch is ':' or '/' or '\\' ? '_' : ch)).Trim('.', ' '); return s.Length == 0 ? "Kamera" : s; }
    public async ValueTask DisposeAsync()
    {
        foreach (var w in _watchers.Values) await w.CancelAsync();
        foreach (var id in _recording.Keys.ToList()) try { await StopRecordingAsync(id); } catch (IntegrationException) { }
        if (_stop is null) return; await _stop.CancelAsync(); if (_loop is not null) await _loop; _stop = null; _loop = null;
    }
}
