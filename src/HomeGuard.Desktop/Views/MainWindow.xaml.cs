namespace HomeGuard.Desktop.Views;

public partial class MainWindow : Window
{
    public MainWindow() { InitializeComponent(); Language = System.Windows.Markup.XmlLanguage.GetLanguage(L.Culture.IetfLanguageTag); L.Changed += () => Language = System.Windows.Markup.XmlLanguage.GetLanguage(L.Culture.IetfLanguageTag); var a = SystemParameters.WorkArea; Width = Math.Min(Width, a.Width); Height = Math.Min(Height, a.Height); SourceInitialized += (_, _) => Look.TitleBar(this); }
}
