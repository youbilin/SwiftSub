using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SwiftSub.ViewModels.Settings;

namespace SwiftSub.WinUI.Views.Settings;

public sealed partial class BasicDnsSettingsView : UserControl
{
    public BasicDnsSettingsViewModel ViewModel { get; }
    private bool _syncingCombos;

    public BasicDnsSettingsView()
    {
        ViewModel = App.Current.Services.GetRequiredService<BasicDnsSettingsViewModel>();
        InitializeComponent();
        Loaded += (_, _) =>
        {
            ViewModel.Load();
            SyncCombos();
        };
    }

    public bool HandleSaveShortcut()
    {
        ViewModel.Save();
        return true;
    }

    private void ErrorBar_Closed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        ViewModel.ErrorMessage = null;
    }

    private void FormMode_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.SwitchMode(yamlMode: false))
        {
            SyncCombos();
        }

        FormModeButton.IsChecked = !ViewModel.IsYamlMode;
        YamlModeButton.IsChecked = ViewModel.IsYamlMode;
    }

    private void YamlMode_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.SwitchMode(yamlMode: true);
        FormModeButton.IsChecked = !ViewModel.IsYamlMode;
        YamlModeButton.IsChecked = ViewModel.IsYamlMode;
    }

    private void SyncCombos()
    {
        _syncingCombos = true;
        try
        {
            SelectComboByTag(EnhancedModeCombo, ViewModel.EnhancedMode);
            SelectComboByTag(FilterModeCombo, ViewModel.FakeIpFilterMode);
        }
        finally
        {
            _syncingCombos = false;
        }
    }

    private static void SelectComboByTag(ComboBox combo, string tag)
    {
        foreach (var item in combo.Items)
        {
            if (item is ComboBoxItem cbi && string.Equals(cbi.Tag as string, tag, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedItem = cbi;
                return;
            }
        }
    }

    private void EnhancedModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_syncingCombos && EnhancedModeCombo.SelectedItem is ComboBoxItem { Tag: string tag })
        {
            ViewModel.EnhancedMode = tag;
        }
    }

    private void FilterModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_syncingCombos && FilterModeCombo.SelectedItem is ComboBoxItem { Tag: string tag })
        {
            ViewModel.FakeIpFilterMode = tag;
        }
    }
}
