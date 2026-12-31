using System.Windows.Controls;
using System.Windows.Media.Animation;

namespace HomeGuard.Desktop.Controls;

/// <summary>Content host with a short fade when the page changes. Respects the Windows "show animations" setting.</summary>
public sealed class FadeHost : ContentControl
{
    public FadeHost() => Focusable = false;

    protected override void OnContentChanged(object oldContent, object newContent)
    {
        base.OnContentChanged(oldContent, newContent);
        if (newContent is not null && SystemParameters.ClientAreaAnimation) BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)));
    }
}
