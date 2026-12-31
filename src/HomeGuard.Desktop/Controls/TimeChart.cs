using System.Globalization;
using System.Windows.Input;
using System.Windows.Media;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;

namespace HomeGuard.Desktop.Controls;

/// <param name="Points">null değer: ölçüm yok; çizgi o noktada kesilir, araya değer uydurulmaz.</param>
public sealed record ChartSeries(string Name, IReadOnlyList<(DateTime At, double? Value)> Points);

/// <summary>Gerçek ölçümler için zaman çizgisi. Veri yoksa bunu açıkça yazar.</summary>
public sealed class TimeChart : FrameworkElement
{
    private static FrameworkPropertyMetadata M(object? d = null) => new(d, FrameworkPropertyMetadataOptions.AffectsRender);
    public static readonly DependencyProperty SeriesProperty = DependencyProperty.Register(nameof(Series), typeof(IReadOnlyList<ChartSeries>), typeof(TimeChart), M());
    public static readonly DependencyProperty UnitProperty = DependencyProperty.Register(nameof(Unit), typeof(string), typeof(TimeChart), M("ms"));
    public static readonly DependencyProperty FromProperty = DependencyProperty.Register(nameof(From), typeof(DateTime), typeof(TimeChart), M(default(DateTime)));
    public static readonly DependencyProperty ToProperty = DependencyProperty.Register(nameof(To), typeof(DateTime), typeof(TimeChart), M(default(DateTime)));
    public static readonly DependencyProperty EmptyTextProperty = DependencyProperty.Register(nameof(EmptyText), typeof(string), typeof(TimeChart), M(""));
    public static readonly DependencyProperty CompactProperty = DependencyProperty.Register(nameof(Compact), typeof(bool), typeof(TimeChart), M(false));
    public IReadOnlyList<ChartSeries>? Series { get => (IReadOnlyList<ChartSeries>?)GetValue(SeriesProperty); set => SetValue(SeriesProperty, value); }
    public string Unit { get => (string)GetValue(UnitProperty); set => SetValue(UnitProperty, value); } public DateTime From { get => (DateTime)GetValue(FromProperty); set => SetValue(FromProperty, value); } public DateTime To { get => (DateTime)GetValue(ToProperty); set => SetValue(ToProperty, value); }
    public string EmptyText { get => (string)GetValue(EmptyTextProperty); set => SetValue(EmptyTextProperty, value); } public bool Compact { get => (bool)GetValue(CompactProperty); set => SetValue(CompactProperty, value); }
    private static readonly string[] Dark = ["#8EA2FF", "#FFC46B", "#5FD0A0", "#F28BB4"], Light = ["#4657CF", "#B86E00", "#14774F", "#A83A6C"];
    private double? _hover; private Rect _plot;
    public TimeChart() { ClipToBounds = true; Unloaded += (_, _) => Look.Changed -= InvalidateVisual; Loaded += (_, _) => { Look.Changed -= InvalidateVisual; Look.Changed += InvalidateVisual; }; }
    private Brush R(string key) => (Brush)FindResource(key);
    public static Brush SeriesBrush(int i) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString((Look.IsLight ? Light : Dark)[i % 4])); b.Freeze(); return b; }
    private FormattedText T(string s, double size, Brush b, bool bold = false) => new(s, L.Culture, System.Windows.FlowDirection.LeftToRight, new Typeface((FontFamily)FindResource("AppFont"), FontStyles.Normal, bold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal), size, b, VisualTreeHelper.GetDpi(this).PixelsPerDip);
    private static double Nice(double v) { if (v <= 0) return 1; var p = Math.Pow(10, Math.Floor(Math.Log10(v))); foreach (var m in new[] { 1, 2, 4, 5, 8, 10.0 }) if (v <= m * p) return m * p; return v; }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize)); if (ActualWidth < 40 || ActualHeight < 30) return; var series = Series ?? []; var values = series.SelectMany(s => s.Points).Where(p => p.Value is not null).Select(p => p.Value!.Value).ToList(); var muted = R("Muted");
        if (values.Count == 0) { var t = T(!string.IsNullOrEmpty(EmptyText) ? EmptyText : L.T("Bu aralıkta ölçüm yok"), 13, muted); t.MaxTextWidth = ActualWidth - 20; t.TextAlignment = TextAlignment.Center; dc.DrawText(t, new Point(10, (ActualHeight - t.Height) / 2)); return; }
        var from = From == default ? series.Where(s => s.Points.Count > 0).Min(s => s.Points[0].At) : From; var to = To == default ? series.Where(s => s.Points.Count > 0).Max(s => s.Points[^1].At) : To; var span = Math.Max(1, (to - from).TotalSeconds); var max = Unit?.StartsWith('%') == true && values.Max() <= 100 ? 100 : Nice(values.Max() * 1.02); double top = 4, left = Compact ? 0 : 40, bottom = Compact ? 0 : 22;
        if (!Compact && series.Count > 1) { double x = left; for (var i = 0; i < series.Count; i++) { var n = T(series[i].Name, 12, muted); dc.DrawRoundedRectangle(SeriesBrush(i), null, new Rect(x, 6, 12, 3), 1.5, 1.5); dc.DrawText(n, new Point(x + 18, 0)); x += n.Width + 36; } top = 26; }
        _plot = new Rect(left, top, Math.Max(10, ActualWidth - left - 4), Math.Max(10, ActualHeight - top - bottom)); double X(DateTime d) => _plot.Left + Math.Clamp((d - from).TotalSeconds / span, 0, 1) * _plot.Width; double Y(double v) => _plot.Bottom - v / max * _plot.Height;
        if (!Compact)
        {
            for (var i = 0; i <= 4; i++) { var v = max * i / 4; var y = Math.Round(Y(v)) + .5; dc.DrawLine(new Pen(R(i == 0 ? "Border" : "GridLine"), 1), new Point(_plot.Left, y), new Point(_plot.Right, y)); var t = T(v.ToString("0.#", L.Culture), 11, muted); dc.DrawText(t, new Point(left - 8 - t.Width, y - t.Height / 2)); }
            var ticks = Math.Clamp((int)(_plot.Width / 110), 2, 8); for (var i = 0; i <= ticks; i++) { var at = from.AddSeconds(span * i / ticks); var t = T(at.ToLocalTime().ToString(span > 172800 ? "d MMM" : "HH:mm", L.Culture), 11, muted); dc.DrawText(t, new Point(Math.Clamp(X(at) - t.Width / 2, _plot.Left, _plot.Right - t.Width), _plot.Bottom + 6)); }
        }
        for (var i = 0; i < series.Count; i++)
        {
            var brush = SeriesBrush(i); var line = new StreamGeometry(); var dots = new List<Point>();
            using (var g = line.Open()) { var open = false; Point last = default; var run = 0; foreach (var (at, v) in series[i].Points) { if (v is null) { if (open && run == 1) dots.Add(last); open = false; continue; } var p = new Point(X(at), Y(v.Value)); if (!open) { g.BeginFigure(p, false, false); open = true; run = 1; } else { g.LineTo(p, true, true); run++; } last = p; } if (open && run == 1) dots.Add(last); }
            line.Freeze(); dc.DrawGeometry(null, new Pen(brush, 2) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, line); foreach (var p in dots) dc.DrawEllipse(brush, null, p, 2, 2);
        }
        if (_hover is not { } hx || Compact) return; var when = from.AddSeconds((hx - _plot.Left) / _plot.Width * span); var rows = new List<(Brush B, string S)>(); DateTime? shown = null;
        for (var i = 0; i < series.Count; i++) { var near = series[i].Points.Where(p => p.Value is not null).OrderBy(p => Math.Abs((p.At - when).Ticks)).FirstOrDefault(); if (near.Value is null || Math.Abs((near.At - when).TotalSeconds) > span / 15) continue; shown ??= near.At; rows.Add((SeriesBrush(i), $"{series[i].Name}: {near.Value.Value.ToString("0.#", L.Culture)} {Unit}")); dc.DrawEllipse(SeriesBrush(i), new Pen(R("Surface"), 2), new Point(X(near.At), Y(near.Value.Value)), 4.5, 4.5); }
        if (rows.Count == 0) return; dc.DrawLine(new Pen(R("BorderStrong"), 1), new Point(X(shown!.Value), _plot.Top), new Point(X(shown.Value), _plot.Bottom)); var head = T(shown.Value.ToLocalTime().ToString("d MMM HH:mm", L.Culture), 12, muted); var body = rows.Select(r => (r.B, T: T(r.S, 12.5, R("Text"), true))).ToList(); double w = Math.Max(head.Width, body.Max(b => b.T.Width) + 14) + 24, h = 14 + head.Height + body.Sum(b => b.T.Height + 4), bx = hx + 14 + w > ActualWidth ? hx - 14 - w : hx + 14, by = _plot.Top + 4;
        dc.DrawRoundedRectangle(R("Raised"), new Pen(R("BorderStrong"), 1), new Rect(Math.Max(0, bx), by, w, h), 8, 8); dc.DrawText(head, new Point(Math.Max(0, bx) + 12, by + 7)); var ty = by + 10 + head.Height; foreach (var (b, t) in body) { dc.DrawEllipse(b, null, new Point(Math.Max(0, bx) + 16, ty + t.Height / 2), 4, 4); dc.DrawText(t, new Point(Math.Max(0, bx) + 26, ty)); ty += t.Height + 4; }
    }
    protected override void OnMouseMove(MouseEventArgs e) { var p = e.GetPosition(this); double? h = _plot.Contains(p) ? p.X : null; if (h != _hover) { _hover = h; InvalidateVisual(); } }
    protected override void OnMouseLeave(MouseEventArgs e) { _hover = null; InvalidateVisual(); }
}
