using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using SwiftSub.Native.Models;
using SwiftSub.ViewModels.Configs;
using SwiftSub.ViewModels.Services;
using SwiftSub.WinUI.Dialogs;
using SwiftSub.WinUI.Helpers;

namespace SwiftSub.WinUI.Views.Configs;

public sealed partial class ConfigsLibraryPage : Page
{
    public ConfigsLibraryViewModel ViewModel { get; }

    private readonly IClipboardService _clipboard;
    private readonly IFileDialogService _fileDialog;

    public ConfigsLibraryPage()
    {
        ViewModel = App.Current.Services.GetRequiredService<ConfigsLibraryViewModel>();
        _clipboard = App.Current.Services.GetRequiredService<IClipboardService>();
        _fileDialog = App.Current.Services.GetRequiredService<IFileDialogService>();

        InitializeComponent();
        Loaded += (_, _) =>
        {
            ViewModel.OpenSavedEditorRequested -= OnOpenSavedEditorRequested;
            ViewModel.OpenSavedEditorRequested += OnOpenSavedEditorRequested;
            ViewModel.Refresh();
        };
        Unloaded += (_, _) => ViewModel.OpenSavedEditorRequested -= OnOpenSavedEditorRequested;
    }

    private void OnOpenSavedEditorRequested(object? sender, OpenSavedConfigResult e)
    {
        Frame?.Navigate(typeof(SavedConfigEditorPage), null, new SuppressNavigationTransitionInfo());
    }

    private void LanEnabledToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleSwitch toggle && ViewModel.LanEnabled != toggle.IsOn)
        {
            ViewModel.SetLanEnabled(toggle.IsOn);
        }
    }

    private async void ImportYamlButton_Click(object sender, RoutedEventArgs e)
    {
        var path = await _fileDialog.PickOpenFileAsync([".yaml", ".yml"]);
        if (!string.IsNullOrWhiteSpace(path))
        {
            ViewModel.ImportYamlFile(path);
        }
    }

    private void ErrorBar_Closed(InfoBar sender, InfoBarClosedEventArgs args) => ViewModel.ClearError();

    private void EditConfig_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string id })
        {
            ViewModel.OpenConfigForEdit(id);
        }
    }

    private async void ImportToClash_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string id })
        {
            await ViewModel.ImportToClashAsync(id);
        }
    }

    private void CopyLocalUrl_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string id })
        {
            var card = ViewModel.Configs.FirstOrDefault(c => c.Id == id);
            if (!string.IsNullOrWhiteSpace(card?.LocalUrl))
            {
                ViewModel.CopyUrl(card.LocalUrl, "本机订阅地址");
            }
        }
    }

    private async void ShowLanQr_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string id })
        {
            return;
        }

        var card = ViewModel.Configs.FirstOrDefault(c => c.Id == id);
        if (string.IsNullOrWhiteSpace(card?.LanUrl))
        {
            return;
        }

        try
        {
            var qr = ViewModel.EncodeQrSvg(card.LanUrl);
            var dialog = ThemeHelper.PrepareDialog(
                new QrCodeDialog(
                    title: $"局域网订阅 · {card.Name}",
                    content: card.LanUrl,
                    svg: qr.Svg,
                    showCredentialWarning: false,
                    suggestedFileName: $"{card.Name}-lan-qr",
                    _clipboard,
                    _fileDialog),
                this);
            await dialog.ShowAsync();
        }
        catch (SwiftSubEngineException ex)
        {
            ViewModel.ErrorMessage = ex.Message;
        }
    }

    private async void HistoryButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string id })
        {
            return;
        }

        var card = ViewModel.Configs.FirstOrDefault(c => c.Id == id);
        if (card is null)
        {
            return;
        }

        try
        {
            var revisions = ViewModel.ListRevisions(id);
            var dialog = ThemeHelper.PrepareDialog(new ConfigHistoryDialog(card.Name, revisions), this);
            await dialog.ShowAsync();

            if (dialog.SelectedRollbackRevisionId is long revId)
            {
                ViewModel.RollbackRevision(id, revId);
            }
        }
        catch (SwiftSubEngineException ex)
        {
            ViewModel.ErrorMessage = ex.Message;
        }
    }

    private void RotateToken_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string id })
        {
            ViewModel.RotateToken(id);
        }
    }

    private async void DeleteConfig_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string id })
        {
            return;
        }

        var card = ViewModel.Configs.FirstOrDefault(c => c.Id == id);
        if (card is null)
        {
            return;
        }

        var dialog = ThemeHelper.PrepareDialog(new ConfirmDeleteDialog(card.Name), this);
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            ViewModel.DeleteConfig(id);
        }
    }
}
