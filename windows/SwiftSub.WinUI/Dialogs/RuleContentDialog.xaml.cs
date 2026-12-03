using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SwiftSub.Native.Models;
using SwiftSub.ViewModels.Generator;
using SwiftSub.WinUI.Helpers;

namespace SwiftSub.WinUI.Dialogs;

public sealed partial class RuleContentDialog : ContentDialog
{
    private readonly GeneratorViewModel _viewModel;
    private readonly RuleSetItem _ruleSet;
    private DispatcherQueueTimer? _findDebounceTimer;
    private ulong _pendingRequestId;
    private ulong _contentVersion;
    private ulong _editSyncedVersion;
    private string _fullContent = string.Empty;
    private string _baseStatus = "正在加载规则正文…";
    private string[] _allLines = [];

    public RuleContentDialog(GeneratorViewModel viewModel, RuleSetItem ruleSet)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(ruleSet);

        _viewModel = viewModel;
        _ruleSet = ruleSet;
        InitializeComponent();

        Title = $"规则正文 · {ruleSet.Name}";
        IsPrimaryButtonEnabled = false;
        RevertOverrideButton.Visibility = ruleSet.HasLocalOverride ? Visibility.Visible : Visibility.Collapsed;

        Opened += OnDialogOpened;
        Closed += OnDialogClosed;
    }

    private void OnDialogOpened(ContentDialog sender, ContentDialogOpenedEventArgs args)
    {
        _viewModel.RuleContentLoaded -= OnRuleContentLoaded;
        _viewModel.RuleContentLoaded += OnRuleContentLoaded;
        RequestContent(forceRefresh: false);
    }

    private void OnDialogClosed(ContentDialog sender, ContentDialogClosedEventArgs args)
    {
        _findDebounceTimer?.Stop();
        _viewModel.RuleContentLoaded -= OnRuleContentLoaded;
    }

    private void RequestContent(bool forceRefresh)
    {
        LoadingRing.IsActive = true;
        ThemeHelper.SetInfoBar(ErrorBar, null);
        _baseStatus = forceRefresh ? "正在从上游重新拉取规则正文…" : "正在加载规则正文…";
        StatusText.Text = _baseStatus;
        try
        {
            _pendingRequestId = _viewModel.RequestRuleContent(_ruleSet.Id, forceRefresh);
        }
        catch (SwiftSubEngineException ex)
        {
            LoadingRing.IsActive = false;
            ThemeHelper.SetInfoBar(ErrorBar, ex.Message);
        }
    }

    private void OnRuleContentLoaded(object? sender, EngineEvent.RuleContentLoaded ev)
    {
        if (ev.RequestId != _pendingRequestId || ev.RuleId != _ruleSet.Id)
        {
            return;
        }

        LoadingRing.IsActive = false;
        if (!ev.Result.Ok)
        {
            ThemeHelper.SetInfoBar(ErrorBar, ev.Result.Error ?? "规则正文加载失败");
            _baseStatus = "加载失败";
            StatusText.Text = _baseStatus;
            return;
        }

        _fullContent = ev.Result.Content;
        _allLines = _fullContent.Split(["\r\n", "\n"], StringSplitOptions.None);
        _contentVersion++;

        // Defer populating EditContentBox until edit mode is actually toggled so 50k+ line rules
        // open instantaneously in read-only virtualized ListView mode.
        if (EditModeToggle.IsChecked == true)
        {
            SyncEditBoxIfNeeded();
        }

        RevertOverrideButton.Visibility = ev.Result.IsLocalOverride ? Visibility.Visible : Visibility.Collapsed;
        _baseStatus = $"{_allLines.Length} 行 · {(ev.Result.IsLocalOverride ? "本地覆写" : "上游缓存")} · 更新于 {UiFormat.FormatTimestamp(ev.Result.UpdatedAt)}";
        RenderReadOnlyLines();
    }

    private void SyncEditBoxIfNeeded()
    {
        if (_editSyncedVersion != _contentVersion)
        {
            EditContentBox.Text = _fullContent;
            _editSyncedVersion = _contentVersion;
        }
    }

    private void RenderReadOnlyLines()
    {
        var query = FindBox.Text.Trim();
        if (string.IsNullOrEmpty(query))
        {
            ReadOnlyLinesList.ItemsSource = _allLines;
            StatusText.Text = _baseStatus;
            return;
        }

        var filtered = new List<string>();
        foreach (var line in _allLines)
        {
            if (line.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                filtered.Add(line);
            }
        }

        ReadOnlyLinesList.ItemsSource = filtered;
        StatusText.Text = $"匹配 {filtered.Count} / {_allLines.Length} 行 · {_baseStatus}";
    }

    private void EditModeToggle_Click(object sender, RoutedEventArgs e)
    {
        var editing = EditModeToggle.IsChecked == true;
        if (editing)
        {
            SyncEditBoxIfNeeded();
        }
        else
        {
            RenderReadOnlyLines();
        }

        ReadOnlyLinesList.Visibility = editing ? Visibility.Collapsed : Visibility.Visible;
        EditContentBox.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
        FindBox.IsEnabled = !editing;
        IsPrimaryButtonEnabled = editing;
    }

    private void FindBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (EditModeToggle.IsChecked == true)
        {
            return;
        }

        ThemeHelper.Debounce(DispatcherQueue, ref _findDebounceTimer, 100, RenderReadOnlyLines);
    }

    private void RefreshSource_Click(object sender, RoutedEventArgs e) => RequestContent(forceRefresh: true);

    private void RevertOverride_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _viewModel.RevertRuleContentOverride(_ruleSet.Id);
            RevertOverrideButton.Visibility = Visibility.Collapsed;
            RequestContent(forceRefresh: false);
        }
        catch (SwiftSubEngineException ex)
        {
            ThemeHelper.SetInfoBar(ErrorBar, ex.Message);
        }
    }

    private void ContentDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        try
        {
            ThemeHelper.SetInfoBar(ErrorBar, null);
            SyncEditBoxIfNeeded();
            _viewModel.SaveRuleContentOverride(_ruleSet.Id, EditContentBox.Text, draftOnly: false);
        }
        catch (SwiftSubEngineException ex)
        {
            ThemeHelper.SetInfoBar(ErrorBar, ex.Message);
            args.Cancel = true;
        }
    }
}
