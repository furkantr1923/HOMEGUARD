using System.Collections.Concurrent;
using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Markup;

namespace HomeGuard.Desktop.Infrastructure;

/// <summary>Ekrandaki sabit metin. Dil değişince bağlı bütün öğeler kendiliğinden yenilenir.</summary>
public sealed class LocText : INotifyPropertyChanged
{
    private static readonly ConcurrentDictionary<string, LocText> All = new();
    private readonly string _key;
    private LocText(string key) { _key = key; }
    static LocText() => L.Changed += () => { foreach (var t in All.Values) t.PropertyChanged?.Invoke(t, new(nameof(Value))); };
    public static LocText For(string key) => All.GetOrAdd(key, k => new(k));
    public static IEnumerable<string> Used => All.Keys;
    public string Value => L.T(_key);
    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>XAML kullanımı: Text="{i:T 'Cihazlar'}"</summary>
[MarkupExtensionReturnType(typeof(object))]
public sealed class T(string text) : MarkupExtension
{
    [ConstructorArgument("text")] public string Text { get; set; } = text;
    public override object ProvideValue(IServiceProvider sp) => new System.Windows.Data.Binding(nameof(LocText.Value)) { Source = LocText.For(Text), Mode = BindingMode.OneWay }.ProvideValue(sp);
}
