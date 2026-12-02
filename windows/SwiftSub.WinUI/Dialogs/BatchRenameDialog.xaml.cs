using Microsoft.UI.Xaml.Controls;
using SwiftSub.Native.Models;
using SwiftSub.ViewModels.Generator;

namespace SwiftSub.WinUI.Dialogs;

public sealed partial class BatchRenameDialog : ContentDialog
{
    private readonly GeneratorViewModel _viewModel;
    private readonly List<string> _sampleNames;

    public BatchRenameDialog(GeneratorViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        _viewModel = viewModel;
        InitializeComponent();

        var targets = _viewModel.Nodes.Where(n => !n.IsChain).ToList();
        SummaryText.Text = $"将对当前列表中的 {targets.Count} 个节点生效";
        _sampleNames = [.. targets.Take(3).Select(n => n.Name)];
        UpdatePreview();
    }

    private void Input_TextChanged(object sender, TextChangedEventArgs e) => UpdatePreview();

    private void UpdatePreview()
    {
        if (_sampleNames.Count == 0)
        {
            PreviewText.Text = "暂无可重命名节点";
            return;
        }

        var prefix = PrefixBox.Text;
        var find = FindBox.Text;
        var replace = ReplaceBox.Text;
        var lines = _sampleNames.Select(oldName =>
        {
            var next = string.IsNullOrEmpty(find) ? oldName : oldName.Replace(find, replace, StringComparison.Ordinal);
            next = prefix + next;
            return $"{oldName}  →  {next}";
        });

        PreviewText.Text = string.Join(Environment.NewLine, lines);
    }

    private void ContentDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        try
        {
            ErrorBar.IsOpen = false;
            _viewModel.BatchRenameFilteredNodes(PrefixBox.Text, FindBox.Text, ReplaceBox.Text);
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorBar.Message = ex.Message;
            ErrorBar.IsOpen = true;
            args.Cancel = true;
        }
    }
}
