using Microsoft.UI.Xaml.Controls;
using SwiftSub.Native.Models;
using SwiftSub.ViewModels.Configs;

namespace SwiftSub.WinUI.Dialogs;

public sealed partial class SavedNodeImportDialog : ContentDialog
{
    private readonly SavedConfigEditorViewModel _viewModel;
    private readonly List<SubscriptionHealth> _sources;

    public SavedNodeImportDialog(SavedConfigEditorViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        _viewModel = viewModel;
        InitializeComponent();

        var snap = _viewModel.GetSubscriptionsSnapshot();
        _sources = [.. snap.Subscriptions];
        foreach (var src in _sources)
        {
            SourceComboBox.Items.Add($"{src.Name} ({src.NodeCount} 节点)");
        }

        if (_sources.Count > 0)
        {
            SourceComboBox.SelectedIndex = 0;
        }
    }

    private void ContentDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        if (SourceComboBox.SelectedIndex < 0 || SourceComboBox.SelectedIndex >= _sources.Count)
        {
            ErrorBar.Message = "请先选择一个订阅源。";
            ErrorBar.IsOpen = true;
            args.Cancel = true;
            return;
        }

        try
        {
            ErrorBar.IsOpen = false;
            var sub = _sources[SourceComboBox.SelectedIndex];
            _viewModel.ImportNodesFromSource(sub.Id, ReplaceRemovedCheckBox.IsChecked == true);
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorBar.Message = ex.Message;
            ErrorBar.IsOpen = true;
            args.Cancel = true;
        }
    }
}
