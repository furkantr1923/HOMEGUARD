using HomeGuard.Scheduler;

namespace HomeGuard.Tests;

public sealed class AutomationTests
{
    private static async Task<(Kit K, HomeAssistantSim S, Dictionary<string, long> Id)> SetupAsync() { var s = new HomeAssistantSim(); await s.StartAsync(); var k = new Kit(true); var (_, d) = await k.ConnectAsync("home_assistant", new() { ["url"] = s.Url }, new() { ["token"] = "sim-token" }); k.Host.Automation.Start(false); return (k, s, d.ToDictionary(x => x.ExternalId!, x => x.Id)); }
    private static AutomationRule Rule(Kit k, string name, RuleDefinition d, bool risk = false, int cooldown = 0) { var r = new AutomationRule { HomeId = k.Home().Id, Name = name, CooldownSeconds = cooldown }; k.Host.Automation.Save(r, d, risk); return r; }
    private static IReadOnlyList<AutomationRun> Runs(Kit k) => k.Host.Store.Runs(null, DateTime.UnixEpoch);

    [Fact(DisplayName = "34-36 Hareket → koridor ışığı; geçmiş kaydı (simülatör)")]
    public async Task Motion()
    {
        var (k, s, id) = await SetupAsync(); await using var _ = k; await using var __ = s; Rule(k, "Koridor", new() { Triggers = [new() { Kind = TriggerKind.MotionDetected, DeviceId = id["binary_sensor.koridor_hareket"] }], Actions = [new() { Kind = ActionKind.DeviceCommand, DeviceId = id["light.koridor"], Command = CommandKind.TurnOn }] });
        await s.SetAsync("binary_sensor.koridor_hareket", "on"); await Kit.Until(() => Runs(k).Count == 1); var run = Runs(k)[0]; Assert.True(run.Success, run.Detail); Assert.True(k.Host.SmartHome.StateOf(id["light.koridor"])!.On); await s.SetAsync("binary_sensor.koridor_hareket", "on"); await Task.Delay(300); Assert.Single(Runs(k)); // still "on" is not a new movement
    }

    [Fact(DisplayName = "Eşik yalnızca aşıldığında tetikler; VE/VEYA koşulları")]
    public async Task ThresholdAndConditions()
    {
        var (k, s, id) = await SetupAsync(); await using var _ = k; await using var __ = s; var t = id["sensor.salon_sicaklik"]; Rule(k, "Sıcak", new() { Triggers = [new() { Kind = TriggerKind.SensorChanged, DeviceId = t, Field = "temperature", Op = Comparison.Greater, Value = "25" }], Conditions = new() { Items = [new() { Kind = ConditionKind.DeviceState, DeviceId = id["lock.kapi"], Field = "on", Value = "true" }], Groups = [new() { Any = true, Items = [new() { Kind = ConditionKind.DeviceState, DeviceId = id["light.salon"], Field = "on", Value = "false" }, new() { Kind = ConditionKind.DeviceState, DeviceId = id["light.salon"], Field = "brightness", Op = Comparison.Greater, Value = "30" }] }] }, Actions = [new() { Kind = ActionKind.Notify, Text = "Sıcak" }] });
        await s.SetAsync("sensor.salon_sicaklik", "24"); await s.SetAsync("sensor.salon_sicaklik", "26"); await Kit.Until(() => Runs(k).Count == 1); await s.SetAsync("sensor.salon_sicaklik", "27"); await Task.Delay(300); Assert.Single(Runs(k)); await s.SetAsync("lock.kapi", "unlocked"); await s.SetAsync("sensor.salon_sicaklik", "20"); await s.SetAsync("sensor.salon_sicaklik", "30"); await Task.Delay(400); Assert.Single(Runs(k)); Assert.Contains(k.Host.Store.Notifications(), n => n.Title == "Sıcak");
    }

    [Fact(DisplayName = "Döngü: birbirini tetikleyen kurallar sonsuza kadar sürmez, zincir sınırı işler")]
    public async Task Loop()
    {
        var (k, s, id) = await SetupAsync(); await using var _ = k; await using var __ = s; var a = id["switch.priz"]; var b = id["light.koridor"]; RuleDefinition D(long from, string v, long to, CommandKind c) => new() { Triggers = [new() { Kind = TriggerKind.StateBecomes, DeviceId = from, Field = "on", Op = Comparison.Equal, Value = v }], Actions = [new() { Kind = ActionKind.DeviceCommand, DeviceId = to, Command = c }] };
        Rule(k, "1", D(a, "true", b, CommandKind.TurnOn)); Rule(k, "2", D(b, "true", a, CommandKind.TurnOff)); Rule(k, "3", D(a, "false", b, CommandKind.TurnOff)); Rule(k, "4", D(b, "false", a, CommandKind.TurnOn)); await s.SetAsync("switch.priz", "on"); await Kit.Until(() => Runs(k).Count > 0); await Task.Delay(3000); var n = Runs(k).Count; await Task.Delay(1500); Assert.Equal(n, Runs(k).Count); Assert.True(n < 14, $"{n}");
        var lamp = k.Host.Registry.Find(b)!; k.Host.Bus.Publish(new EntityStateChanged(lamp, new() { On = false }, new() { On = true }) { ChainDepth = AutomationEngine.MaxChain + 1 }); await Kit.Until(() => Runs(k).Any(r => r.Detail.Contains("zincir")));
    }

    [Fact(DisplayName = "Çevrim, riskli eylem ve eksik tanım kaydedilmez")]
    public async Task Guards()
    {
        var (k, s, id) = await SetupAsync(); await using var _ = k; await using var __ = s; var on = new RuleDefinition { Triggers = [new() { Kind = TriggerKind.InternetDown }], Actions = [new() { Kind = ActionKind.Notify, Text = "x" }] }; var a = Rule(k, "A", on); var b = Rule(k, "B", new() { Triggers = on.Triggers, Actions = [new() { Kind = ActionKind.RunAutomation, RuleId = a.Id }] }); var e = Assert.Throws<InvalidOperationException>(() => k.Host.Automation.Save(a, new() { Triggers = on.Triggers, Actions = [new() { Kind = ActionKind.RunAutomation, RuleId = b.Id }] }, false)); Assert.Contains("A → B → A", e.Message);
        var unlock = new RuleDefinition { Triggers = on.Triggers, Actions = [new() { Kind = ActionKind.DeviceCommand, DeviceId = id["lock.kapi"], Command = CommandKind.Unlock }] }; Assert.Throws<InvalidOperationException>(() => Rule(k, "Kilit", unlock)); var r = Rule(k, "Kilit", unlock, true); Assert.True(r.RiskAccepted); r.RiskAccepted = false; k.Host.Store.Save(r); k.Host.Automation.Reload(); var run = await k.Host.Automation.RunNowAsync(r.Id, "t"); Assert.False(run!.Success); Assert.True(k.Host.SmartHome.StateOf(id["lock.kapi"])!.On);
        Assert.Throws<InvalidOperationException>(() => Rule(k, "Boş", new())); Assert.Throws<InvalidOperationException>(() => Rule(k, "Renk", new() { Triggers = on.Triggers, Actions = [new() { Kind = ActionKind.DeviceCommand, DeviceId = id["switch.priz"], Command = CommandKind.SetColor, Text = "#FF0000" }] }));
    }

    [Fact(DisplayName = "Saat tetikleyicisi, bekleme süresi, sigorta ve durdurma")]
    public async Task TimeCooldownFuse()
    {
        await using var k = new Kit(); k.Home(); k.Host.Automation.Start(false); var now = k.Clock.Now; var r = Rule(k, "Saat", new() { Triggers = [new() { Kind = TriggerKind.Time, TimeMinutes = now.Hour * 60 + now.Minute }], Actions = [new() { Kind = ActionKind.Notify, Text = "x" }] }); k.Host.Automation.Tick(); k.Host.Automation.Tick(); await Kit.Until(() => Runs(k).Count == 1); await Task.Delay(100); Assert.Single(Runs(k));
        var net = Rule(k, "Net", new() { Triggers = [new() { Kind = TriggerKind.InternetDown }], Actions = [new() { Kind = ActionKind.Notify, Text = "n" }] }, cooldown: 60); int N() => Runs(k).Count(x => x.RuleId == net.Id); k.Host.Bus.Publish(new InternetChanged(false)); await Kit.Until(() => N() == 1); k.Host.Bus.Publish(new InternetChanged(false)); await Task.Delay(150); Assert.Equal(1, N()); k.Host.Automation.SetEnabled(net, false); k.Clock.Advance(TimeSpan.FromMinutes(2)); k.Host.Bus.Publish(new InternetChanged(false)); await Task.Delay(150); Assert.Equal(1, N());
        net.CooldownSeconds = 0; k.Host.Automation.SetEnabled(net, true); for (var i = 0; i < 25; i++) { var before = N(); k.Host.Bus.Publish(new InternetChanged(false)); try { await Kit.Until(() => N() > before, 1500); } catch (TimeoutException) { break; } } Assert.False(k.Host.Store.Rules().First(x => x.Id == net.Id).Enabled); Assert.Contains(k.Host.Store.Notifications(), x => x.Kind == NotificationKind.AutomationError);
    }

    [Fact(DisplayName = "37 Zamanlanmış görevler: sonraki çalışma, yürütme, Windows kaydı")]
    public async Task Scheduling()
    {
        var wed = new DateTime(2026, 12, 30, 12, 0, 0, DateTimeKind.Local); DateTime? Next(ScheduledTask t) => Schedule.Next(t, wed); Assert.Equal(wed.Date.AddDays(1).AddHours(7), Next(new() { Recurrence = Recurrence.Daily, TimeOfDayMinutes = 420 })); Assert.Equal(wed.Date.AddDays(5).AddHours(7), Next(new() { Recurrence = Recurrence.Weekly, Days = 1, TimeOfDayMinutes = 420 })); Assert.Null(Next(new() { Recurrence = Recurrence.Once, OnceAt = wed.AddDays(-1).ToUniversalTime() }));
        await using var k = new Kit(); k.Home(); var t = new ScheduledTask { Name = "Yedek", Kind = TaskKind.Backup, Recurrence = Recurrence.Interval, IntervalMinutes = 30, RunWhenClosed = true }; k.Host.Scheduler.Save(t); Assert.Contains(t.Id, k.Tasks.Ids); k.Clock.Advance(TimeSpan.FromHours(1)); await k.Host.Scheduler.RunDueAsync(default); Assert.Single(k.Host.Backups.List()); Assert.Contains("Yedek alındı", k.Host.Store.Tasks()[0].LastOutcome); await k.Host.Scheduler.RunDueAsync(default); Assert.Single(k.Host.Backups.List()); Assert.Equal(0, await k.Host.RunTaskHeadlessAsync(t.Id, default)); k.Host.Scheduler.Delete(t); Assert.Empty(k.Tasks.Ids);
        var xml = WindowsTasks.Xml(new() { Id = 5, Name = "A & <B>", Recurrence = Recurrence.Weekly, Days = 3, TimeOfDayMinutes = 60 }, @"C:\Program Files\HomeGuard\HomeGuard.exe", wed); Assert.Contains("--run-task 5", xml); Assert.Contains("<Monday/><Tuesday/>", xml); System.Xml.Linq.XDocument.Parse(xml[(xml.IndexOf("?>") + 2)..]);
        var bad = new ScheduledTask { Name = "Hız", Kind = TaskKind.SpeedTest, Recurrence = Recurrence.Daily }; k.Host.Scheduler.Save(bad); await k.Host.Scheduler.RunAsync(bad, default); Assert.StartsWith("Başarısız", bad.LastOutcome); // no consent, no external traffic
    }
}
