using System.Text.RegularExpressions;

namespace HomeGuard.Core;

public interface IAppLog { void Info(string message); void Warn(string message, Exception? e = null); void Error(string message, Exception? e = null); }

/// <summary>Günlük dosyası. Parola, belirteç ve kimlik bilgisi içeren adresler yazılmadan önce maskelenir.</summary>
public sealed partial class FileLog(string directory, int keepDays = 14) : IAppLog
{
    private readonly Lock _gate = new();
    public string Directory { get; } = directory;
    public void Info(string message) => Write("BİLGİ", message, null);
    public void Warn(string message, Exception? e = null) => Write("UYARI", message, e);
    public void Error(string message, Exception? e = null) => Write("HATA", message, e);

    private void Write(string level, string message, Exception? e)
    {
        try
        {
            lock (_gate)
            {
                System.IO.Directory.CreateDirectory(Directory);
                var file = Path.Combine(Directory, $"homeguard-{DateTime.Now:yyyy-MM-dd}.log");
                if (!File.Exists(file)) foreach (var old in System.IO.Directory.GetFiles(Directory, "homeguard-*.log").Where(f => File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-keepDays))) File.Delete(old);
                File.AppendAllText(file, $"{DateTime.Now:HH:mm:ss.fff} {level} {Redact(message + (e is null ? "" : Environment.NewLine + e))}{Environment.NewLine}");
            }
        }
        catch (IOException) { } // a full disk must not take the application down
        catch (UnauthorizedAccessException) { }
    }

    public static string Redact(string text)
    {
        text = UrlCredentials().Replace(text, "$1***:***@");
        text = Bearer().Replace(text, "$1 ***");
        text = Jwt().Replace(text, "***");
        return Pairs().Replace(text, m => m.Groups[1].Value + m.Groups[2].Value + "***");
    }
    [GeneratedRegex(@"(\w+://)[^\s/@:]+:[^\s@]+@")] private static partial Regex UrlCredentials();
    [GeneratedRegex(@"(Bearer|Basic|Digest)\s+[\w\-\.\+/=]{6,}.*", RegexOptions.IgnoreCase)] private static partial Regex Bearer();
    [GeneratedRegex(@"eyJ[\w\-]{8,}\.[\w\-]{8,}(\.[\w\-]*)?")] private static partial Regex Jwt();
    [GeneratedRegex(@"(password|passwd|parola|şifre|token|access_token|belirteç|secret|hue-application-key|username_key|api_key|ubus_rpc_session)(""?\s*[:=]\s*""?)[^\s"",;&}]+", RegexOptions.IgnoreCase)] private static partial Regex Pairs();
}

public sealed class NullLog : IAppLog { public void Info(string m) { } public void Warn(string m, Exception? e = null) { } public void Error(string m, Exception? e = null) { } }
