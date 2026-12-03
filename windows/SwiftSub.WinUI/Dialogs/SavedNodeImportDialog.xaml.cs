using Microsoft.UI.Xaml.Controls;
using SwiftSub.Native.Models;
using SwiftSub.ViewModels.Configs;
using SwiftSub.WinUI.Helpers;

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
        else
        {
            IsPrimaryButtonEnabled = false;
            ThemeHelper.SetInfoBar(ErrorBar, "暂无可用的订阅源，请先在「生成」页导入订阅。");
        }
    }

    private void ContentDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        ThemeHelper.SetInfoBar(ErrorBar, null);
        if (SourceComboBox.SelectedIndex < 0 || SourceComboBox.SelectedIndex >= _sources.Count)
        {
            ThemeHelper.SetInfoBar(ErrorBar, "请先选择一个订阅源。");
            args.Cancel = true;
            return;
        }

        try
        {
            var sub = _sources[SourceComboBox.SelectedIndex];
            _viewModel.ImportNodesFromSource(sub.Id, ReplaceRemovedCheckBox.IsChecked == true);
        }
        catch (SwiftSubEngineException ex)
        {
            ThemeHelper.SetInfoBar(ErrorBar, ex.Message);
            args.Cancel = true;
        }
    }
}
