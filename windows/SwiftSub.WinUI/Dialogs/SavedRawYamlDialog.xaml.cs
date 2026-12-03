using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using SwiftSub.Native.Models;
using SwiftSub.ViewModels.Configs;
using SwiftSub.ViewModels.Services;
using SwiftSub.WinUI.Helpers;
using Windows.System;
using Windows.UI.Core;

namespace SwiftSub.WinUI.Dialogs;

public sealed partial class SavedRawYamlDialog : ContentDialog
{
    private readonly SavedConfigEditorViewModel _viewModel;
    private readonly IFileDialogService _fileDialog;
    private int _lastFindIndex;

    public SavedRawYamlDialog(
        SavedConfigEditorViewModel viewModel,
        IFileDialogService fileDialog)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(fileDialog);

        _viewModel = viewModel;
        _fileDialog = fileDialog;
        InitializeComponent();

        Title = $"编辑完整 YAML · {viewModel.Name}";
        YamlBox.Text = viewModel.GetRawYaml();
    }

    private void DialogRoot_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        var ctrlDown = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control)
            .HasFlag(CoreVirtualKeyStates.Down);
        if (ctrlDown && e.Key == VirtualKey.F)
        {
            e.Handled = true;
            FindBox.Focus(FocusState.Programmatic);
            FindBox.SelectAll();
        }
    }

    private void FindBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _lastFindIndex = 0;
        FindStatusText.Visibility = Visibility.Collapsed;
    }

    private void FindBox_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            FindNext();
        }
    }

    private void FindNext_Click(object sender, RoutedEventArgs e) => FindNext();

    private void FindNext()
    {
        var query = FindBox.Text;
        if (string.IsNullOrEmpty(query))
        {
            FindStatusText.Visibility = Visibility.Collapsed;
            return;
        }

        var text = YamlBox.Text;
        var idx = text.IndexOf(query, _lastFindIndex, StringComparison.OrdinalIgnoreCase);
        var wrapped = false;
        if (idx < 0 && _lastFindIndex > 0)
        {
            idx = text.IndexOf(query, 0, StringComparison.OrdinalIgnoreCase);
            wrapped = idx >= 0;
        }

        if (idx >= 0)
        {
            YamlBox.Focus(FocusState.Programmatic);
            YamlBox.Select(idx, query.Length);
            _lastFindIndex = idx + query.Length;
            FindStatusText.Text = wrapped ? "已回到开头" : string.Empty;
            FindStatusText.Visibility = wrapped ? Visibility.Visible : Visibility.Collapsed;
        }
        else
        {
            FindStatusText.Text = "未找到";
            FindStatusText.Visibility = Visibility.Visible;
        }
    }

    private void ContentDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        try
        {
            ThemeHelper.SetInfoBar(ErrorBar, null);
            _viewModel.ApplyRawYaml(YamlBox.Text);
        }
        catch (SwiftSubEngineException ex)
        {
            ThemeHelper.SetInfoBar(ErrorBar, ex.Message);
            args.Cancel = true;
        }
    }

    private async void ContentDialog_SecondaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var deferral = args.GetDeferral();
        args.Cancel = true;
        try
        {
            ThemeHelper.SetInfoBar(ErrorBar, null);
            var dest = await _fileDialog.PickSaveFileAsync(_viewModel.Name, "YAML 配置文件", [".yaml", ".yml"]);
            if (!string.IsNullOrWhiteSpace(dest))
            {
                await File.WriteAllTextAsync(dest, YamlBox.Text);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            ThemeHelper.SetInfoBar(ErrorBar, $"导出 YAML 失败：{ex.Message}");
        }
        finally
        {
            deferral.Complete();
        }
    }
}
