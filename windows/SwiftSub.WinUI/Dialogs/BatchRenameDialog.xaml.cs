using Microsoft.UI.Xaml.Controls;
using SwiftSub.Native.Models;
using SwiftSub.ViewModels.Generator;
using SwiftSub.WinUI.Helpers;

namespace SwiftSub.WinUI.Dialogs;

public sealed partial class BatchRenameDialog : ContentDialog
{
    private readonly GeneratorViewModel _viewModel;
    private readonly List<string> _targetNames;

    public BatchRenameDialog(GeneratorViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        _viewModel = viewModel;
        InitializeComponent();

        _targetNames = [.. _viewModel.Nodes.Where(n => !n.IsChain).Select(n => n.Name)];
        UpdatePreview();
    }

    private void Input_TextChanged(object sender, TextChangedEventArgs e)
    {
        ThemeHelper.SetInfoBar(ErrorBar, null);
        UpdatePreview();
    }

    private void UpdatePreview()
    {
        if (_targetNames.Count == 0)
        {
            SummaryText.Text = "当前列表暂无可重命名的普通节点";
            PreviewText.Text = "暂无可重命名节点";
            IsPrimaryButtonEnabled = false;
            return;
        }

        var prefix = PrefixBox.Text;
        var find = FindBox.Text;
        var replace = ReplaceBox.Text;
        var hasRule = !string.IsNullOrEmpty(prefix) || !string.IsNullOrEmpty(find);

        var changedCount = 0;
        var previewLines = new List<string>(3);
        foreach (var oldName in _targetNames)
        {
            var next = string.IsNullOrEmpty(find) ? oldName : oldName.Replace(find, replace, StringComparison.Ordinal);
            next = prefix + next;
            if (!string.Equals(oldName, next, StringComparison.Ordinal))
            {
                changedCount++;
            }

            if (previewLines.Count < 3)
            {
                previewLines.Add($"{oldName}  →  {next}");
            }
        }

        SummaryText.Text = hasRule
            ? $"当前列表共 {_targetNames.Count} 个节点，其中 {changedCount} 个将发生重命名"
            : $"将对当前列表中的 {_targetNames.Count} 个节点生效（请输入前缀或查找文本）";
        PreviewText.Text = string.Join(Environment.NewLine, previewLines);
        IsPrimaryButtonEnabled = hasRule && changedCount > 0;
    }

    private void ContentDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        try
        {
            ThemeHelper.SetInfoBar(ErrorBar, null);
            _viewModel.BatchRenameFilteredNodes(PrefixBox.Text, FindBox.Text, ReplaceBox.Text);
        }
        catch (SwiftSubEngineException ex)
        {
            ThemeHelper.SetInfoBar(ErrorBar, ex.Message);
            args.Cancel = true;
        }
    }
}
