using System.Windows.Media;
using System.Windows.Media.Animation;

namespace HomeGuard.Desktop.Controls;

/// <summary>Small busy ring; the animation only runs while it is visible.</summary>
public sealed class Spinner : FrameworkElement
{
    private readonly RotateTransform _rotation = new(0, 16, 16);
    public Spinner()
    {
        (Width, Height, RenderTransform) = (32, 32, _rotation);
        IsVisibleChanged += (_, _) => _rotation.BeginAnimation(RotateTransform.AngleProperty, IsVisible ? new DoubleAnimation(0, 360, TimeSpan.FromSeconds(.9)) { RepeatBehavior = RepeatBehavior.Forever } : null);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var accent = (Brush)Application.Current.FindResource("Accent");
        dc.DrawEllipse(null, new Pen((Brush)Application.Current.FindResource("Border"), 3), new Point(16, 16), 12, 12);
        var g = new StreamGeometry();
        using (var c = g.Open()) { c.BeginFigure(new Point(16, 4), false, false); c.ArcTo(new Point(28, 16), new Size(12, 12), 0, false, SweepDirection.Clockwise, true, false); }
        dc.DrawGeometry(null, new Pen(accent, 3) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, g);
    }
}
