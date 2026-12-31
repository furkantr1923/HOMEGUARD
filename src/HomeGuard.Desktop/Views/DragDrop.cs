using System.Windows.Input;

namespace HomeGuard.Desktop.Views;

public sealed record DropData(object? Source, object? Target);

/// <summary>Sürükle-bırak: kaynak öğe DataContext'ini taşır, hedef komutu çalıştırır.</summary>
public static class Drag
{
    public static readonly DependencyProperty SourceProperty = DependencyProperty.RegisterAttached("Source", typeof(bool), typeof(Drag), new PropertyMetadata(false, (o, e) =>
    {
        if (o is not FrameworkElement f || e.NewValue is not true) return; Point? start = null;
        f.PreviewMouseLeftButtonDown += (_, a) => start = a.GetPosition(null); f.PreviewMouseLeftButtonUp += (_, _) => start = null;
        f.PreviewMouseMove += (_, a) => { if (start is not { } s || a.LeftButton != MouseButtonState.Pressed || a.OriginalSource is DependencyObject d && Within<System.Windows.Controls.Slider>(d)) return; var p = a.GetPosition(null); if (Math.Abs(p.X - s.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(p.Y - s.Y) < SystemParameters.MinimumVerticalDragDistance) return; start = null; DragDrop.DoDragDrop(f, new System.Windows.DataObject("hg", f.DataContext), System.Windows.DragDropEffects.Move); };
    }));
    private static bool Within<T>(DependencyObject? d) where T : DependencyObject { while (d is not null) { if (d is T) return true; d = d is System.Windows.Media.Visual ? System.Windows.Media.VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d); } return false; }
    public static bool GetSource(DependencyObject o) => (bool)o.GetValue(SourceProperty); public static void SetSource(DependencyObject o, bool v) => o.SetValue(SourceProperty, v);

    public static readonly DependencyProperty OverProperty = DependencyProperty.RegisterAttached("Over", typeof(bool), typeof(Drag), new PropertyMetadata(false)); public static bool GetOver(DependencyObject o) => (bool)o.GetValue(OverProperty); public static void SetOver(DependencyObject o, bool v) => o.SetValue(OverProperty, v);
    public static readonly DependencyProperty DropProperty = DependencyProperty.RegisterAttached("Drop", typeof(ICommand), typeof(Drag), new PropertyMetadata(null, (o, e) =>
    {
        if (o is not FrameworkElement f || e.OldValue is not null) return; f.AllowDrop = true;
        f.DragEnter += (_, a) => { SetOver(f, a.Data.GetDataPresent("hg")); a.Handled = true; }; f.DragOver += (_, a) => { a.Effects = a.Data.GetDataPresent("hg") ? System.Windows.DragDropEffects.Move : System.Windows.DragDropEffects.None; a.Handled = true; }; f.DragLeave += (_, _) => SetOver(f, false);
        f.Drop += (_, a) => { SetOver(f, false); a.Handled = true; if (a.Data.GetData("hg") is { } s) GetDrop(f)?.Execute(new DropData(s, f.DataContext)); };
    }));
    public static ICommand? GetDrop(DependencyObject o) => (ICommand?)o.GetValue(DropProperty); public static void SetDrop(DependencyObject o, ICommand? v) => o.SetValue(DropProperty, v);
}
