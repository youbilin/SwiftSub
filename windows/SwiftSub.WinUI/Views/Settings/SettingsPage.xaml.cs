using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SwiftSub.ViewModels;
using SwiftSub.WinUI.Shell;

namespace SwiftSub.WinUI.Views.Settings;

public sealed partial class SettingsPage : Page, IShortcutHandlerPage
{
    private int _activeSubTab;

    public SettingsPage()
    {
        InitializeComponent();
        var launch = App.Current.Services.GetRequiredService<AppLaunchOptions>();
        SelectSubTab(Math.Clamp(launch.InitialSettingsTab, 0, 3));
    }

    public bool HandleSaveShortcut() => _activeSubTab switch
    {
        0 => BasicDnsView.HandleSaveShortcut(),
        1 => RuleSourcesView.HandleSaveShortcut(),
        2 => TemplatesView.HandleSaveShortcut(),
        _ => false,
    };

    public bool HandleEscapeShortcut() => _activeSubTab == 2 && TemplatesView.HandleEscapeShortcut();

    private void BasicDnsTab_Click(object sender, RoutedEventArgs e) => SelectSubTab(0);
    private void RuleSourcesTab_Click(object sender, RoutedEventArgs e) => SelectSubTab(1);
    private void TemplatesTab_Click(object sender, RoutedEventArgs e) => SelectSubTab(2);
    private void AppUpdateTab_Click(object sender, RoutedEventArgs e) => SelectSubTab(3);

    public void SelectSubTab(int index)
    {
        _activeSubTab = index;
        BasicDnsTab.IsChecked = index == 0;
        RuleSourcesTab.IsChecked = index == 1;
        TemplatesTab.IsChecked = index == 2;
        AppUpdateTab.IsChecked = index == 3;

        BasicDnsView.Visibility = index == 0 ? Visibility.Visible : Visibility.Collapsed;
        RuleSourcesView.Visibility = index == 1 ? Visibility.Visible : Visibility.Collapsed;
        TemplatesView.Visibility = index == 2 ? Visibility.Visible : Visibility.Collapsed;
        AppUpdateView.Visibility = index == 3 ? Visibility.Visible : Visibility.Collapsed;
    }
}
