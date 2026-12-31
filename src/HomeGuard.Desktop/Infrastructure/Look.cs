using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace HomeGuard.Desktop.Infrastructure;

public static class Look
{
    public static bool IsLight { get; private set; }
    public static event Action? Changed;
    public static void Apply(string theme)
    {
        IsLight = theme == "light"; Application.Current.Resources.MergedDictionaries[0] = new ResourceDictionary { Source = new Uri($"/HomeGuard;component/Themes/{(IsLight ? "Light" : "Dark")}.xaml", UriKind.Relative) };
        foreach (Window w in Application.Current.Windows) TitleBar(w); Changed?.Invoke();
    }
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    /// <summary>Başlık çubuğunu temaya uydurur (Windows 10 2004+; eski sürümlerde etkisizdir).</summary>
    public static void TitleBar(Window window)
    {
        try { var h = new WindowInteropHelper(window).Handle; if (h == IntPtr.Zero) return; int dark = IsLight ? 0 : 1, caption = IsLight ? 0x00F5EAE8 : 0x00180F0D, text = IsLight ? 0x002A1B18 : 0x00F8EEEC; _ = DwmSetWindowAttribute(h, 20, ref dark, 4); _ = DwmSetWindowAttribute(h, 35, ref caption, 4); _ = DwmSetWindowAttribute(h, 36, ref text, 4); } // COLORREF is 0x00BBGGRR
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
    }
}
