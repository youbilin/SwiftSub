using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using SwiftSub.Native.Models;
using SwiftSub.ViewModels.Configs;
using SwiftSub.ViewModels.Services;
using Windows.System;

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
            return;
        }

        var text = YamlBox.Text;
        var idx = text.IndexOf(query, _lastFindIndex, StringComparison.OrdinalIgnoreCase);
        if (idx < 0 && _lastFindIndex > 0)
        {
            idx = text.IndexOf(query, 0, StringComparison.OrdinalIgnoreCase);
        }

        if (idx >= 0)
        {
            YamlBox.Focus(FocusState.Programmatic);
            YamlBox.Select(idx, query.Length);
            _lastFindIndex = idx + query.Length;
        }
    }

    private void ContentDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        try
        {
            ErrorBar.IsOpen = false;
            _viewModel.ApplyRawYaml(YamlBox.Text);
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorBar.Message = ex.Message;
            ErrorBar.IsOpen = true;
            args.Cancel = true;
        }
    }

    private async void ContentDialog_SecondaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var deferral = args.GetDeferral();
        args.Cancel = true;
        try
        {
            var dest = await _fileDialog.PickSaveFileAsync(_viewModel.Name, "YAML 配置文件", [".yaml", ".yml"]);
            if (!string.IsNullOrWhiteSpace(dest))
            {
                await File.WriteAllTextAsync(dest, YamlBox.Text);
            }
        }
        finally
        {
            deferral.Complete();
        }
    }
}
