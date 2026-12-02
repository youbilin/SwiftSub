using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using SwiftSub.Native.Models;
using SwiftSub.ViewModels.Generator;
using SwiftSub.WinUI.Helpers;
using Windows.System;

namespace SwiftSub.WinUI.Controls;

public sealed partial class PolicyGroupAccordionCard : UserControl
{
    public PolicyGroupCardViewModel? Card
    {
        get => (PolicyGroupCardViewModel?)GetValue(CardProperty);
        set => SetValue(CardProperty, value);
    }

    public static readonly DependencyProperty CardProperty =
        DependencyProperty.Register(
            nameof(Card),
            typeof(PolicyGroupCardViewModel),
            typeof(PolicyGroupAccordionCard),
            new PropertyMetadata(null, OnCardChanged));

    public GeneratorViewModel? Workspace
    {
        get => (GeneratorViewModel?)GetValue(WorkspaceProperty);
        set => SetValue(WorkspaceProperty, value);
    }

    public static readonly DependencyProperty WorkspaceProperty =
        DependencyProperty.Register(
            nameof(Workspace),
            typeof(GeneratorViewModel),
            typeof(PolicyGroupAccordionCard),
            new PropertyMetadata(null));

    public event EventHandler<PolicyGroupCardViewModel>? OpenRulePickerRequested;
    public event EventHandler<RuleSetItem>? OpenRuleContentRequested;

    private string? _draggingMember;
    private int _dragStartIndex = -1;
    private bool _syncingCombos;
    private bool _subscribedToCard;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _searchDebounceTimer;

    public PolicyGroupAccordionCard()
    {
        InitializeComponent();
        Loaded += PolicyGroupAccordionCard_Loaded;
        Unloaded += PolicyGroupAccordionCard_Unloaded;
        ActualThemeChanged += (_, _) => UpdateExpandedVisualState();
    }

    private void PolicyGroupAccordionCard_Loaded(object sender, RoutedEventArgs e)
    {
        if (Card is not null && !_subscribedToCard)
        {
            Card.PropertyChanged += OnCardPropertyChanged;
            _subscribedToCard = true;
        }

        UpdateExpandedVisualState();
        SyncEditCombos();
    }

    private void PolicyGroupAccordionCard_Unloaded(object sender, RoutedEventArgs e)
    {
        _searchDebounceTimer?.Stop();
        if (Card is not null && _subscribedToCard)
        {
            Card.PropertyChanged -= OnCardPropertyChanged;
            _subscribedToCard = false;
        }
    }

    public bool FocusMemberSearchBox()
    {
        if (Card is null || !Card.IsExpanded || Card.IsSystemTarget)
        {
            return false;
        }

        if (Card.ActiveTab != GroupDetailTab.Nodes)
        {
            Card.ActiveTab = GroupDetailTab.Nodes;
        }

        if (!Card.ShowMemberSearch)
        {
            Card.IsMemberSearchForcedOpen = true;
            UpdateLayout();
        }

        if (MemberSearchBox.Visibility == Visibility.Visible)
        {
            MemberSearchBox.Focus(FocusState.Programmatic);
            MemberSearchBox.SelectAll();
            return true;
        }

        return false;
    }

    private static void OnCardChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not PolicyGroupAccordionCard self)
        {
            return;
        }

        if (e.OldValue is PolicyGroupCardViewModel oldCard && self._subscribedToCard)
        {
            oldCard.PropertyChanged -= self.OnCardPropertyChanged;
            self._subscribedToCard = false;
        }

        if (e.NewValue is PolicyGroupCardViewModel newCard)
        {
            newCard.PropertyChanged += self.OnCardPropertyChanged;
            self._subscribedToCard = true;
            self.UpdateExpandedVisualState();
            self.SyncEditCombos();
        }
    }

    private void OnCardPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PolicyGroupCardViewModel.IsExpanded))
        {
            UpdateExpandedVisualState();
        }
        else if (e.PropertyName is nameof(PolicyGroupCardViewModel.IsEditingSettings) or nameof(PolicyGroupCardViewModel.EditKind) or nameof(PolicyGroupCardViewModel.EditStrategy))
        {
            SyncEditCombos();
        }
    }

    private void UpdateExpandedVisualState()
    {
        if (Card is null)
        {
            return;
        }

        if (Card.IsExpanded)
        {
            CardBorder.BorderThickness = new Thickness(1.5);
            if (ThemeHelper.GetBrush(this, "SwiftBorderExpandedBrush") is { } b1)
            {
                CardBorder.BorderBrush = b1;
            }
            if (ThemeHelper.GetBrush(this, "SwiftBrandAccentSoftBrush") is { } b2)
            {
                HeaderBorder.Background = b2;
            }
        }
        else
        {
            CardBorder.BorderThickness = new Thickness(1);
            if (ThemeHelper.GetBrush(this, "SwiftBorderSubtleBrush") is { } b1)
            {
                CardBorder.BorderBrush = b1;
            }
            HeaderBorder.Background = null;
        }
    }

    private void SyncEditCombos()
    {
        if (Card is null)
        {
            return;
        }

        _syncingCombos = true;
        try
        {
            var kindTag = Card.EditKind.ToString();
            foreach (var obj in KindComboBox.Items)
            {
                if (obj is ComboBoxItem item && string.Equals(item.Tag as string, kindTag, StringComparison.Ordinal))
                {
                    KindComboBox.SelectedItem = item;
                    break;
                }
            }

            foreach (var obj in StrategyComboBox.Items)
            {
                if (obj is ComboBoxItem item && string.Equals(item.Tag as string, Card.EditStrategy, StringComparison.Ordinal))
                {
                    StrategyComboBox.SelectedItem = item;
                    break;
                }
            }
        }
        finally
        {
            _syncingCombos = false;
        }
    }

    private void ToggleExpand_Click(object sender, RoutedEventArgs e)
    {
        if (Card is not null)
        {
            Workspace?.ToggleExpandGroup(Card);
        }
    }

    private void HeaderTitle_Tapped(object sender, TappedRoutedEventArgs e)
    {
        if (Card is not null)
        {
            Workspace?.ToggleExpandGroup(Card);
        }
    }

    private void EditSettings_Click(object sender, RoutedEventArgs e)
    {
        if (Card is null || Workspace is null)
        {
            return;
        }

        if (!Card.IsExpanded)
        {
            Workspace.ToggleExpandGroup(Card);
        }

        Card.IsEditingSettings = !Card.IsEditingSettings;
        SyncEditCombos();
    }

    private void DeleteGroup_Click(object sender, RoutedEventArgs e)
    {
        if (Card is not null)
        {
            Workspace?.DeletePolicyGroup(Card);
        }
    }

    private void GroupEnabled_Toggled(object sender, RoutedEventArgs e)
    {
        if (Card is null || Workspace is null || sender is not ToggleSwitch toggle)
        {
            return;
        }

        if (Card.Enabled != toggle.IsOn)
        {
            Workspace.TogglePolicyGroupEnabled(Card, toggle.IsOn);
        }
    }

    private void KindComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingCombos || Card is null)
        {
            return;
        }

        if (KindComboBox.SelectedItem is ComboBoxItem { Tag: string tag } && Enum.TryParse<GroupKind>(tag, out var parsed))
        {
            Card.EditKind = parsed;
        }
    }

    private void StrategyComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingCombos || Card is null)
        {
            return;
        }

        if (StrategyComboBox.SelectedItem is ComboBoxItem { Tag: string tag })
        {
            Card.EditStrategy = tag;
        }
    }

    private void ResetBuiltinDefaults_Click(object sender, RoutedEventArgs e)
    {
        if (Card is not null)
        {
            Workspace?.ResetBuiltinGroupDefaults(Card);
        }
    }

    private void CancelEditSettings_Click(object sender, RoutedEventArgs e)
    {
        if (Card is not null)
        {
            Card.IsEditingSettings = false;
            Workspace?.LoadGroupDetail(Card);
        }
    }

    private void EditSettingsInput_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter && Card is not null)
        {
            e.Handled = true;
            Workspace?.SavePolicyGroupSettings(Card);
        }
    }

    private void SaveSettings_Click(object sender, RoutedEventArgs e)
    {
        if (Card is not null)
        {
            Workspace?.SavePolicyGroupSettings(Card);
        }
    }

    private void NodesTab_Click(object sender, RoutedEventArgs e)
    {
        ThemeHelper.KeepChecked(sender);
        if (Card is not null)
        {
            Card.ActiveTab = GroupDetailTab.Nodes;
        }
    }

    private void RulesTab_Click(object sender, RoutedEventArgs e)
    {
        ThemeHelper.KeepChecked(sender);
        if (Card is not null)
        {
            Card.ActiveTab = GroupDetailTab.Rules;
        }
    }

    private void AddRulesButton_Click(object sender, RoutedEventArgs e)
    {
        if (Card is not null)
        {
            OpenRulePickerRequested?.Invoke(this, Card);
        }
    }

    private void IncludeAllNodes_Toggled(object sender, RoutedEventArgs e)
    {
        if (Card is null || Workspace is null || sender is not ToggleSwitch toggle)
        {
            return;
        }

        if (Card.IncludeAllNodes != toggle.IsOn)
        {
            Workspace.SetGroupIncludeAllNodes(Card, toggle.IsOn);
        }
    }

    private void BatchSelectFiltered_Click(object sender, RoutedEventArgs e)
    {
        if (Card is not null)
        {
            Workspace?.BatchSetFilteredMembers(Card, included: true);
        }
    }

    private void BatchDeselectFiltered_Click(object sender, RoutedEventArgs e)
    {
        if (Card is not null)
        {
            Workspace?.BatchSetFilteredMembers(Card, included: false);
        }
    }

    private void ClearMembers_Click(object sender, RoutedEventArgs e)
    {
        if (Card is not null)
        {
            Workspace?.ClearGroupMembers(Card);
        }
    }

    private void MemberSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (Card is null || !Card.IsExpanded)
        {
            return;
        }

        if (_searchDebounceTimer is null)
        {
            _searchDebounceTimer = DispatcherQueue.CreateTimer();
            _searchDebounceTimer.Interval = TimeSpan.FromMilliseconds(120);
            _searchDebounceTimer.IsRepeating = false;
            _searchDebounceTimer.Tick += (_, _) =>
            {
                if (Card is not null && Card.IsExpanded)
                {
                    Workspace?.LoadGroupDetail(Card);
                }
            };
        }

        _searchDebounceTimer.Stop();
        _searchDebounceTimer.Start();
    }

    private void MemberSearchBox_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape && Card is not null)
        {
            _searchDebounceTimer?.Stop();
            Card.MemberSearchQuery = string.Empty;
            Card.IsMemberSearchForcedOpen = false;
            Workspace?.LoadGroupDetail(Card);
            e.Handled = true;
        }
    }

    private void RemoveSelectedMember_Click(object sender, RoutedEventArgs e)
    {
        if (Card is not null && sender is FrameworkElement { Tag: string member })
        {
            Workspace?.SetGroupMember(Card, member, included: false);
        }
    }

    private void CandidateCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (Card is not null && sender is CheckBox { Tag: string member } cb)
        {
            Workspace?.SetGroupMember(Card, member, cb.IsChecked == true);
        }
    }

    private void MembersListView_DragItemsStarting(object sender, DragItemsStartingEventArgs e)
    {
        if (Card is null || e.Items.FirstOrDefault() is not string member)
        {
            return;
        }

        _draggingMember = member;
        _dragStartIndex = Card.SelectedMembers.IndexOf(member);
    }

    private void MembersListView_DragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args)
    {
        if (Card is null || Workspace is null || string.IsNullOrWhiteSpace(_draggingMember))
        {
            return;
        }

        var from = _draggingMember;
        var oldIndex = _dragStartIndex;
        _draggingMember = null;
        _dragStartIndex = -1;

        var newIndex = Card.SelectedMembers.IndexOf(from);
        if (newIndex < 0 || newIndex == oldIndex || Card.SelectedMembers.Count < 2)
        {
            return;
        }

        string? to = newIndex < oldIndex
            ? (newIndex + 1 < Card.SelectedMembers.Count ? Card.SelectedMembers[newIndex + 1] : null)
            : (newIndex - 1 >= 0 ? Card.SelectedMembers[newIndex - 1] : null);

        if (!string.IsNullOrWhiteSpace(to))
        {
            Workspace.ReorderGroupMember(Card, from, to);
        }
    }

    private void OpenRuleContent_Click(object sender, RoutedEventArgs e)
    {
        if (Card is not null && sender is FrameworkElement { Tag: string ruleId })
        {
            var item = Card.RuleSets.FirstOrDefault(r => r.Id == ruleId);
            if (item is not null)
            {
                OpenRuleContentRequested?.Invoke(this, item);
            }
        }
    }

    private void RemoveRuleSet_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string ruleId })
        {
            Workspace?.RemoveRuleSet(ruleId);
        }
    }

    private void RuleSetEnabled_Toggled(object sender, RoutedEventArgs e)
    {
        if (Card is null || Workspace is null || sender is not ToggleSwitch { Tag: string ruleId } toggle)
        {
            return;
        }

        var existing = Card.RuleSets.FirstOrDefault(r => r.Id == ruleId);
        if (existing is not null && existing.Enabled != toggle.IsOn)
        {
            Workspace.ToggleRuleSet(ruleId, toggle.IsOn);
        }
    }

    private void DeleteManualRule_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: uint idx })
        {
            Workspace?.DeleteManualRule(idx);
        }
    }

    private void ManualRuleEnabled_Toggled(object sender, RoutedEventArgs e)
    {
        if (Card is null || Workspace is null || sender is not ToggleSwitch { Tag: uint idx } toggle)
        {
            return;
        }

        var existing = Card.ManualRules.FirstOrDefault(r => r.Index == idx);
        if (existing is not null && existing.Enabled != toggle.IsOn)
        {
            Workspace.ToggleManualRule(idx, toggle.IsOn);
        }
    }
}
