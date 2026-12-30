using System.Globalization;
using System.Text.Json;
using HomeGuard.Core;

namespace HomeGuard.Automation;

public enum TriggerKind { Time, DeviceOnline, DeviceOffline, SensorChanged, MotionDetected, StateBecomes, InternetDown, InternetUp, CameraMotion }
public enum ConditionKind { DeviceState, DeviceOnline, TimeRange, Internet }
public enum ActionKind { DeviceCommand, GroupCommand, Notify, RunAutomation, ServiceCall, Wait }
public enum Comparison { Equal, NotEqual, Greater, GreaterOrEqual, Less, LessOrEqual, Changed }

public sealed class TriggerDef { public TriggerKind Kind { get; set; } public int TimeMinutes { get; set; } = 19 * 60; public int Days { get; set; } = 127; public long? DeviceId { get; set; } public string Field { get; set; } = "value"; public Comparison Op { get; set; } = Comparison.Changed; public string Value { get; set; } = ""; }
public sealed class ConditionDef { public ConditionKind Kind { get; set; } public long? DeviceId { get; set; } public string Field { get; set; } = "on"; public Comparison Op { get; set; } = Comparison.Equal; public string Value { get; set; } = "true"; public int FromMinutes { get; set; } = 18 * 60; public int ToMinutes { get; set; } = 23 * 60; public int Days { get; set; } = 127; }
/// <summary>VE/VEYA grubu; gruplar iç içe konabilir.</summary>
public sealed class ConditionGroup { public bool Any { get; set; } public List<ConditionDef> Items { get; set; } = []; public List<ConditionGroup> Groups { get; set; } = []; public bool IsEmpty => Items.Count == 0 && Groups.All(g => g.IsEmpty); public IEnumerable<ConditionDef> Flatten() => Items.Concat(Groups.SelectMany(g => g.Flatten())); }
public sealed class ActionDef
{
    public ActionKind Kind { get; set; } public long? DeviceId { get; set; } public long? GroupId { get; set; } public CommandKind Command { get; set; } public double? Number { get; set; } public string Text { get; set; } = "";
    public string Message { get; set; } = ""; public long? RuleId { get; set; } public long? IntegrationId { get; set; } public int WaitSeconds { get; set; } = 5;
    public DeviceCommand ToCommand() => new(Command, Number, Text.Length > 0 ? Text : null);
}
public sealed class RuleDefinition
{
    public List<TriggerDef> Triggers { get; set; } = []; public ConditionGroup Conditions { get; set; } = new(); public List<ActionDef> Actions { get; set; } = [];
    public string ToJson() => JsonSerializer.Serialize(this, SettingsService.Json);
    public static RuleDefinition Parse(string json) { try { return JsonSerializer.Deserialize<RuleDefinition>(json, SettingsService.Json) ?? new(); } catch (JsonException) { return new(); } }
}

public static class Compare
{
    public static bool Holds(object? actual, Comparison op, string expected)
    {
        if (actual is null) return false;
        if (actual is bool b) { var want = expected.Trim().ToLowerInvariant() is "true" or "1" or "on" or "açık" or "evet"; return op == Comparison.NotEqual ? b != want : op == Comparison.Equal && b == want; }
        if (actual is double d && double.TryParse(expected.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var e))
            return op switch { Comparison.Equal => Math.Abs(d - e) < 1e-6, Comparison.NotEqual => Math.Abs(d - e) >= 1e-6, Comparison.Greater => d > e, Comparison.GreaterOrEqual => d >= e, Comparison.Less => d < e, Comparison.LessOrEqual => d <= e, _ => false };
        var same = string.Equals(actual.ToString(), expected.Trim(), StringComparison.OrdinalIgnoreCase); return op == Comparison.NotEqual ? !same : op == Comparison.Equal && same;
    }
    public static bool InDays(int mask, DayOfWeek day) => (mask & (1 << (((int)day + 6) % 7))) != 0;
    /// <summary>Gece yarısını geçen aralıklar da desteklenir (22:00–06:00).</summary>
    public static bool InRange(int from, int to, int minute) => from <= to ? minute >= from && minute < to : minute >= from || minute < to;
}

/// <summary>Kuralın okunur anlatımı, tutarlılık denetimi ve risk listesi.</summary>
public static class RuleInspector
{
    private static string Time(int m) => $"{m / 60:00}:{m % 60:00}";
    public static string DaysText(int mask) => mask switch { 127 => L.T("her gün"), 31 => L.T("hafta içi"), 96 => L.T("hafta sonu"), _ => string.Join(", ", new[] { "Pzt", "Sal", "Çar", "Per", "Cum", "Cmt", "Paz" }.Where((_, i) => (mask & (1 << i)) != 0).Select(L.T)) };
    private static string Op(Comparison c) => c switch { Comparison.Equal => "=", Comparison.NotEqual => "≠", Comparison.Greater => ">", Comparison.GreaterOrEqual => "≥", Comparison.Less => "<", Comparison.LessOrEqual => "≤", _ => L.T("değişti") };
    public static string FieldName(string f) => L.T(f switch { "on" => "açık/etkin", "value" => "değer", "brightness" => "parlaklık", "temperature" => "sıcaklık", "target" => "hedef sıcaklık", "humidity" => "nem", "position" => "konum", "power" => "güç (W)", "energy" => "enerji (kWh)", "battery" => "pil (%)", "mode" => "mod", "available" => "erişilebilir", _ => f });
    private static string ValueText(string field, string v) => field is "on" or "available" ? v == "true" ? L.T("evet") : L.T("hayır") : v;

    public static string Describe(TriggerDef t, Func<long?, string> device) => t.Kind switch
    {
        TriggerKind.Time => L.T("Saat {0} ({1})", Time(t.TimeMinutes), DaysText(t.Days)), TriggerKind.DeviceOnline => L.T("{0} çevrimiçi olduğunda", device(t.DeviceId)), TriggerKind.DeviceOffline => L.T("{0} çevrimdışı olduğunda", device(t.DeviceId)),
        TriggerKind.SensorChanged => t.Op == Comparison.Changed ? L.T("{0} değeri değiştiğinde", device(t.DeviceId)) : L.T("{0} {1} {2} {3} olduğunda", device(t.DeviceId), FieldName(t.Field), Op(t.Op), t.Value), TriggerKind.MotionDetected => L.T("{0} hareket algıladığında", device(t.DeviceId)),
        TriggerKind.StateBecomes => L.T("{0}: {1} {2} {3} olduğunda", device(t.DeviceId), FieldName(t.Field), Op(t.Op == Comparison.Changed ? Comparison.Equal : t.Op), ValueText(t.Field, t.Value)), TriggerKind.InternetDown => L.T("İnternet kesildiğinde"), TriggerKind.InternetUp => L.T("İnternet geri geldiğinde"), _ => L.T("Bir kamera hareket bildirdiğinde")
    };
    public static string Describe(ConditionDef c, Func<long?, string> device) => c.Kind switch { ConditionKind.TimeRange => L.T("saat {0}–{1} arası, {2}", Time(c.FromMinutes), Time(c.ToMinutes), DaysText(c.Days)), ConditionKind.Internet => c.Value == "true" ? L.T("internet varsa") : L.T("internet yoksa"), ConditionKind.DeviceOnline => c.Value == "true" ? L.T("{0} çevrimiçiyse", device(c.DeviceId)) : L.T("{0} çevrimdışıysa", device(c.DeviceId)), _ => $"{device(c.DeviceId)}: {FieldName(c.Field)} {Op(c.Op)} {ValueText(c.Field, c.Value)}" };
    public static string Describe(ConditionGroup g, Func<long?, string> device) => g.IsEmpty ? L.T("Koşul yok") : string.Join(g.Any ? L.T(" VEYA ") : L.T(" VE "), g.Items.Select(i => Describe(i, device)).Concat(g.Groups.Where(x => !x.IsEmpty).Select(x => $"({Describe(x, device)})")));
    public static string Describe(ActionDef a, Func<long?, string> device, Func<long?, string> group, Func<long?, string> rule) => a.Kind switch { ActionKind.DeviceCommand => $"{device(a.DeviceId)}: {a.ToCommand()}", ActionKind.GroupCommand => L.T("Grup {0}: {1}", group(a.GroupId), a.ToCommand()), ActionKind.Notify => L.T("Bildirim gönder: {0}", a.Text), ActionKind.RunAutomation => L.T("Otomasyon çalıştır: {0}", rule(a.RuleId)), ActionKind.ServiceCall => L.T("Servis çağrısı: {0}", a.Text), _ => L.T("{0} sn bekle", a.WaitSeconds) };

    public static IReadOnlyList<string> Problems(AutomationRule rule, RuleDefinition d, IReadOnlyList<AutomationRule> all, Func<long, Device?> device)
    {
        var p = new List<string>();
        if (string.IsNullOrWhiteSpace(rule.Name)) p.Add(L.T("Otomasyona bir ad verin."));
        if (d.Triggers.Count == 0) p.Add(L.T("En az bir tetikleyici ekleyin.")); if (d.Actions.Count == 0) p.Add(L.T("En az bir eylem ekleyin."));
        foreach (var t in d.Triggers) { if (t.Kind is TriggerKind.DeviceOnline or TriggerKind.DeviceOffline or TriggerKind.SensorChanged or TriggerKind.MotionDetected or TriggerKind.StateBecomes && (t.DeviceId is not { } id || device(id) is null)) p.Add(L.T("Tetikleyicide cihaz seçin.")); if (t.Kind == TriggerKind.Time && t.Days == 0) p.Add(L.T("Saat tetikleyicisi için en az bir gün seçin.")); }
        foreach (var c in d.Conditions.Flatten()) if (c.Kind is ConditionKind.DeviceState or ConditionKind.DeviceOnline && (c.DeviceId is not { } id || device(id) is null)) p.Add(L.T("Koşulda cihaz seçin."));
        foreach (var a in d.Actions)
        {
            if (a.Kind == ActionKind.DeviceCommand) { if (a.DeviceId is not { } id || device(id) is not { } target) p.Add(L.T("Eylemde cihaz seçin.")); else if ((target.Capabilities & a.ToCommand().Requires) == 0) p.Add(L.T("{0} “{1}” komutunu desteklemiyor.", target.DisplayName, Labels.Of(a.Command))); }
            if (a.Kind == ActionKind.GroupCommand && a.GroupId is null) p.Add(L.T("Eylemde grup seçin.")); if (a.Kind == ActionKind.Notify && a.Text.Trim().Length == 0) p.Add(L.T("Bildirim başlığı yazın.")); if (a.Kind == ActionKind.RunAutomation && a.RuleId is null) p.Add(L.T("Çalıştırılacak otomasyonu seçin."));
            if (a.Kind == ActionKind.ServiceCall && (a.IntegrationId is null || a.Text.Trim().Length == 0)) p.Add(L.T("Servis çağrısı için entegrasyon ve topic/servis adı girin.")); if (a.Kind == ActionKind.Wait && a.WaitSeconds is < 1 or > 3600) p.Add(L.T("Bekleme 1 ile 3600 saniye arasında olmalı."));
        }
        if (Cycle(rule, d, all) is { } cycle) p.Add(L.T("Otomasyonlar birbirini sonsuza kadar çağırır: {0}", cycle));
        return [.. p.Distinct()];
    }

    /// <summary>"Otomasyon çalıştır" zincirinde bu kurala geri dönen yol varsa adlarını döndürür.</summary>
    public static string? Cycle(AutomationRule rule, RuleDefinition d, IReadOnlyList<AutomationRule> all)
    {
        IEnumerable<long> Next(long id) => (id == rule.Id ? d : all.FirstOrDefault(r => r.Id == id) is { } r ? RuleDefinition.Parse(r.DefinitionJson) : new()).Actions.Where(a => a.Kind == ActionKind.RunAutomation && a.RuleId is not null).Select(a => a.RuleId!.Value);
        if (rule.Id == 0) return null; // nothing can point back at a rule that does not exist yet
        var path = new Stack<long>(); var seen = new HashSet<long>();
        bool Walk(long id) { path.Push(id); foreach (var n in Next(id)) { if (n == rule.Id) { path.Push(n); return true; } if (seen.Add(n) && Walk(n)) return true; } path.Pop(); return false; }
        return Walk(rule.Id) ? string.Join(" → ", path.Reverse().Select(i => i == rule.Id ? rule.Name : all.FirstOrDefault(r => r.Id == i)?.Name ?? "?")) : null;
    }

    public static IReadOnlyList<string> Risks(RuleDefinition d, Func<long, Device?> device, Func<long, IReadOnlyList<Device>> group)
    {
        var r = new List<string>();
        foreach (var a in d.Actions)
        {
            var c = a.ToCommand(); var targets = a.Kind == ActionKind.DeviceCommand && a.DeviceId is { } id && device(id) is { } one ? [one] : a.Kind == ActionKind.GroupCommand && a.GroupId is { } g ? group(g) : [];
            foreach (var t in targets.Where(t => c.IsRisky(t.Kind))) r.Add(L.T("{0} ({1}) kendiliğinden “{2}” komutunu alacak.", t.DisplayName, Labels.Of(t.Kind), c));
            if (a.Kind == ActionKind.ServiceCall) r.Add(L.T("“{0}” servis çağrısının etkisi HomeGuard tarafından bilinemez.", a.Text));
        }
        return [.. r.Distinct()];
    }
    /// <summary>Kuralın kendi değiştirdiği cihazı dinlemesi hata değildir ama döngü eğilimi taşır; kullanıcı uyarılır.</summary>
    public static bool ListensToItself(RuleDefinition d) => d.Triggers.Any(t => t.DeviceId is not null && d.Actions.Any(a => a.Kind == ActionKind.DeviceCommand && a.DeviceId == t.DeviceId));
}
