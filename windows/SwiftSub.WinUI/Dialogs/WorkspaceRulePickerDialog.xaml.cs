using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SwiftSub.Native.Models;
using SwiftSub.ViewModels.Generator;
using SwiftSub.WinUI.Helpers;

namespace SwiftSub.WinUI.Dialogs;

public sealed partial class WorkspaceRulePickerDialog : ContentDialog
{
    private readonly GeneratorViewModel _viewModel;
    private readonly string _targetGroupName;
    private readonly HashSet<string> _selectedRuleIds = new(StringComparer.Ordinal);
    private int _activeTab;
    private bool _initializingSources = true;

    public WorkspaceRulePickerDialog(GeneratorViewModel viewModel, string targetGroupName)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        _viewModel = viewModel;
        _targetGroupName = targetGroupName;
        InitializeComponent();

        Title = $"为「{targetGroupName}」添加规则";

        var all = _viewModel.SearchRuleCatalog(_targetGroupName, null, null);
        CatalogTabBtn.Content = $"内置规则库 ({all.Count})";
        var sources = all.Select(c => c.Source).Distinct(StringComparer.Ordinal).OrderBy(s => s, StringComparer.Ordinal).ToList();
        SourceFilterBox.Items.Add("全部来源");
        foreach (var src in sources)
        {
            SourceFilterBox.Items.Add(src);
        }

        SourceFilterBox.SelectedIndex = 0;
        _initializingSources = false;
        Loaded += (_, _) => ReloadCatalog();
    }

    private void CatalogTab_Click(object sender, RoutedEventArgs e) => SetActiveTab(0);
    private void CustomUrlTab_Click(object sender, RoutedEventArgs e) => SetActiveTab(1);
    private void ManualTab_Click(object sender, RoutedEventArgs e) => SetActiveTab(2);

    private void SetActiveTab(int tab)
    {
        _activeTab = tab;
        CatalogTabBtn.IsChecked = tab == 0;
        CustomUrlTabBtn.IsChecked = tab == 1;
        ManualTabBtn.IsChecked = tab == 2;
        CatalogPanel.Visibility = tab == 0 ? Visibility.Visible : Visibility.Collapsed;
        CustomUrlPanel.Visibility = tab == 1 ? Visibility.Visible : Visibility.Collapsed;
        ManualPanel.Visibility = tab == 2 ? Visibility.Visible : Visibility.Collapsed;
        ErrorBar.IsOpen = false;
        UpdatePrimaryButtonLabel();
    }

    private void UpdatePrimaryButtonLabel()
    {
        PrimaryButtonText = _activeTab == 0 && _selectedRuleIds.Count > 0
            ? $"添加到此策略组 ({_selectedRuleIds.Count})"
            : "添加到此策略组";
    }

    private void CatalogFilter_Changed(object sender, TextChangedEventArgs e) => ReloadCatalog();

    private void SourceFilterBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_initializingSources)
        {
            ReloadCatalog();
        }
    }

    private void ReloadCatalog()
    {
        var sourceFilter = SourceFilterBox.SelectedIndex > 0 ? SourceFilterBox.SelectedItem as string : null;
        var query = string.IsNullOrWhiteSpace(CatalogSearchBox.Text) ? null : CatalogSearchBox.Text.Trim();
        var items = _viewModel.SearchRuleCatalog(_targetGroupName, sourceFilter, query);

        CatalogListView.Items.Clear();
        if (items.Count == 0)
        {
            CatalogListView.Items.Add(new TextBlock
            {
                Text = "没有匹配的内置规则集",
                FontSize = 12,
                Opacity = 0.7,
                Margin = new Thickness(4, 12, 4, 12),
            });
            return;
        }

        var warningBg = ThemeHelper.GetBrush(this, "SwiftWarningBgBrush");
        var warningFg = ThemeHelper.GetBrush(this, "SwiftWarningBrush");

        foreach (var item in items)
        {
            var grid = new Grid { ColumnSpacing = 8 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var cb = new CheckBox
            {
                Content = item.Name,
                IsChecked = item.AddedInTarget || _selectedRuleIds.Contains(item.Id),
                IsEnabled = !item.AddedInTarget,
            };
            var ruleId = item.Id;
            cb.Click += (_, _) =>
            {
                if (cb.IsChecked == true)
                {
                    _selectedRuleIds.Add(ruleId);
                }
                else
                {
                    _selectedRuleIds.Remove(ruleId);
                }

                UpdatePrimaryButtonLabel();
            };
            Grid.SetColumn(cb, 0);
            grid.Children.Add(cb);

            if (!string.IsNullOrWhiteSpace(item.CurrentTarget) && !item.AddedInTarget)
            {
                var moveBadge = new Border
                {
                    Background = warningBg,
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(6, 1, 6, 1),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock
                    {
                        Text = $"当前在 {item.CurrentTarget}",
                        FontSize = 10,
                        Foreground = warningFg,
                    },
                };
                Grid.SetColumn(moveBadge, 1);
                grid.Children.Add(moveBadge);
            }

            var sourceTag = new TextBlock
            {
                Text = $"{item.Source} · {item.Format}",
                FontSize = 11,
                Opacity = 0.7,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(sourceTag, 2);
            grid.Children.Add(sourceTag);

            CatalogListView.Items.Add(grid);
        }
    }

    private void ContentDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        try
        {
            ErrorBar.IsOpen = false;
            if (_activeTab == 0)
            {
                if (_selectedRuleIds.Count == 0)
                {
                    ErrorBar.Message = "请至少勾选一条规则集。";
                    ErrorBar.IsOpen = true;
                    args.Cancel = true;
                    return;
                }

                _viewModel.AddCatalogRulesToGroup(_targetGroupName, [.. _selectedRuleIds], MoveExistingCheckBox.IsChecked == true);
            }
            else if (_activeTab == 1)
            {
                var url = CustomUrlBox.Text.Trim();
                if (string.IsNullOrWhiteSpace(url))
                {
                    ErrorBar.Message = "请输入规则集链接。";
                    ErrorBar.IsOpen = true;
                    args.Cancel = true;
                    return;
                }

                _viewModel.AddCustomRuleUrl(_targetGroupName, url);
            }
            else
            {
                var line = ManualRuleBox.Text.Trim();
                if (string.IsNullOrWhiteSpace(line))
                {
                    ErrorBar.Message = "请输入手写规则行。";
                    ErrorBar.IsOpen = true;
                    args.Cancel = true;
                    return;
                }

                _viewModel.UpsertManualRule(null, _targetGroupName, line);
            }
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorBar.Message = ex.Message;
            ErrorBar.IsOpen = true;
            args.Cancel = true;
        }
    }
}
