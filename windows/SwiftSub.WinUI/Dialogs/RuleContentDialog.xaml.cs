using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SwiftSub.Native.Models;
using SwiftSub.ViewModels.Generator;
using SwiftSub.WinUI.Helpers;

namespace SwiftSub.WinUI.Dialogs;

public sealed partial class RuleContentDialog : ContentDialog
{
    private readonly GeneratorViewModel _viewModel;
    private readonly RuleSetItem _ruleSet;
    private ulong _pendingRequestId;
    private string _fullContent = string.Empty;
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

        _viewModel.RuleContentLoaded += OnRuleContentLoaded;
        Closed += (_, _) => _viewModel.RuleContentLoaded -= OnRuleContentLoaded;

        RequestContent(forceRefresh: false);
    }

    private void RequestContent(bool forceRefresh)
    {
        LoadingRing.IsActive = true;
        ErrorBar.IsOpen = false;
        StatusText.Text = forceRefresh ? "正在从上游重新拉取规则正文…" : "正在加载规则正文…";
        try
        {
            _pendingRequestId = _viewModel.RequestRuleContent(_ruleSet.Id, forceRefresh);
        }
        catch (SwiftSubEngineException ex)
        {
            LoadingRing.IsActive = false;
            ErrorBar.Message = ex.Message;
            ErrorBar.IsOpen = true;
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
            ErrorBar.Message = ev.Result.Error ?? "规则正文加载失败";
            ErrorBar.IsOpen = true;
            StatusText.Text = "加载失败";
            return;
        }

        _fullContent = ev.Result.Content;
        _allLines = _fullContent.Split(["\r\n", "\n"], StringSplitOptions.None);
        EditContentBox.Text = _fullContent;
        RevertOverrideButton.Visibility = ev.Result.IsLocalOverride ? Visibility.Visible : Visibility.Collapsed;
        StatusText.Text = $"{_allLines.Length} 行 · {(ev.Result.IsLocalOverride ? "本地覆写" : "上游缓存")} · 更新于 {UiFormat.FormatTimestamp(ev.Result.UpdatedAt)}";
        RenderReadOnlyLines();
    }

    private void RenderReadOnlyLines()
    {
        var query = FindBox.Text.Trim();
        var filtered = string.IsNullOrEmpty(query)
            ? _allLines
            : _allLines.Where(l => l.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();

        ReadOnlyLinesList.Items.Clear();
        var mono = (FontFamily)Application.Current.Resources["SwiftMonoFontFamily"];
        // Cap immediate UI item creation when viewing gigantic lists with no filter, while preserving search over all lines
        var displayCount = Math.Min(filtered.Length, 2000);
        for (int i = 0; i < displayCount; i++)
        {
            ReadOnlyLinesList.Items.Add(new TextBlock
            {
                Text = filtered[i],
                FontFamily = mono,
                FontSize = 12,
                IsTextSelectionEnabled = true,
            });
        }

        if (filtered.Length > displayCount)
        {
            ReadOnlyLinesList.Items.Add(new TextBlock
            {
                Text = $"… 共 {filtered.Length} 行，请输入上方搜索词精确定位",
                FontSize = 11,
                Opacity = 0.7,
            });
        }
    }

    private void EditModeToggle_Click(object sender, RoutedEventArgs e)
    {
        var editing = EditModeToggle.IsChecked == true;
        ReadOnlyLinesList.Visibility = editing ? Visibility.Collapsed : Visibility.Visible;
        EditContentBox.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
        IsPrimaryButtonEnabled = editing;
    }

    private void FindBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (EditModeToggle.IsChecked != true)
        {
            RenderReadOnlyLines();
        }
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
            ErrorBar.Message = ex.Message;
            ErrorBar.IsOpen = true;
        }
    }

    private void ContentDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        try
        {
            ErrorBar.IsOpen = false;
            _viewModel.SaveRuleContentOverride(_ruleSet.Id, EditContentBox.Text, draftOnly: false);
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorBar.Message = ex.Message;
            ErrorBar.IsOpen = true;
            args.Cancel = true;
        }
    }
}
