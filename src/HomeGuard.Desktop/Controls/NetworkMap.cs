using System.Windows.Input;
using System.Windows.Media;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;

namespace HomeGuard.Desktop.Controls;

public sealed record MapNode(long Id, string Name, string Detail, string Icon, DeviceStatus Status, string Group, bool Known);

/// <summary>
/// İnternet → router → odalar → cihazlar. Hangi cihazın hangi kabloyla bağlı olduğu yerel ağdan anlaşılamaz; bu yüzden harita fiziksel
/// topolojiyi değil, kullanıcının oda düzenini gösterir ve bunu ekranda belirtir.
/// </summary>
public sealed class NetworkMap : FrameworkElement
{
    private static FrameworkPropertyMetadata M(object? d = null) => new(d, FrameworkPropertyMetadataOptions.AffectsRender);
    public static readonly DependencyProperty NodesProperty = DependencyProperty.Register(nameof(Nodes), typeof(IReadOnlyList<MapNode>), typeof(NetworkMap), M()); public static readonly DependencyProperty RouterProperty = DependencyProperty.Register(nameof(Router), typeof(MapNode), typeof(NetworkMap), M()); public static readonly DependencyProperty InternetUpProperty = DependencyProperty.Register(nameof(InternetUp), typeof(bool?), typeof(NetworkMap), M()); public static readonly DependencyProperty SelectedIdProperty = DependencyProperty.Register(nameof(SelectedId), typeof(long), typeof(NetworkMap), M(0L)); public static readonly DependencyProperty SelectCommandProperty = DependencyProperty.Register(nameof(SelectCommand), typeof(ICommand), typeof(NetworkMap));
    public IReadOnlyList<MapNode>? Nodes { get => (IReadOnlyList<MapNode>?)GetValue(NodesProperty); set => SetValue(NodesProperty, value); } public MapNode? Router { get => (MapNode?)GetValue(RouterProperty); set => SetValue(RouterProperty, value); } public bool? InternetUp { get => (bool?)GetValue(InternetUpProperty); set => SetValue(InternetUpProperty, value); } public long SelectedId { get => (long)GetValue(SelectedIdProperty); set => SetValue(SelectedIdProperty, value); } public ICommand? SelectCommand { get => (ICommand?)GetValue(SelectCommandProperty); set => SetValue(SelectCommandProperty, value); }
    private readonly List<(long Id, Rect Area)> _hits = []; private long _hover;
    public NetworkMap() { Loaded += (_, _) => { Look.Changed -= InvalidateVisual; Look.Changed += InvalidateVisual; }; Unloaded += (_, _) => Look.Changed -= InvalidateVisual; }
    private Brush R(string k) => (Brush)FindResource(k); private static Geometry? G(string k) => Application.Current.TryFindResource("Icon." + k) as Geometry;
    private FormattedText T(string s, double size, Brush b, double max, bool bold = false) => new(s, L.Culture, System.Windows.FlowDirection.LeftToRight, new Typeface((FontFamily)FindResource("AppFont"), FontStyles.Normal, bold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal), size, b, VisualTreeHelper.GetDpi(this).PixelsPerDip) { MaxTextWidth = Math.Max(10, max), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
    private void Glyph(DrawingContext dc, string icon, Point c, double size, Brush b) { if (G(icon) is not { } g) return; dc.PushTransform(new TranslateTransform(c.X - size / 2, c.Y - size / 2)); dc.PushTransform(new ScaleTransform(size / 24, size / 24)); dc.DrawGeometry(null, new Pen(b, 1.8) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round }, g); dc.Pop(); dc.Pop(); }
    private void Link(DrawingContext dc, Point a, Point b, Brush brush, bool dashed) { var g = new StreamGeometry(); using (var c = g.Open()) { c.BeginFigure(a, false, false); var m = (a.X + b.X) / 2; c.BezierTo(new(m, a.Y), new(m, b.Y), b, true, false); } g.Freeze(); dc.DrawGeometry(null, new Pen(brush, 1.6) { DashStyle = dashed ? new DashStyle([3, 3], 0) : DashStyles.Solid }, g); }

    private const double RowH = 46, GroupGap = 18, HeadH = 26;
    private List<(string Name, List<MapNode> Items)> Groups => [.. (Nodes ?? []).GroupBy(n => n.Group).Select(g => (g.Key, g.ToList()))];
    protected override Size MeasureOverride(Size a) => new(0, Math.Max(380, Groups.Sum(g => HeadH + Math.Ceiling(g.Items.Count / Columns(a.Width)) * RowH + GroupGap) + 20));
    private static double Columns(double width) => double.IsInfinity(width) ? 2 : Math.Clamp(Math.Floor((width - 420) / 230), 1, 4);

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize)); _hits.Clear(); double mid = Math.Min(ActualHeight / 2, 300), netX = 60, routerX = 220, listX = 400; var line = R("BorderStrong"); var good = R("Good");
        Link(dc, new(netX + 30, mid), new(routerX - 34, mid), InternetUp == false ? R("Danger") : InternetUp == true ? good : line, InternetUp != true); dc.DrawEllipse(R("Raised"), new Pen(InternetUp == true ? good : InternetUp == false ? R("Danger") : line, 1.5), new(netX, mid), 30, 30); Glyph(dc, "Globe", new(netX, mid), 24, R("Text"));
        Center(L.T("İnternet"), netX, mid + 38, 110, true); Center(InternetUp switch { true => L.T("bağlı"), false => L.T("kesik"), _ => L.T("ölçülmedi") }, netX, mid + 56, 110, false);
        var columns = Columns(ActualWidth); var w = (ActualWidth - listX - 10) / columns; double y = 6;
        foreach (var (name, items) in Groups)
        {
            var rows = Math.Ceiling(items.Count / columns); Link(dc, new(routerX + 34, mid), new(listX - 12, y + HeadH + 14), line, false); dc.DrawText(T(name, 12.5, R("Muted"), ActualWidth - listX, true), new(listX, y + 2)); y += HeadH;
            for (var i = 0; i < items.Count; i++)
            {
                var n = items[i]; var r = new Rect(listX + i % (int)columns * w, y + Math.Floor(i / columns) * RowH, w - 10, RowH - 8); _hits.Add((n.Id, r)); var selected = n.Id == SelectedId; dc.DrawRoundedRectangle(selected ? R("AccentSoft") : n.Id == _hover ? R("Hover") : R("Raised"), new Pen(selected ? R("Accent") : R("Border"), 1), r, 9, 9);
                Glyph(dc, n.Icon, new(r.Left + 20, r.Top + r.Height / 2), 18, n.Status == DeviceStatus.Offline ? R("Faint") : R("Text")); dc.DrawEllipse(n.Status == DeviceStatus.Online ? good : n.Status == DeviceStatus.Offline ? R("Faint") : R("Warn"), null, new(r.Right - 13, r.Top + r.Height / 2), 4, 4); dc.DrawText(T(n.Name, 13, n.Status == DeviceStatus.Offline ? R("Muted") : R("Text"), r.Width - 62), new(r.Left + 38, r.Top + 3)); dc.DrawText(T(n.Detail + (n.Known ? "" : " · " + L.T("tanınmıyor")), 11, n.Known ? R("Muted") : R("Warn"), r.Width - 62), new(r.Left + 38, r.Top + 20));
            }
            y += rows * RowH + GroupGap;
        }
        var rs = Router?.Status; dc.DrawEllipse(Router?.Id == SelectedId && Router is not null ? R("AccentSoft") : R("Raised"), new Pen(rs == DeviceStatus.Online ? good : line, 1.5), new(routerX, mid), 34, 34); Glyph(dc, "Router", new(routerX, mid), 28, R("Text")); if (Router is not null) _hits.Add((Router.Id, new Rect(routerX - 34, mid - 34, 68, 68))); Center(Router?.Name ?? L.T("Router bulunamadı"), routerX, mid + 42, 150, true); Center(Router?.Detail ?? "", routerX, mid + 60, 150, false);
        void Center(string s, double x, double ty, double max, bool strong) { var t = T(s, strong ? 13 : 11.5, strong ? R("Text") : R("Muted"), max, strong); dc.DrawText(t, new(x - Math.Min(t.Width, max) / 2, ty)); }
    }
    private long At(Point p) => _hits.LastOrDefault(h => h.Area.Contains(p)).Id;
    protected override void OnMouseMove(MouseEventArgs e) { var h = At(e.GetPosition(this)); Cursor = h > 0 ? System.Windows.Input.Cursors.Hand : null; if (h != _hover) { _hover = h; InvalidateVisual(); } }
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e) { var id = At(e.GetPosition(this)); if (id > 0) SelectCommand?.Execute(id); }
}
