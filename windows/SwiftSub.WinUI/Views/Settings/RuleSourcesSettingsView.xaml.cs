using System.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using SwiftSub.ViewModels.Settings;
using SwiftSub.WinUI.Helpers;
using Windows.System;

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
            ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
            ViewModel.PropertyChanged += OnViewModelPropertyChanged;
            ViewModel.Load();
            SyncMirrorCombo();
        };
        Unloaded += (_, _) => ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
    }

    public bool HandleSaveShortcut()
    {
        ViewModel.SaveMirror();
        return true;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(RuleSourcesSettingsViewModel.SelectedMirrorKey))
        {
            SyncMirrorCombo();
        }
    }

    private void SyncMirrorCombo()
    {
        _syncing = true;
        try
        {
            ThemeHelper.SelectComboByTag(MirrorCombo, ViewModel.SelectedMirrorKey);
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

    private void BaseUrlBox_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            ViewModel.SaveMirror();
        }
    }
}
