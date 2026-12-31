using System.Windows.Input;

namespace HomeGuard.Desktop.Views;

public partial class DialogWindow : Window
{
    public DialogWindow(DialogViewModel vm)
    {
        InitializeComponent(); Language = System.Windows.Markup.XmlLanguage.GetLanguage(L.Culture.IetfLanguageTag); DataContext = vm; var area = SystemParameters.WorkArea; Width = Math.Min(vm.Width + 48, area.Width - 40); MinWidth = Math.Min(400, Width); MaxHeight = area.Height - 30;
        vm.CloseRequested += r => { if (IsVisible) DialogResult = r; }; SourceInitialized += (_, _) => Look.TitleBar(this);
        Loaded += async (_, _) => { try { await vm.LoadAsync(); } catch (Exception e) { vm.Error = Net.Explain(e).Message; } };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && !vm.IsBusy) { e.Handled = true; DialogResult = false; } }; Closing += (_, e) => e.Cancel = vm.IsBusy; Closed += (_, _) => vm.Closed();
    }
}
