using System.Windows.Controls;
using System.Windows.Input;

namespace HomeGuard.Desktop.Infrastructure;

/// <summary>Attached properties used by the theme and small view behaviours.</summary>
public static class Attach
{
    public static readonly DependencyProperty IconProperty = DependencyProperty.RegisterAttached("Icon", typeof(string), typeof(Attach));
    public static string? GetIcon(DependencyObject o) => (string?)o.GetValue(IconProperty);
    public static void SetIcon(DependencyObject o, string? v) => o.SetValue(IconProperty, v);

    public static readonly DependencyProperty PlaceholderProperty = DependencyProperty.RegisterAttached("Placeholder", typeof(string), typeof(Attach), new PropertyMetadata(""));
    public static string GetPlaceholder(DependencyObject o) => (string)o.GetValue(PlaceholderProperty);
    public static void SetPlaceholder(DependencyObject o, string v) => o.SetValue(PlaceholderProperty, v);

    /// <summary>Runs with the row's item on double click or Enter.</summary>
    public static readonly DependencyProperty OpenCommandProperty = DependencyProperty.RegisterAttached("OpenCommand", typeof(ICommand), typeof(Attach), new PropertyMetadata(null, OnOpenCommand));
    public static ICommand? GetOpenCommand(DependencyObject o) => (ICommand?)o.GetValue(OpenCommandProperty);
    public static void SetOpenCommand(DependencyObject o, ICommand? v) => o.SetValue(OpenCommandProperty, v);

    private static void OnOpenCommand(DependencyObject o, DependencyPropertyChangedEventArgs e)
    {
        if (o is not DataGrid grid || e.OldValue is not null) return;
        void Run() { if (grid.SelectedItem is { } item && GetOpenCommand(grid) is { } c && c.CanExecute(item)) c.Execute(item); }
        grid.MouseDoubleClick += (_, a) => { if (ItemsControl.ContainerFromElement(grid, (DependencyObject)a.OriginalSource) is DataGridRow) Run(); };
        grid.PreviewKeyDown += (_, a) => { if (a.Key == Key.Enter && a.OriginalSource is DataGridCell) { Run(); a.Handled = true; } };
    }

    /// <summary>Executes when Enter is pressed inside the element.</summary>
    public static readonly DependencyProperty EnterCommandProperty = DependencyProperty.RegisterAttached("EnterCommand", typeof(ICommand), typeof(Attach), new PropertyMetadata(null, (o, e) =>
    {
        if (o is UIElement u && e.OldValue is null)
            u.PreviewKeyDown += (_, a) => { if (a.Key == Key.Enter && GetEnterCommand(o) is { } c && c.CanExecute(null)) { a.Handled = true; c.Execute(null); } };
    }));
    public static ICommand? GetEnterCommand(DependencyObject o) => (ICommand?)o.GetValue(EnterCommandProperty);
    public static void SetEnterCommand(DependencyObject o, ICommand? v) => o.SetValue(EnterCommandProperty, v);

    /// <summary>Focuses the element when its view appears.</summary>
    public static readonly DependencyProperty AutoFocusProperty = DependencyProperty.RegisterAttached("AutoFocus", typeof(bool), typeof(Attach), new PropertyMetadata(false, (o, e) =>
    {
        if (o is FrameworkElement f && (bool)e.NewValue) f.Loaded += (_, _) => f.Dispatcher.BeginInvoke(() => { f.Focus(); Keyboard.Focus(f); }, System.Windows.Threading.DispatcherPriority.Input);
    }));
    public static bool GetAutoFocus(DependencyObject o) => (bool)o.GetValue(AutoFocusProperty);
    public static void SetAutoFocus(DependencyObject o, bool v) => o.SetValue(AutoFocusProperty, v);
}
