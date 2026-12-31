using Microsoft.Win32;

namespace HomeGuard.Desktop.Infrastructure;

/// <summary>"Windows ile başlat": yalnızca geçerli kullanıcının Run anahtarını kullanır, yönetici izni istemez.</summary>
public static class Startup
{
    public static void Set(bool on) { using var k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"); if (on) k.SetValue("HomeGuard", $"\"{Environment.ProcessPath}\" --tray"); else k.DeleteValue("HomeGuard", false); }
}
