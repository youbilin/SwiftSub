using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SwiftSub.Native.Models;
using SwiftSub.ViewModels.Generator;
using SwiftSub.ViewModels.Settings;
using SwiftSub.WinUI.Helpers;

namespace SwiftSub.WinUI.Dialogs;

public sealed partial class WorkspaceRuleCatalogItem : ObservableObject
{
    public string Id { get; }
    public string Name { get; }
    public bool IsSelectable { get; }
    public bool ShowCurrentTargetBadge { get; }
    public string CurrentTargetBadge { get; }
    public string SourceLabel { get; }

    [ObservableProperty]
    public partial bool IsChecked { get; set; }

    public WorkspaceRuleCatalogItem(
        string id,
        string name,
        bool isChecked,
        bool isSelectable,
        bool showCurrentTargetBadge,
        string currentTargetBadge,
        string sourceLabel)
    {
        Id = id;
        Name = name;
        IsChecked = isChecked;
        IsSelectable = isSelectable;
        ShowCurrentTargetBadge = showCurrentTargetBadge;
        CurrentTargetBadge = currentTargetBadge;
        SourceLabel = sourceLabel;
    }
}

public sealed partial class WorkspaceRulePickerDialog : ContentDialog
{
    private readonly Func<string, string?, string?, IReadOnlyList<RuleCatalogCandidate>> _searchCatalog;
    private readonly Action<string, IReadOnlyList<string>, bool> _addCatalogRules;
    private readonly Action<string, string> _addCustomRuleUrl;
    private readonly Action<string, string> _addManualRule;
    private readonly string _targetGroupName;
    private readonly HashSet<string> _selectedRuleIds = new(StringComparer.Ordinal);
    private DispatcherQueueTimer? _searchDebounceTimer;
    private int _activeTab;
    private bool _initializingSources = true;

    public bool DidMutate { get; private set; }

    public WorkspaceRulePickerDialog(GeneratorViewModel viewModel, string targetGroupName)
        : this(
            targetGroupName,
            supportsMoveExisting: true,
            searchCatalog: (target, src, q) => viewModel.SearchRuleCatalog(target, src, q),
            addCatalogRules: (target, ids, move) => viewModel.AddCatalogRulesToGroup(target, ids, move),
            addCustomRuleUrl: (target, url) => _ = viewModel.AddCustomRuleUrl(target, url),
            addManualRule: (target, line) => viewModel.UpsertManualRule(null, target, line))
    {
        ArgumentNullException.ThrowIfNull(viewModel);
    }

    public WorkspaceRulePickerDialog(TemplatesViewModel viewModel, string targetGroupName)
        : this(
            targetGroupName,
            supportsMoveExisting: false,
            searchCatalog: (target, src, q) => viewModel.SearchRuleCatalog(target, src, q),
            addCatalogRules: (target, ids, _) =>
            {
                foreach (var id in ids)
                {
                    if (!viewModel.MutateEditor(new TemplateEditorAction.AddCatalogRule(target, id)))
                    {
                        throw new SwiftSubEngineException(EngineErrorKind.Validation, viewModel.ErrorMessage ?? "添加内置规则集失败");
                    }
                }
            },
            addCustomRuleUrl: (target, url) =>
            {
                if (!viewModel.MutateEditor(new TemplateEditorAction.AddCustomRuleUrl(target, url)))
                {
                    throw new SwiftSubEngineException(EngineErrorKind.Validation, viewModel.ErrorMessage ?? "添加自定义规则链接失败");
                }
            },
            addManualRule: (target, line) =>
            {
                if (!viewModel.MutateEditor(new TemplateEditorAction.UpsertManualRule(null, target, line)))
                {
                    throw new SwiftSubEngineException(EngineErrorKind.Validation, viewModel.ErrorMessage ?? "添加手写规则失败");
                }
            })
    {
        ArgumentNullException.ThrowIfNull(viewModel);
    }

    private WorkspaceRulePickerDialog(
        string targetGroupName,
        bool supportsMoveExisting,
        Func<string, string?, string?, IReadOnlyList<RuleCatalogCandidate>> searchCatalog,
        Action<string, IReadOnlyList<string>, bool> addCatalogRules,
        Action<string, string> addCustomRuleUrl,
        Action<string, string> addManualRule)
    {
        _targetGroupName = targetGroupName;
        _searchCatalog = searchCatalog;
        _addCatalogRules = addCatalogRules;
        _addCustomRuleUrl = addCustomRuleUrl;
        _addManualRule = addManualRule;
        InitializeComponent();

        Title = $"为「{targetGroupName}」添加规则";
        MoveExistingCheckBox.Visibility = supportsMoveExisting ? Visibility.Visible : Visibility.Collapsed;
        RuleComposer.TargetGroupName = targetGroupName;

        var all = _searchCatalog(_targetGroupName, null, null);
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
        Closed += (_, _) => _searchDebounceTimer?.Stop();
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
        ThemeHelper.SetInfoBar(ErrorBar, null);
        UpdatePrimaryButtonLabel();
        if (tab == 2)
        {
            RuleComposer.FocusActiveInput();
        }
    }

    private void UpdatePrimaryButtonLabel()
    {
        if (_activeTab == 0 && _selectedRuleIds.Count > 0)
        {
            PrimaryButtonText = $"添加到此策略组 ({_selectedRuleIds.Count})";
        }
        else if (_activeTab == 2 && RuleComposer.CurrentRuleCount > 0)
        {
            PrimaryButtonText = $"添加到此策略组 ({RuleComposer.CurrentRuleCount})";
        }
        else
        {
            PrimaryButtonText = "添加到此策略组";
        }
    }

    private void RuleComposer_InputChanged(object? sender, EventArgs e)
    {
        ThemeHelper.SetInfoBar(ErrorBar, null);
        UpdatePrimaryButtonLabel();
    }

    private void RuleComposer_SubmitRequested(object? sender, EventArgs e)
    {
        if (TryCommitCurrentTab())
        {
            Hide();
        }
    }

    private void CatalogFilter_Changed(object sender, TextChangedEventArgs e)
    {
        ThemeHelper.Debounce(DispatcherQueue, ref _searchDebounceTimer, 90, ReloadCatalog);
    }

    private void SourceFilterBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_initializingSources)
        {
            _searchDebounceTimer?.Stop();
            ReloadCatalog();
        }
    }

    private void CatalogItemCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: WorkspaceRuleCatalogItem item } cb)
        {
            return;
        }

        var isChecked = cb.IsChecked == true;
        item.IsChecked = isChecked;
        if (isChecked)
        {
            _selectedRuleIds.Add(item.Id);
        }
        else
        {
            _selectedRuleIds.Remove(item.Id);
        }

        UpdatePrimaryButtonLabel();
    }

    private void ReloadCatalog()
    {
        var sourceFilter = SourceFilterBox.SelectedIndex > 0 ? SourceFilterBox.SelectedItem as string : null;
        var query = string.IsNullOrWhiteSpace(CatalogSearchBox.Text) ? null : CatalogSearchBox.Text.Trim();
        var items = _searchCatalog(_targetGroupName, sourceFilter, query);

        var rows = new List<WorkspaceRuleCatalogItem>(items.Count);
        foreach (var item in items)
        {
            var showMoveBadge = !string.IsNullOrWhiteSpace(item.CurrentTarget) && !item.AddedInTarget;
            rows.Add(new WorkspaceRuleCatalogItem(
                id: item.Id,
                name: item.Name,
                isChecked: item.AddedInTarget || _selectedRuleIds.Contains(item.Id),
                isSelectable: !item.AddedInTarget,
                showCurrentTargetBadge: showMoveBadge,
                currentTargetBadge: showMoveBadge ? $"当前在 {item.CurrentTarget}" : string.Empty,
                sourceLabel: $"{item.Source} · {item.Format}"));
        }

        CatalogListView.ItemsSource = rows;
        EmptyCatalogText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ContentDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        if (!TryCommitCurrentTab())
        {
            args.Cancel = true;
        }
    }

    private bool TryCommitCurrentTab()
    {
        try
        {
            ThemeHelper.SetInfoBar(ErrorBar, null);
            if (_activeTab == 0)
            {
                if (_selectedRuleIds.Count == 0)
                {
                    ThemeHelper.SetInfoBar(ErrorBar, "请至少勾选一条规则集。");
                    return false;
                }

                _addCatalogRules(_targetGroupName, [.. _selectedRuleIds], MoveExistingCheckBox.IsChecked == true);
                DidMutate = true;
                return true;
            }
            else if (_activeTab == 1)
            {
                var url = CustomUrlBox.Text.Trim();
                if (string.IsNullOrWhiteSpace(url))
                {
                    ThemeHelper.SetInfoBar(ErrorBar, "请输入规则集链接。");
                    return false;
                }

                _addCustomRuleUrl(_targetGroupName, url);
                DidMutate = true;
                return true;
            }
            else
            {
                if (!RuleComposer.TryBuildSubmission(
                    ensureTarget: false,
                    out var payload,
                    out _,
                    out var errorMessage))
                {
                    ThemeHelper.SetInfoBar(ErrorBar, errorMessage);
                    return false;
                }

                _addManualRule(_targetGroupName, payload);
                DidMutate = true;
                return true;
            }
        }
        catch (SwiftSubEngineException ex)
        {
            ThemeHelper.SetInfoBar(ErrorBar, ex.Message);
            return false;
        }
    }
}
