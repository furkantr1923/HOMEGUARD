using System.Globalization;
using System.Windows.Data;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using HomeGuard.Desktop.Controls;
using HomeGuard.Security;
using Binding = System.Windows.Data.Binding;

namespace HomeGuard.Desktop.Infrastructure;

public abstract class ConverterBase : MarkupExtension, IValueConverter
{
    public override object ProvideValue(IServiceProvider serviceProvider) => this;
    public abstract object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture);
    public virtual object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>True / dolu / sıfır olmayan = görünür. "not" parametresi tersine çevirir.</summary>
public sealed class Show : ConverterBase
{
    public static bool On(object? value) => value switch { null => false, bool b => b, string s => s.Length > 0, int n => n != 0, System.Collections.ICollection c => c.Count > 0, _ => true };
    public override object Convert(object? value, Type t, object? parameter, CultureInfo c) => On(value) ^ (parameter as string == "not") ? Visibility.Visible : Visibility.Collapsed;
}
public sealed class Not : ConverterBase { public override object Convert(object? v, Type t, object? p, CultureInfo c) => !Show.On(v); public override object ConvertBack(object? v, Type t, object? p, CultureInfo c) => v is not true; }
public sealed class Label : ConverterBase { public override object Convert(object? v, Type t, object? p, CultureInfo c) => v is string s ? s switch { "off" => L.T("Kapalı"), "heat" => L.T("Isıtma"), "cool" => L.T("Soğutma"), "heat_cool" => L.T("Isıt / soğut"), "auto" => L.T("Otomatik"), _ => L.T(s) } : Labels.Of(v); }
public sealed class EqualsParam : ConverterBase
{
    public override object Convert(object? value, Type t, object? p, CultureInfo c) => value?.ToString() == p?.ToString();
    public override object? ConvertBack(object? value, Type t, object? p, CultureInfo c) => value is true ? (t.IsEnum ? Enum.Parse(t, p!.ToString()!) : System.Convert.ChangeType(p, t, CultureInfo.InvariantCulture)) : Binding.DoNothing;
}
/// <summary>Parametredeki değerlerden biriyse görünür ("A|B").</summary>
public sealed class ShowIf : ConverterBase { public override object Convert(object? v, Type t, object? p, CultureInfo c) => (p?.ToString() ?? "").Split('|').Contains(v?.ToString()) ? Visibility.Visible : Visibility.Collapsed; }

public sealed class Tones : ConverterBase
{
    public static Tone Of(object? v) => v switch
    {
        DeviceStatus.Online or LinkState.Connected or CommandOutcome.Confirmed or SupportLevel.Controllable or CheckState.Pass or true => Tone.Good,
        LinkState.Connecting or SupportLevel.Monitorable or SupportLevel.Discovered or CheckState.Info => Tone.Info,
        CommandOutcome.Unconfirmed or SupportLevel.NotConfigured or SupportLevel.Partial or Severity.Warning or CheckState.Warning or LinkState.CertificateNotTrusted => Tone.Warn,
        CommandOutcome.Failed or LinkState.AuthenticationFailed or Severity.Critical or CheckState.Fail or false => Tone.Bad, LinkState.Disconnected => Tone.Warn, _ => Tone.Neutral
    };
    public override object Convert(object? v, Type t, object? p, CultureInfo c) => Of(v);
}
/// <summary>Durum rengi fırçası (kaynak adıyla; tema değişince sayfa yenilenir).</summary>
public sealed class ToneBrush : ConverterBase { public override object Convert(object? v, Type t, object? p, CultureInfo c) => Application.Current.FindResource((v is Tone x ? x : Tones.Of(v)) switch { Tone.Good => "Good", Tone.Warn => "Warn", Tone.Bad => "Danger", Tone.Info => "Info", _ => "Faint" }); }
public sealed class HexBrush : ConverterBase { public override object Convert(object? v, Type t, object? p, CultureInfo c) { try { var x = (Color)ColorConverter.ConvertFromString(v as string ?? "#8EA2FF"); if (p is string a) x.A = byte.Parse(a, CultureInfo.InvariantCulture); var b = new SolidColorBrush(x); b.Freeze(); return b; } catch (FormatException) { return Brushes.Gray; } } }
public sealed class LocalTime : ConverterBase
{
    public static string Text(DateTime? utc, string? format = null)
    {
        if (utc is null) return "—"; var at = utc.Value.ToLocalTime(); if (format is not null) return at.ToString(format, L.Culture); var today = DateTime.Today;
        return at.Date == today ? at.ToString("HH:mm", L.Culture) : at.Date == today.AddDays(-1) ? L.T("dün {0}", at.ToString("HH:mm")) : at.ToString(at.Year == today.Year ? "d MMM HH:mm" : "d MMM yyyy", L.Culture);
    }
    public override object Convert(object? v, Type t, object? p, CultureInfo c) => Text(v as DateTime?, p as string);
}
public sealed class BytesText : ConverterBase { public static string Of(long b) => b >= 1L << 30 ? $"{(b / (double)(1L << 30)).ToString("0.0", L.Culture)} GB" : b >= 1 << 20 ? $"{(b / (double)(1 << 20)).ToString("0.0", L.Culture)} MB" : $"{Math.Max(1, b / 1024)} KB"; public override object Convert(object? v, Type t, object? p, CultureInfo c) => v is long b ? b == 0 ? "—" : Of(b) : ""; }
public sealed class BytesToImage : ConverterBase
{
    public override object? Convert(object? v, Type t, object? p, CultureInfo c)
    {
        if (v is not byte[] { Length: > 0 } data) return null;
        try { var i = new BitmapImage(); i.BeginInit(); i.CacheOption = BitmapCacheOption.OnLoad; i.StreamSource = new MemoryStream(data); i.EndInit(); i.Freeze(); return i; } catch (Exception e) when (e is NotSupportedException or FileFormatException or IOException) { return null; }
    }
}
public sealed class KindIcon : ConverterBase
{
    public static string Of(DeviceKind k) => k switch
    {
        DeviceKind.Router => "Router", DeviceKind.AccessPoint => "Wifi", DeviceKind.Computer => "Laptop", DeviceKind.Server => "Server", DeviceKind.Nas => "HardDrive", DeviceKind.Phone => "Smartphone", DeviceKind.Tablet => "Tablet", DeviceKind.Printer => "Printer", DeviceKind.Tv => "Tv", DeviceKind.MediaPlayer => "Speaker", DeviceKind.GameConsole => "Gamepad2", DeviceKind.Camera => "Cctv",
        DeviceKind.Light => "Lightbulb", DeviceKind.Plug => "Plug", DeviceKind.Switch => "ToggleRight", DeviceKind.Sensor => "Thermometer", DeviceKind.BinarySensor => "Activity", DeviceKind.Climate => "Heater", DeviceKind.Cover => "Blinds", DeviceKind.Fan => "Fan", DeviceKind.Lock => "Lock", DeviceKind.Hub => "Hexagon", DeviceKind.IoT => "Cpu", DeviceKind.Other => "Box", _ => "CircleHelp"
    };
    public override object Convert(object? v, Type t, object? p, CultureInfo c) => v is DeviceKind k ? Of(k) : "CircleHelp";
}
