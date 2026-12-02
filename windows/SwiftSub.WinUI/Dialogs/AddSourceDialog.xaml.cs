using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using SwiftSub.ViewModels.Generator;
using SwiftSub.ViewModels.Services;
using Windows.System;
using Windows.UI.Core;

namespace SwiftSub.WinUI.Dialogs;

public sealed partial class AddSourceDialog : ContentDialog
{
    private readonly GeneratorViewModel _viewModel;
    private readonly IClipboardService _clipboard;
    private readonly IFileDialogService _fileDialog;

    public AddSourceDialog(
        GeneratorViewModel viewModel,
        IClipboardService clipboard,
        IFileDialogService fileDialog)
    {
        _viewModel = viewModel;
        _clipboard = clipboard;
        _fileDialog = fileDialog;
        InitializeComponent();
    }

    private void RawInputBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        var preview = _viewModel.InspectImportInput(RawInputBox.Text);
        DetectSummaryText.Text = preview.Summary;
        ErrorBar.IsOpen = false;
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
        var text = await _clipboard.GetTextAsync();
        if (!string.IsNullOrWhiteSpace(text))
        {
            RawInputBox.Text = text;
        }
    }

    private async void PickYamlFile_Click(object sender, RoutedEventArgs e)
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
            ErrorBar.Message = "请输入或粘贴订阅链接、节点链接或 YAML 内容。";
            ErrorBar.IsOpen = true;
            return false;
        }

        var result = _viewModel.AddSubscriptionOrNodes(raw, CustomNameBox.Text);
        if (result is null)
        {
            ErrorBar.Message = _viewModel.ErrorMessage ?? "导入失败，请检查输入格式。";
            ErrorBar.IsOpen = true;
            return false;
        }

        return true;
    }
}
