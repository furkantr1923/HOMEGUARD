using System.Globalization;
using System.Text.Json;

namespace HomeGuard.Core;

/// <summary>
/// Çeviri altyapısı. Kaynak dil Türkçedir ve metnin kendisi anahtardır; İngilizce karşılıklar Resources/en.json içindedir.
/// Karşılığı olmayan metin Türkçe gösterilir, böylece eksik çeviri uygulamayı bozmaz.
/// </summary>
public static class L
{
    private static Dictionary<string, string> _map = [];
    public static string Language { get; private set; } = "tr";
    public static event Action? Changed;
    public static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");
    public static CultureInfo Culture => Language == "en" ? CultureInfo.GetCultureInfo("en-GB") : Turkish;

    public static void Use(string language)
    {
        Language = language == "en" ? "en" : "tr";
        _map = Language == "tr" ? [] : Load(Language);
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = Culture;
        Changed?.Invoke();
    }

    public static Dictionary<string, string> Load(string language)
    {
        using var s = typeof(L).Assembly.GetManifestResourceStream($"HomeGuard.Core.Resources.{language}.json");
        return s is null ? [] : JsonSerializer.Deserialize<Dictionary<string, string>>(s) ?? [];
    }

    public static string T(string text) => _map.TryGetValue(text, out var t) ? t : text;
    public static string T(string text, params object?[] args) => string.Format(Culture, T(text), args);
}
