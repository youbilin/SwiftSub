using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SwiftSub.Native.Models;
using SwiftSub.ViewModels.Configs;

namespace SwiftSub.WinUI.Dialogs;

public sealed partial class SavedRulePickerDialog : ContentDialog
{
    private readonly SavedConfigEditorViewModel _viewModel;
    private readonly List<RuleCatalogCandidate> _allCatalog;
    private readonly HashSet<string> _selectedUrls = new(StringComparer.Ordinal);
    private int _activeTab;

    public SavedRulePickerDialog(SavedConfigEditorViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        _viewModel = viewModel;
        InitializeComponent();

        foreach (var g in _viewModel.Groups)
        {
            TargetGroupCombo.Items.Add(g.Name);
        }

        TargetGroupCombo.Items.Add("DIRECT");
        TargetGroupCombo.Items.Add("REJECT");
        TargetGroupCombo.SelectedIndex = 0;

        _allCatalog = [.. _viewModel.SearchRuleCatalog("PROXY", null, null)];
        RenderCatalog();
    }

    private void CatalogBtn_Click(object sender, RoutedEventArgs e) => SetTab(0);
    private void UrlBtn_Click(object sender, RoutedEventArgs e) => SetTab(1);
    private void ManualBtn_Click(object sender, RoutedEventArgs e) => SetTab(2);

    private void SetTab(int tab)
    {
        _activeTab = tab;
        CatalogBtn.IsChecked = tab == 0;
        UrlBtn.IsChecked = tab == 1;
        ManualBtn.IsChecked = tab == 2;
        CatalogPanel.Visibility = tab == 0 ? Visibility.Visible : Visibility.Collapsed;
        UrlPanel.Visibility = tab == 1 ? Visibility.Visible : Visibility.Collapsed;
        ManualPanel.Visibility = tab == 2 ? Visibility.Visible : Visibility.Collapsed;
        ErrorBar.IsOpen = false;
    }

    private void CatalogSearchBox_TextChanged(object sender, TextChangedEventArgs e) => RenderCatalog();

    private void RenderCatalog()
    {
        var q = CatalogSearchBox.Text.Trim();
        CatalogListView.Items.Clear();

        foreach (var item in _allCatalog)
        {
            if (!string.IsNullOrEmpty(q)
                && !item.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                && !item.Id.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var url = item.Url;
            var cb = new CheckBox
            {
                Content = $"{item.Name} ({item.Source})",
                IsChecked = _selectedUrls.Contains(url),
            };
            cb.Click += (_, _) =>
            {
                if (cb.IsChecked == true) _selectedUrls.Add(url);
                else _selectedUrls.Remove(url);
            };
            CatalogListView.Items.Add(cb);
        }
    }

    private void ContentDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var target = TargetGroupCombo.SelectedItem as string ?? "DIRECT";
        ErrorBar.IsOpen = false;

        if (_activeTab == 0)
        {
            if (_selectedUrls.Count == 0)
            {
                ErrorBar.Message = "请至少选择一条规则集。";
                ErrorBar.IsOpen = true;
                args.Cancel = true;
                return;
            }

            foreach (var url in _selectedUrls)
            {
                if (!_viewModel.Mutate(new SavedEditorAction.AddRuleSetUrl(target, url)))
                {
                    ErrorBar.Message = _viewModel.ErrorMessage ?? "添加规则集失败";
                    ErrorBar.IsOpen = true;
                    args.Cancel = true;
                    return;
                }
            }
        }
        else if (_activeTab == 1)
        {
            var url = RuleUrlBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(url))
            {
                ErrorBar.Message = "请输入规则集 URL。";
                ErrorBar.IsOpen = true;
                args.Cancel = true;
                return;
            }

            if (!_viewModel.Mutate(new SavedEditorAction.AddRuleSetUrl(target, url)))
            {
                ErrorBar.Message = _viewModel.ErrorMessage ?? "添加规则集失败";
                ErrorBar.IsOpen = true;
                args.Cancel = true;
            }
        }
        else
        {
            var line = ManualRuleBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(line))
            {
                ErrorBar.Message = "请输入规则行。";
                ErrorBar.IsOpen = true;
                args.Cancel = true;
                return;
            }

            if (line.Split(',').Length == 2)
            {
                line = $"{line},{target}";
            }

            if (!_viewModel.Mutate(new SavedEditorAction.AddRule(line)))
            {
                ErrorBar.Message = _viewModel.ErrorMessage ?? "添加手写规则失败";
                ErrorBar.IsOpen = true;
                args.Cancel = true;
            }
        }
    }
}
