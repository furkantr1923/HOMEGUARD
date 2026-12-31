using System.Reflection;
using System.Windows.Controls;

namespace HomeGuard.Desktop.Controls;

/// <summary>Copies a PasswordBox's content into a plain view-model property without putting it on the binding system.</summary>
public static class BoundPassword
{
    public static readonly DependencyProperty TargetProperty = DependencyProperty.RegisterAttached("Target", typeof(string), typeof(BoundPassword), new PropertyMetadata(null, (o, _) =>
    {
        if (o is PasswordBox box) { box.PasswordChanged -= Changed; box.PasswordChanged += Changed; }
    }));
    public static string? GetTarget(DependencyObject o) => (string?)o.GetValue(TargetProperty);
    public static void SetTarget(DependencyObject o, string? v) => o.SetValue(TargetProperty, v);

    private static void Changed(object sender, RoutedEventArgs e)
    {
        var box = (PasswordBox)sender;
        box.DataContext?.GetType().GetProperty(GetTarget(box)!, BindingFlags.Public | BindingFlags.Instance)?.SetValue(box.DataContext, box.Password);
    }
}
