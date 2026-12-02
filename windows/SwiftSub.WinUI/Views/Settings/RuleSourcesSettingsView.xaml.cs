using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using SwiftSub.ViewModels.Settings;

namespace SwiftSub.WinUI.Views.Settings;

public sealed partial class RuleSourcesSettingsView : UserControl
{
    public RuleSourcesSettingsViewModel ViewModel { get; }
    private bool _syncing;

    public RuleSourcesSettingsView()
    {
        ViewModel = App.Current.Services.GetRequiredService<RuleSourcesSettingsViewModel>();
        InitializeComponent();
        Loaded += (_, _) =>
        {
            ViewModel.Load();
            SyncMirrorCombo();
        };
    }

    private void SyncMirrorCombo()
    {
        _syncing = true;
        try
        {
            foreach (var item in MirrorCombo.Items)
            {
                if (item is ComboBoxItem cbi
                    && string.Equals(cbi.Tag as string, ViewModel.SelectedMirrorKey, StringComparison.Ordinal))
                {
                    MirrorCombo.SelectedItem = cbi;
                    break;
                }
            }
        }
        finally
        {
            _syncing = false;
        }
    }

    private void ErrorBar_Closed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        ViewModel.ErrorMessage = null;
    }

    private void MirrorCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_syncing && MirrorCombo.SelectedItem is ComboBoxItem { Tag: string key })
        {
            ViewModel.SelectMirrorPreset(key);
        }
    }
}
