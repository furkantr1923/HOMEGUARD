using System.Windows.Controls;

namespace HomeGuard.Desktop.Controls;

/// <summary>Dashboard düzeni: 12 sütun; genişliğe göre kart payları büyür, aynı satırdaki kartlar eşit yükseklikte olur.</summary>
public sealed class TilePanel : System.Windows.Controls.Panel
{
    public static readonly DependencyProperty SpanProperty = DependencyProperty.RegisterAttached("Span", typeof(int), typeof(TilePanel), new FrameworkPropertyMetadata(4, FrameworkPropertyMetadataOptions.AffectsParentMeasure));
    public static int GetSpan(DependencyObject o) => (int)o.GetValue(SpanProperty); public static void SetSpan(DependencyObject o, int v) => o.SetValue(SpanProperty, v);
    public double Gap { get; set; } = 14;
    private List<(UIElement Item, Rect Rect)> Place(double width, bool measure)
    {
        var result = new List<(UIElement, Rect)>(); var unit = (width - Gap * 11) / 12; double y = 0; var row = new List<(UIElement Item, int Start, int Span)>(); var at = 0;
        void Flush() { if (row.Count == 0) return; var free = 12 - at; if (free > 0) { var last = row[^1]; row[^1] = (last.Item, last.Start, last.Span + free); } double h = 0; foreach (var r in row) { var w = unit * r.Span + Gap * (r.Span - 1); if (measure) r.Item.Measure(new Size(w, double.PositiveInfinity)); h = Math.Max(h, r.Item.DesiredSize.Height); } foreach (var r in row) result.Add((r.Item, new Rect(r.Start * (unit + Gap), y, unit * r.Span + Gap * (r.Span - 1), h))); y += h + Gap; row.Clear(); at = 0; }
        foreach (UIElement c in InternalChildren) { if (c.Visibility == Visibility.Collapsed) continue; var span = Math.Clamp(GetSpan(c), 3, 12); if (width < 900) span = Math.Min(12, span * 2); if (at + span > 12) Flush(); row.Add((c, at, span)); at += span; }
        Flush(); return result;
    }
    protected override Size MeasureOverride(Size available) { var w = double.IsInfinity(available.Width) ? 1200 : available.Width; foreach (UIElement c in InternalChildren) if (c is ContentPresenter p && System.Windows.Media.VisualTreeHelper.GetChildrenCount(p) == 0) p.Measure(new Size(300, double.PositiveInfinity)); var r = Place(w, true); return new(w, r.Count == 0 ? 0 : r.Max(x => x.Rect.Bottom)); }
    protected override Size ArrangeOverride(Size final) { foreach (var (item, rect) in Place(final.Width, false)) item.Arrange(rect); return final; }
}
/// <summary>Sayfa ve iletişim kutusu kökü; iç şablonlar komutlara bu öğenin DataContext'i üzerinden ulaşır.</summary>
public class PageRoot : Grid { }
/// <summary>Sütunları rapor tablosundan üretir; başlık DataColumn.Caption'dan gelir.</summary>
public sealed class AutoGrid : DataGrid
{
    public AutoGrid() { AutoGenerateColumns = true; SetResourceReference(StyleProperty, typeof(DataGrid)); AutoGeneratingColumn += (_, e) => { if (ItemsSource is System.Data.DataView v) { e.Column.Header = v.Table!.Columns[e.PropertyName]!.Caption; e.Column.Width = new DataGridLength(1, DataGridLengthUnitType.Star); } }; }
    protected override void OnInitialized(EventArgs e) { base.OnInitialized(e); AutoGenerateColumns = true; }
}
