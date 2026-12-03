using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SwiftSub.Native.Models;
using SwiftSub.ViewModels.Configs;
using SwiftSub.WinUI.Helpers;

namespace SwiftSub.WinUI.Dialogs;

public sealed partial class SavedRuleCatalogItem : ObservableObject
{
    public string Url { get; }
    public string Name { get; }
    public string SourceLabel { get; }

    [ObservableProperty]
    public partial bool IsChecked { get; set; }

    public SavedRuleCatalogItem(string url, string name, string sourceLabel, bool isChecked)
    {
        Url = url;
        Name = name;
        SourceLabel = sourceLabel;
        IsChecked = isChecked;
    }
}

public sealed partial class SavedRulePickerDialog : ContentDialog
{
    private readonly SavedConfigEditorViewModel _viewModel;
    private readonly List<RuleCatalogCandidate> _allCatalog;
    private readonly HashSet<string> _selectedUrls = new(StringComparer.Ordinal);
    private DispatcherQueueTimer? _searchDebounceTimer;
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
        CatalogBtn.Content = $"规则库多选 ({_allCatalog.Count})";
        Loaded += (_, _) => RenderCatalog();
        Closed += (_, _) => _searchDebounceTimer?.Stop();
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
        ThemeHelper.SetInfoBar(ErrorBar, null);
        UpdatePrimaryButtonLabel();
    }

    private void UpdatePrimaryButtonLabel()
    {
        PrimaryButtonText = _activeTab == 0 && _selectedUrls.Count > 0
            ? $"添加 ({_selectedUrls.Count})"
            : "添加";
    }

    private void CatalogSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        ThemeHelper.Debounce(DispatcherQueue, ref _searchDebounceTimer, 90, RenderCatalog);
    }

    private void CatalogCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: SavedRuleCatalogItem item } cb)
        {
            return;
        }

        var isChecked = cb.IsChecked == true;
        item.IsChecked = isChecked;
        if (isChecked) _selectedUrls.Add(item.Url);
        else _selectedUrls.Remove(item.Url);
        UpdatePrimaryButtonLabel();
    }

    private void RenderCatalog()
    {
        var q = CatalogSearchBox.Text.Trim();
        var rows = new List<SavedRuleCatalogItem>(_allCatalog.Count);

        foreach (var item in _allCatalog)
        {
            if (!string.IsNullOrEmpty(q)
                && !item.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                && !item.Id.Contains(q, StringComparison.OrdinalIgnoreCase)
                && !item.Source.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            rows.Add(new SavedRuleCatalogItem(
                item.Url,
                item.Name,
                $"{item.Source} · {item.Format}",
                _selectedUrls.Contains(item.Url)));
        }

        CatalogListView.ItemsSource = rows;
        EmptyCatalogText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ContentDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var target = TargetGroupCombo.SelectedItem as string ?? "DIRECT";
        ThemeHelper.SetInfoBar(ErrorBar, null);

        if (_activeTab == 0)
        {
            if (_selectedUrls.Count == 0)
            {
                ThemeHelper.SetInfoBar(ErrorBar, "请至少选择一条规则集。");
                args.Cancel = true;
                return;
            }

            foreach (var url in _selectedUrls)
            {
                if (!_viewModel.Mutate(new SavedEditorAction.AddRuleSetUrl(target, url)))
                {
                    ThemeHelper.SetInfoBar(ErrorBar, _viewModel.ErrorMessage ?? "添加规则集失败");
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
                ThemeHelper.SetInfoBar(ErrorBar, "请输入规则集 URL。");
                args.Cancel = true;
                return;
            }

            if (!_viewModel.Mutate(new SavedEditorAction.AddRuleSetUrl(target, url)))
            {
                ThemeHelper.SetInfoBar(ErrorBar, _viewModel.ErrorMessage ?? "添加规则集失败");
                args.Cancel = true;
            }
        }
        else
        {
            var line = ManualRuleBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(line))
            {
                ThemeHelper.SetInfoBar(ErrorBar, "请输入规则行。");
                args.Cancel = true;
                return;
            }

            if (line.Split(',').Length == 2)
            {
                line = $"{line},{target}";
            }

            if (!_viewModel.Mutate(new SavedEditorAction.AddRule(line)))
            {
                ThemeHelper.SetInfoBar(ErrorBar, _viewModel.ErrorMessage ?? "添加手写规则失败");
                args.Cancel = true;
            }
        }
    }
}
