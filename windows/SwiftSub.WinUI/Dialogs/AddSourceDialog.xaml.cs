using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using SwiftSub.ViewModels.Generator;
using SwiftSub.ViewModels.Services;
using SwiftSub.WinUI.Helpers;
using Windows.System;
using Windows.UI.Core;

namespace SwiftSub.WinUI.Dialogs;

public sealed partial class AddSourceDialog : ContentDialog
{
    private readonly GeneratorViewModel _viewModel;
    private readonly IClipboardService _clipboard;
    private readonly IFileDialogService _fileDialog;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _inspectDebounceTimer;

    public AddSourceDialog(
        GeneratorViewModel viewModel,
        IClipboardService clipboard,
        IFileDialogService fileDialog)
    {
        _viewModel = viewModel;
        _clipboard = clipboard;
        _fileDialog = fileDialog;
        InitializeComponent();
        Closed += (_, _) => _inspectDebounceTimer?.Stop();
    }

    private void RawInputBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        ThemeHelper.SetInfoBar(ErrorBar, null);
        ThemeHelper.Debounce(DispatcherQueue, ref _inspectDebounceTimer, 100, () =>
        {
            var preview = _viewModel.InspectImportInput(RawInputBox.Text);
            DetectSummaryText.Text = preview.Summary;
        });
    }

    private void RawInputBox_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        var ctrlDown = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control)
            .HasFlag(CoreVirtualKeyStates.Down);
        if (ctrlDown && e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            if (TryImport())
            {
                Hide();
            }
        }
    }

    private async void PasteClipboard_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var text = await _clipboard.GetTextAsync();
            if (!string.IsNullOrWhiteSpace(text))
            {
                RawInputBox.Text = text;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            ThemeHelper.SetInfoBar(ErrorBar, $"读取剪贴板失败：{ex.Message}");
        }
    }

    private async void PickYamlFile_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var path = await _fileDialog.PickOpenFileAsync([".yaml", ".yml", ".txt"]);
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                return;
            }

            RawInputBox.Text = await File.ReadAllTextAsync(path);
            if (string.IsNullOrWhiteSpace(CustomNameBox.Text))
            {
                CustomNameBox.Text = Path.GetFileNameWithoutExtension(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            ThemeHelper.SetInfoBar(ErrorBar, $"读取文件失败：{ex.Message}");
        }
    }

    private void ContentDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        if (!TryImport())
        {
            args.Cancel = true;
        }
    }

    private bool TryImport()
    {
        var raw = RawInputBox.Text;
        if (string.IsNullOrWhiteSpace(raw))
        {
            ThemeHelper.SetInfoBar(ErrorBar, "请输入或粘贴订阅链接、节点链接或 YAML 内容。");
            return false;
        }

        var result = _viewModel.AddSubscriptionOrNodes(raw, CustomNameBox.Text);
        if (result is null)
        {
            var err = _viewModel.ErrorMessage ?? "导入失败，请检查输入格式。";
            _viewModel.ErrorMessage = null;
            ThemeHelper.SetInfoBar(ErrorBar, err);
            return false;
        }

        return true;
    }
}
