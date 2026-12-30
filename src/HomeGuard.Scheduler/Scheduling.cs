using System.Diagnostics;
using System.Globalization;
using System.Security;
using System.Text;
using HomeGuard.Core;

namespace HomeGuard.Scheduler;

public static class Schedule
{
    /// <summary>Verilen yerel andan sonraki ilk çalışma (yerel saat). Çalışmayacaksa null.</summary>
    public static DateTime? Next(ScheduledTask t, DateTime after)
    {
        switch (t.Recurrence)
        {
            case Recurrence.Once: { var at = t.OnceAt?.ToLocalTime(); return at > after && t.LastRunAt is null ? at : null; }
            case Recurrence.Interval: { var step = TimeSpan.FromMinutes(Math.Max(1, t.IntervalMinutes)); var last = t.LastRunAt?.ToLocalTime() ?? after; var next = last + step; return next > after ? next : after.AddSeconds(5); }
            default:
                for (var i = 0; i < 8; i++) { var at = after.Date.AddDays(i).AddMinutes(t.TimeOfDayMinutes); var day = 1 << (((int)at.DayOfWeek + 6) % 7); if (at > after && (t.Recurrence == Recurrence.Daily || (t.Days & day) != 0)) return at; }
                return null;
        }
    }
    public static string Describe(ScheduledTask t)
    {
        var time = $"{t.TimeOfDayMinutes / 60:00}:{t.TimeOfDayMinutes % 60:00}"; string[] names = ["Pzt", "Sal", "Çar", "Per", "Cum", "Cmt", "Paz"];
        return t.Recurrence switch { Recurrence.Once => t.OnceAt is { } o ? L.T("Bir kez: {0}", o.ToLocalTime().ToString("dd.MM.yyyy HH:mm")) : "", Recurrence.Daily => L.T("Her gün {0}", time), Recurrence.Weekly => $"{string.Join(", ", names.Where((_, i) => (t.Days & (1 << i)) != 0).Select(L.T))} {time}", _ => t.IntervalMinutes % 60 == 0 ? L.T("{0} saatte bir", t.IntervalMinutes / 60) : L.T("{0} dakikada bir", t.IntervalMinutes) };
    }
    public static string? Validate(ScheduledTask t, DateTime now) => string.IsNullOrWhiteSpace(t.Name) ? L.T("Göreve bir ad verin.") : t.Recurrence == Recurrence.Once && (t.OnceAt is null || t.OnceAt.Value.ToLocalTime() <= now) ? L.T("Tek seferlik görev için ileri bir tarih seçin.") : t.Recurrence == Recurrence.Weekly && (t.Days & 127) == 0 ? L.T("En az bir gün seçin.") : t.Recurrence == Recurrence.Interval && t.IntervalMinutes < 5 ? L.T("Aralık en az 5 dakika olmalı.") : null;
}

/// <summary>HomeGuard kapalıyken çalışacak görevlerin Windows Görev Zamanlayıcı karşılığı.</summary>
public interface IWindowsTasks { bool Available { get; } void Register(ScheduledTask task); void Unregister(long taskId); IReadOnlyList<string> List(); }

public sealed class WindowsTasks(string executable, IAppLog log) : IWindowsTasks
{
    private const string Folder = "HomeGuard";
    public bool Available => OperatingSystem.IsWindows();
    private static string Path(long id) => $"\\{Folder}\\HomeGuard-{id}";

    public void Register(ScheduledTask t)
    {
        var file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"hg-task-{t.Id}.xml"); File.WriteAllText(file, Xml(t, executable, DateTime.Now), Encoding.Unicode);
        try { Run("/Create", "/TN", Path(t.Id), "/XML", file, "/F"); } finally { File.Delete(file); }
    }
    public void Unregister(long id) { try { Run("/Delete", "/TN", Path(id), "/F"); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { } } // already gone
    public IReadOnlyList<string> List()
    {
        try { return [.. Run("/Query", "/FO", "CSV", "/NH").Split('\n').Select(l => l.Split("\",\"")[0].Trim('"', '\r', ' ')).Where(n => n.StartsWith($"\\{Folder}\\")).Distinct()]; }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { log.Warn("Windows görevleri listelenemedi", e); return []; }
    }
    private static string Run(params string[] args)
    {
        var info = new ProcessStartInfo("schtasks.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true }; foreach (var a in args) info.ArgumentList.Add(a);
        using var p = Process.Start(info) ?? throw new InvalidOperationException("schtasks"); var output = p.StandardOutput.ReadToEndAsync(); var error = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(15000)) { p.Kill(); throw new InvalidOperationException(L.T("Windows Görev Zamanlayıcı yanıt vermedi.")); }
        return p.ExitCode == 0 ? output.Result : throw new InvalidOperationException(L.T("Windows Görev Zamanlayıcı görevi kabul etmedi: {0}", error.Result.Trim()));
    }

    public static string Xml(ScheduledTask t, string exe, DateTime now)
    {
        string D(DateTime d) => d.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture); var start = Schedule.Next(t, now) ?? now.AddMinutes(1); string[] days = ["Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday"];
        var trigger = t.Recurrence switch
        {
            Recurrence.Once => $"<TimeTrigger><StartBoundary>{D(start)}</StartBoundary><Enabled>true</Enabled></TimeTrigger>",
            Recurrence.Interval => $"<TimeTrigger><Repetition><Interval>PT{t.IntervalMinutes}M</Interval></Repetition><StartBoundary>{D(start)}</StartBoundary><Enabled>true</Enabled></TimeTrigger>",
            Recurrence.Daily => $"<CalendarTrigger><StartBoundary>{D(start)}</StartBoundary><Enabled>true</Enabled><ScheduleByDay><DaysInterval>1</DaysInterval></ScheduleByDay></CalendarTrigger>",
            _ => $"<CalendarTrigger><StartBoundary>{D(start)}</StartBoundary><Enabled>true</Enabled><ScheduleByWeek><DaysOfWeek>{string.Concat(days.Where((_, i) => (t.Days & (1 << i)) != 0).Select(d => $"<{d}/>"))}</DaysOfWeek><WeeksInterval>1</WeeksInterval></ScheduleByWeek></CalendarTrigger>"
        };
        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo><Author>HomeGuard</Author><Description>{SecurityElement.Escape($"HomeGuard: {t.Name}")}</Description></RegistrationInfo>
              <Triggers>{trigger}</Triggers>
              <Principals><Principal id="Author"><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>
              <Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><StartWhenAvailable>true</StartWhenAvailable><ExecutionTimeLimit>PT1H</ExecutionTimeLimit><Enabled>true</Enabled></Settings>
              <Actions Context="Author"><Exec><Command>{SecurityElement.Escape(exe)}</Command><Arguments>--run-task {t.Id}</Arguments></Exec></Actions>
            </Task>
            """;
    }
}

/// <summary>Uygulama açıkken görevleri kendisi çalıştırır; kapalıyken Windows Görev Zamanlayıcı aynı görevi arka planda başlatır.</summary>
public sealed class SchedulerService(ITaskStore store, Func<ScheduledTask, CancellationToken, Task<string>> execute, IWindowsTasks windows, ActivityLog activity, IClock clock, IAppLog log) : IAsyncDisposable
{
    private CancellationTokenSource? _stop; private Task? _loop; private readonly SemaphoreSlim _one = new(1, 1);
    public event Action? Changed;
    public IReadOnlyList<ScheduledTask> Tasks => store.Tasks();
    public IWindowsTasks Windows => windows;

    public void Start()
    {
        if (_loop is not null) return; _stop = new(); var ct = _stop.Token;
        foreach (var t in store.Tasks().Where(t => t.Enabled)) { t.NextRunAt = Schedule.Next(t, clock.Now)?.ToUniversalTime(); store.Save(t); } // a run missed while closed is not replayed hours later
        _loop = Task.Run(async () => { using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5)); try { while (await timer.WaitForNextTickAsync(ct)) await RunDueAsync(ct); } catch (OperationCanceledException) { } });
    }
    public async Task RunDueAsync(CancellationToken ct) { foreach (var t in store.Tasks().Where(t => t.Enabled && t.NextRunAt is { } n && n <= clock.UtcNow)) await RunAsync(t, ct); }

    public async Task RunAsync(ScheduledTask t, CancellationToken ct)
    {
        await _one.WaitAsync(ct); var ok = false;
        try { t.LastRunAt = clock.UtcNow; t.LastOutcome = await execute(t, ct); ok = true; }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception e) { log.Error($"Görev başarısız: {t.Name}", e); t.LastOutcome = L.T("Başarısız: {0}", Net.Explain(e).Message); }
        finally { _one.Release(); }
        if (t.Recurrence == Recurrence.Once) { t.Enabled = false; if (t.RunWhenClosed) windows.Unregister(t.Id); }
        t.NextRunAt = t.Enabled ? Schedule.Next(t, clock.Now)?.ToUniversalTime() : null; store.Save(t);
        activity.Add(EventCategory.System, L.T("Görev: {0}", t.Name), t.LastOutcome ?? "", ok ? Severity.Info : Severity.Warning); Changed?.Invoke();
    }

    public void Save(ScheduledTask t)
    {
        if (Schedule.Validate(t, clock.Now) is { } problem) throw new InvalidOperationException(problem);
        if (t.Recurrence == Recurrence.Once) t.LastRunAt = null;
        t.NextRunAt = t.Enabled ? Schedule.Next(t, clock.Now)?.ToUniversalTime() : null; store.Save(t);
        if (t is { Enabled: true, RunWhenClosed: true }) { if (!windows.Available) throw new InvalidOperationException(L.T("Arka plan görevleri yalnızca Windows'ta çalışır.")); try { windows.Register(t); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { t.RunWhenClosed = false; store.Save(t); throw new InvalidOperationException(L.T("Görev kaydedildi ancak uygulama kapalıyken çalışamayacak. {0}", e.Message), e); } }
        else if (windows.Available) windows.Unregister(t.Id);
        Changed?.Invoke();
    }
    public void SetEnabled(ScheduledTask t, bool enabled) { t.Enabled = enabled; if (enabled) Save(t); else { t.NextRunAt = null; store.Save(t); if (t.RunWhenClosed) windows.Unregister(t.Id); Changed?.Invoke(); } }
    public void Delete(ScheduledTask t) { if (t.RunWhenClosed) windows.Unregister(t.Id); store.DeleteTask(t.Id); Changed?.Invoke(); }
    public async ValueTask DisposeAsync() { if (_stop is null) return; await _stop.CancelAsync(); if (_loop is not null) await _loop; _stop = null; _loop = null; }
}
