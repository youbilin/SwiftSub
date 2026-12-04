using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using SwiftSub.Native.Models;
using SwiftSub.ViewModels.Configs;
using SwiftSub.ViewModels.Services;
using SwiftSub.WinUI.Controls;
using SwiftSub.WinUI.Dialogs;
using SwiftSub.WinUI.Helpers;
using SwiftSub.WinUI.Shell;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace SwiftSub.WinUI.Views.Configs;

public sealed partial class SavedMemberCandidateItem : ObservableObject
{
    public string GroupName { get; }
    public string Name { get; }

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    public SavedMemberCandidateItem(string groupName, string name, bool isSelected)
    {
        GroupName = groupName;
        Name = name;
        IsSelected = isSelected;
    }
}

public sealed partial class SavedConfigEditorPage : Page, IShortcutHandlerPage
{
    public SavedConfigEditorViewModel ViewModel { get; }

    private readonly IClipboardService _clipboard;
    private readonly IFileDialogService _fileDialog;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _ruleSearchDebounceTimer;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _memberFilterDebounceTimer;
    private TextBlock? _expandedSubtitleText;
    private WrapPanel? _expandedChipsWrap;
    private string? _draggingNodeName;
    private int _dragStartIndex = -1;
    private bool _syncingBasicCombos;
    private bool _suppressInlineMemberRebuild;
    private bool _groupsDirty = true;
    private string _memberFilterQuery = string.Empty;

    public SavedConfigEditorPage()
    {
        ViewModel = App.Current.Services.GetRequiredService<SavedConfigEditorViewModel>();
        _clipboard = App.Current.Services.GetRequiredService<IClipboardService>();
        _fileDialog = App.Current.Services.GetRequiredService<IFileDialogService>();

        InitializeComponent();
        Loaded += SavedConfigEditorPage_Loaded;
        Unloaded += SavedConfigEditorPage_Unloaded;
        ActualThemeChanged += (_, _) => RerenderGroupsIfVisible();
    }

    private void SavedConfigEditorPage_Loaded(object sender, RoutedEventArgs e)
    {
        ViewModel.SnapshotApplied -= OnSnapshotApplied;
        ViewModel.SnapshotApplied += OnSnapshotApplied;
        App.Current.ThemeService.EffectiveThemeChanged -= OnEffectiveThemeChanged;
        App.Current.ThemeService.EffectiveThemeChanged += OnEffectiveThemeChanged;
        ViewModel.LoadActiveSession();
    }

    private void SavedConfigEditorPage_Unloaded(object sender, RoutedEventArgs e)
    {
        _ruleSearchDebounceTimer?.Stop();
        _memberFilterDebounceTimer?.Stop();
        ViewModel.SnapshotApplied -= OnSnapshotApplied;
        App.Current.ThemeService.EffectiveThemeChanged -= OnEffectiveThemeChanged;
    }

    private void OnEffectiveThemeChanged(object? sender, ElementTheme theme) => RerenderGroupsIfVisible();

    private void RerenderGroupsIfVisible()
    {
        if (ViewModel.ActiveTab == SavedEditorTab.Groups)
        {
            RenderGroupsHost();
        }
        else
        {
            _groupsDirty = true;
        }
    }

    private void OnSnapshotApplied(object? sender, EventArgs e)
    {
        SyncBasicCombos();
        if (!_suppressInlineMemberRebuild)
        {
            RerenderGroupsIfVisible();
        }
    }

    // -------------------------------------------------------------------------
    // IShortcutHandlerPage
    // -------------------------------------------------------------------------

    public bool HandleSaveShortcut()
    {
        ViewModel.CommitName(ConfigNameBox.Text);
        ViewModel.SaveCurrent();
        return true;
    }

    public bool HandleUndoShortcut()
    {
        if (!ViewModel.CanUndo) return false;
        ViewModel.Undo();
        return true;
    }

    public bool HandleRedoShortcut()
    {
        if (!ViewModel.CanRedo) return false;
        ViewModel.Redo();
        return true;
    }

    public bool HandleFindShortcut()
    {
        if (ViewModel.ActiveTab == SavedEditorTab.Rules)
        {
            SavedRuleSearchBox.Focus(FocusState.Programmatic);
            SavedRuleSearchBox.SelectAll();
            return true;
        }

        SavedNodeSearchBox.Focus(FocusState.Programmatic);
        SavedNodeSearchBox.SelectAll();
        return true;
    }

    public bool HandleEscapeShortcut()
    {
        var hadExpanded = ViewModel.ExpandedGroupName is not null;
        var dismissed = ViewModel.TryDismissInlineOverlay();
        if (dismissed)
        {
            if (hadExpanded)
            {
                _memberFilterQuery = string.Empty;
                RenderGroupsHost();
            }
            else if (string.IsNullOrEmpty(ViewModel.RuleSearchQuery))
            {
                SavedRuleSearchBox.Text = string.Empty;
            }
        }

        return dismissed;
    }

    // -------------------------------------------------------------------------
    // Top Toolbar Actions
    // -------------------------------------------------------------------------

    private void BackButton_Click(object sender, RoutedEventArgs e)
    {
        Frame?.Navigate(typeof(ConfigsLibraryPage), null, new SuppressNavigationTransitionInfo());
    }

    private void ConfigNameBox_LostFocus(object sender, RoutedEventArgs e)
    {
        ViewModel.CommitName(ConfigNameBox.Text);
    }

    private void ConfigNameBox_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            ViewModel.CommitName(ConfigNameBox.Text);
        }
    }

    private void SaveCurrentButton_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.CommitName(ConfigNameBox.Text);
        ViewModel.SaveCurrent();
    }

    private void ErrorInfoBar_Closed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        ViewModel.ErrorMessage = null;
    }

    private void MihomoInfoBar_Closed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        ViewModel.MihomoCheckSummary = null;
    }

    private async void HistoryButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var revisions = ViewModel.ListRevisions();
            var dialog = new ConfigHistoryDialog(ViewModel.Name, revisions);
            await ThemeHelper.ShowDialogAsync(dialog, this);
            if (dialog.SelectedRollbackRevisionId is long revId)
            {
                ViewModel.RollbackRevision(revId);
            }
        }
        catch (SwiftSubEngineException ex)
        {
            ViewModel.ErrorMessage = ex.Message;
        }
    }

    private async void ShowLanQr_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(ViewModel.LanUrl))
        {
            return;
        }

        try
        {
            var qr = ViewModel.EncodeQrSvg(ViewModel.LanUrl);
            await ThemeHelper.ShowDialogAsync(
                new QrCodeDialog(
                    title: $"局域网订阅 · {ViewModel.Name}",
                    content: ViewModel.LanUrl,
                    svg: qr.Svg,
                    showCredentialWarning: false,
                    suggestedFileName: $"{ViewModel.Name}-lan-qr",
                    _clipboard,
                    _fileDialog),
                this);
        }
        catch (SwiftSubEngineException ex)
        {
            ViewModel.ErrorMessage = ex.Message;
        }
    }

    private async void ExportSingbox_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dest = await _fileDialog.PickSaveFileAsync($"{ViewModel.Name}.sing-box", "sing-box JSON 配置", [".json"]);
            if (string.IsNullOrWhiteSpace(dest))
            {
                return;
            }

            ViewModel.ExportSingboxJson(dest);
        }
        catch (Exception ex) when (ex is SwiftSubEngineException or IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            ViewModel.ErrorMessage = ex.Message;
        }
    }

    private async void EditRawYaml_Click(object sender, RoutedEventArgs e)
    {
        await ThemeHelper.ShowDialogAsync(new SavedRawYamlDialog(ViewModel, _fileDialog), this);
    }

    private async void SaveCopy_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveCopyDialog(ViewModel.Name);
        if (await ThemeHelper.ShowDialogAsync(dialog, this) == ContentDialogResult.Primary)
        {
            ViewModel.Save(saveAsNew: true, newName: dialog.CopyName, acceptExternal: false);
        }
    }

    // -------------------------------------------------------------------------
    // Left Nodes Column
    // -------------------------------------------------------------------------

    private void ClearSavedNodeSearch_Click(object sender, RoutedEventArgs e)
    {
        SavedNodeSearchBox.Text = string.Empty;
        ViewModel.NodeSearchQuery = string.Empty;
        SavedNodesListView.Focus(FocusState.Programmatic);
    }

    private void SavedNodeSearchBox_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape)
        {
            SavedNodeSearchBox.Text = string.Empty;
            ViewModel.NodeSearchQuery = string.Empty;
            SavedNodesListView.Focus(FocusState.Programmatic);
            e.Handled = true;
        }
    }

    private async void ImportFromSource_Click(object sender, RoutedEventArgs e)
    {
        await ThemeHelper.ShowDialogAsync(new SavedNodeImportDialog(ViewModel), this);
    }

    private async void EditSavedNode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string name })
        {
            return;
        }

        var node = ViewModel.AllNodes.FirstOrDefault(n => n.Name == name);
        if (node is null)
        {
            return;
        }

        await ThemeHelper.ShowDialogAsync(new EditSavedNodeDialog(ViewModel, node), this);
    }

    private void DeleteSavedNode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string name })
        {
            ViewModel.DeleteNodeWithToast(name);
        }
    }

    private void SavedNodeEnabled_Toggled(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleSwitch { Tag: string name } toggle)
        {
            return;
        }

        var existing = ViewModel.AllNodes.FirstOrDefault(n => n.Name == name);
        if (existing is not null && existing.Enabled != toggle.IsOn)
        {
            ViewModel.Mutate(new SavedEditorAction.ToggleNode(name, toggle.IsOn));
        }
    }

    private void SavedNodesListView_DragItemsStarting(object sender, DragItemsStartingEventArgs e)
    {
        if (e.Items.FirstOrDefault() is SavedDocNode node)
        {
            e.Data.RequestedOperation = DataPackageOperation.Move;
            _draggingNodeName = node.Name;
            _dragStartIndex = ViewModel.FilteredNodes.IndexOf(node);
        }
    }

    private void SavedNodesListView_DragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args)
    {
        if (string.IsNullOrWhiteSpace(_draggingNodeName))
        {
            return;
        }

        var from = _draggingNodeName;
        var oldIndex = _dragStartIndex;
        _draggingNodeName = null;
        _dragStartIndex = -1;

        var newIndex = -1;
        for (int i = 0; i < ViewModel.FilteredNodes.Count; i++)
        {
            if (ViewModel.FilteredNodes[i].Name == from)
            {
                newIndex = i;
                break;
            }
        }

        var target = ThemeHelper.ResolveReorderTarget(ViewModel.FilteredNodes, oldIndex, newIndex);
        if (!string.IsNullOrWhiteSpace(target?.Name))
        {
            ViewModel.Mutate(new SavedEditorAction.ReorderNode(from, target.Name));
        }
    }

    // -------------------------------------------------------------------------
    // Right Column: Tabs, Inline Accordion Groups, Virtualized Rules, Basic Settings
    // -------------------------------------------------------------------------

    private void GroupsTab_Click(object sender, RoutedEventArgs e)
    {
        ThemeHelper.KeepChecked(sender);
        ViewModel.ActiveTab = SavedEditorTab.Groups;
        if (_groupsDirty)
        {
            RenderGroupsHost();
        }
    }

    private void RulesTab_Click(object sender, RoutedEventArgs e)
    {
        ThemeHelper.KeepChecked(sender);
        ViewModel.ActiveTab = SavedEditorTab.Rules;
    }

    private void BasicTab_Click(object sender, RoutedEventArgs e)
    {
        ThemeHelper.KeepChecked(sender);
        ViewModel.ActiveTab = SavedEditorTab.BasicSettings;
        SyncBasicCombos();
    }

    private void NewGroupName_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            ViewModel.AddGroup();
        }
    }

    private void SavedRuleSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        var current = SavedRuleSearchBox.Text ?? string.Empty;
        if (string.Equals(current, ViewModel.RuleSearchQuery, StringComparison.Ordinal))
        {
            return;
        }

        ThemeHelper.Debounce(DispatcherQueue, ref _ruleSearchDebounceTimer, 90, () =>
        {
            ViewModel.RuleSearchQuery = SavedRuleSearchBox.Text ?? string.Empty;
        });
    }

    private void SavedRuleSearchBox_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape)
        {
            _ruleSearchDebounceTimer?.Stop();
            SavedRuleSearchBox.Text = string.Empty;
            ViewModel.RuleSearchQuery = string.Empty;
            ActiveRulesListView.Focus(FocusState.Programmatic);
            e.Handled = true;
        }
    }

    private void ClearSavedRuleSearch_Click(object sender, RoutedEventArgs e)
    {
        _ruleSearchDebounceTimer?.Stop();
        SavedRuleSearchBox.Text = string.Empty;
        ViewModel.RuleSearchQuery = string.Empty;
    }

    private void DisableSavedRule_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: uint index })
        {
            ViewModel.Mutate(new SavedEditorAction.ToggleRule(index, false));
        }
    }

    private void EnableSavedRule_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: uint index })
        {
            ViewModel.Mutate(new SavedEditorAction.ToggleRule(index, true));
        }
    }

    private void DeleteSavedRule_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: uint index })
        {
            ViewModel.Mutate(new SavedEditorAction.DeleteRule(index));
        }
    }

    private void SavedMemberCandidateCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: SavedMemberCandidateItem item } cb)
        {
            return;
        }

        var desired = cb.IsChecked == true;
        _suppressInlineMemberRebuild = true;
        try
        {
            var ok = ViewModel.Mutate(new SavedEditorAction.SetGroupMember(item.GroupName, item.Name, desired));
            if (!ok)
            {
                cb.IsChecked = item.IsSelected;
                return;
            }

            item.IsSelected = desired;
            var updated = ViewModel.Groups.FirstOrDefault(g => g.Name == item.GroupName);
            if (updated is not null)
            {
                if (_expandedSubtitleText is not null)
                {
                    _expandedSubtitleText.Text = $"{UiFormat.SavedGroupKindLabel(updated.Kind)} · {updated.Members.Count} 个成员";
                }

                if (_expandedChipsWrap is not null)
                {
                    PopulateMemberChips(
                        _expandedChipsWrap,
                        updated.Members,
                        ThemeHelper.GetBrush(this, "SwiftSurfaceCardBrush"),
                        ThemeHelper.GetBrush(this, "SwiftBorderSubtleBrush"),
                        ThemeHelper.GetBrush(this, "SwiftTextMutedBrush"));
                }
            }
        }
        finally
        {
            _suppressInlineMemberRebuild = false;
        }
    }

    private void RenderGroupsHost()
    {
        _groupsDirty = false;
        _memberFilterDebounceTimer?.Stop();
        _expandedSubtitleText = null;
        _expandedChipsWrap = null;
        SavedGroupsHost.Children.Clear();

        if (ViewModel.Groups.Count == 0)
        {
            SavedGroupsHost.Children.Add(new TextBlock
            {
                Text = "该配置暂无策略组，可在上方输入名称新建。",
                FontSize = 12,
                Foreground = ThemeHelper.GetBrush(this, "SwiftTextMutedBrush"),
                Margin = new Thickness(4, 12, 4, 12),
            });
            return;
        }

        var cardBrush = ThemeHelper.GetBrush(this, "SwiftSurfaceCardBrush");
        var insetBrush = ThemeHelper.GetBrush(this, "SwiftSurfaceInsetBrush");
        var subtleBorder = ThemeHelper.GetBrush(this, "SwiftBorderSubtleBrush");
        var expandedBorder = ThemeHelper.GetBrush(this, "SwiftBorderExpandedBrush");
        var headerExpandedBg = ThemeHelper.GetBrush(this, "SwiftBrandAccentSoftBrush");
        var mutedBrush = ThemeHelper.GetBrush(this, "SwiftTextMutedBrush");
        var dangerBrush = ThemeHelper.GetBrush(this, "SwiftDangerBrush");
        var iconBtnStyle = (Style)Application.Current.Resources["SwiftIconButtonStyle"];
        var compactListStyle = (Style)Application.Current.Resources["SwiftCompactListViewItemStyle"];
        var memberTemplate = (DataTemplate)Resources["SavedMemberCandidateTemplate"];

        foreach (var group in ViewModel.Groups)
        {
            var groupName = group.Name;
            var isExpanded = string.Equals(ViewModel.ExpandedGroupName, groupName, StringComparison.Ordinal);

            var cardRoot = new StackPanel();

            var headerGrid = new Grid { ColumnSpacing = 8 };
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var chevronBtn = new Button
            {
                Style = iconBtnStyle,
                Content = new FontIcon
                {
                    Glyph = UiFormat.ExpandChevronGlyph(isExpanded),
                    FontSize = 12,
                },
            };
            chevronBtn.Click += (_, _) => ToggleExpandSavedGroup(groupName);
            Grid.SetColumn(chevronBtn, 0);
            headerGrid.Children.Add(chevronBtn);

            var titleStack = new StackPanel
            {
                Spacing = 2,
                VerticalAlignment = VerticalAlignment.Center,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                Opacity = UiFormat.EnabledOpacity(group.Enabled),
            };
            titleStack.Tapped += (_, _) => ToggleExpandSavedGroup(groupName);
            titleStack.Children.Add(new TextBlock
            {
                Text = group.Name,
                FontSize = 14,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            });
            var subtitleText = new TextBlock
            {
                Text = $"{UiFormat.SavedGroupKindLabel(group.Kind)} · {group.Members.Count} 个成员",
                FontSize = 12,
                Foreground = mutedBrush,
            };
            titleStack.Children.Add(subtitleText);
            Grid.SetColumn(titleStack, 1);
            headerGrid.Children.Add(titleStack);

            var manageBtn = new Button
            {
                Content = isExpanded ? "收起成员" : "管理成员",
                FontSize = 12,
                Padding = new Thickness(10, 4, 10, 4),
            };
            manageBtn.Click += (_, _) => ToggleExpandSavedGroup(groupName);
            Grid.SetColumn(manageBtn, 2);
            headerGrid.Children.Add(manageBtn);

            var delBtn = new Button
            {
                Style = iconBtnStyle,
                Content = new FontIcon { Glyph = "", FontSize = 13, Foreground = dangerBrush },
            };
            ToolTipService.SetToolTip(delBtn, "删除策略组");
            delBtn.Click += (_, _) => ViewModel.DeleteGroupWithToast(groupName);
            Grid.SetColumn(delBtn, 3);
            headerGrid.Children.Add(delBtn);

            var enabledSwitch = new ToggleSwitch
            {
                MinWidth = 0,
                OnContent = string.Empty,
                OffContent = string.Empty,
                Margin = new Thickness(0, 0, -8, 0),
                IsOn = group.Enabled,
            };
            enabledSwitch.Toggled += (_, _) =>
            {
                var current = ViewModel.Groups.FirstOrDefault(g => g.Name == groupName);
                if (current is not null && current.Enabled != enabledSwitch.IsOn)
                {
                    ViewModel.Mutate(new SavedEditorAction.ToggleGroup(groupName, enabledSwitch.IsOn));
                }
            };
            Grid.SetColumn(enabledSwitch, 4);
            headerGrid.Children.Add(enabledSwitch);

            var headerBorder = new Border
            {
                Background = isExpanded ? headerExpandedBg : null,
                CornerRadius = isExpanded ? new CornerRadius(7, 7, 0, 0) : new CornerRadius(7),
                Padding = new Thickness(10, 8, 10, 8),
                Child = headerGrid,
            };
            cardRoot.Children.Add(headerBorder);

            var chipsWrap = new WrapPanel { HorizontalSpacing = 4, VerticalSpacing = 4 };
            PopulateMemberChips(chipsWrap, group.Members, cardBrush, subtleBorder, mutedBrush);

            if (!isExpanded && group.Members.Count > 0)
            {
                cardRoot.Children.Add(new Border
                {
                    Padding = new Thickness(12, 0, 12, 10),
                    Child = chipsWrap,
                });
            }

            // Virtualized Inline Member Picker Body (handles 1,000+ nodes effortlessly!)
            if (isExpanded)
            {
                _expandedSubtitleText = subtitleText;
                _expandedChipsWrap = chipsWrap;

                var bodyStack = new StackPanel { Spacing = 8 };
                bodyStack.Children.Add(chipsWrap);

                var candidates = new List<string> { "DIRECT", "REJECT" };
                candidates.AddRange(ViewModel.Groups.Where(g => g.Name != groupName).Select(g => g.Name));
                candidates.AddRange(ViewModel.AllNodes.Select(n => n.Name));
                var uniqueCandidates = candidates.Distinct(StringComparer.Ordinal).ToList();

                var memberListView = new ListView
                {
                    MaxHeight = 240,
                    SelectionMode = ListViewSelectionMode.None,
                    ItemContainerStyle = compactListStyle,
                    ItemTemplate = memberTemplate,
                };

                void ApplyCandidatesFilter(string filterText)
                {
                    var latestGroup = ViewModel.Groups.FirstOrDefault(g => g.Name == groupName);
                    var selectedSet = new HashSet<string>(latestGroup?.Members ?? [], StringComparer.Ordinal);
                    var rows = new List<SavedMemberCandidateItem>(uniqueCandidates.Count);

                    foreach (var member in uniqueCandidates)
                    {
                        if (!string.IsNullOrWhiteSpace(filterText)
                            && !member.Contains(filterText, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        rows.Add(new SavedMemberCandidateItem(groupName, member, selectedSet.Contains(member)));
                    }

                    memberListView.ItemsSource = rows;
                }

                if (uniqueCandidates.Count > 8)
                {
                    var filterBox = new TextBox
                    {
                        PlaceholderText = "筛选候选节点或策略组…",
                        Text = _memberFilterQuery,
                        FontSize = 12,
                    };
                    filterBox.TextChanged += (_, _) =>
                    {
                        var nextQuery = filterBox.Text.Trim();
                        ThemeHelper.Debounce(DispatcherQueue, ref _memberFilterDebounceTimer, 90, () =>
                        {
                            _memberFilterQuery = nextQuery;
                            ApplyCandidatesFilter(_memberFilterQuery);
                        });
                    };
                    bodyStack.Children.Add(filterBox);
                }

                ApplyCandidatesFilter(_memberFilterQuery);
                bodyStack.Children.Add(memberListView);

                cardRoot.Children.Add(new Border
                {
                    Background = insetBrush,
                    BorderBrush = subtleBorder,
                    BorderThickness = new Thickness(0, 1, 0, 0),
                    CornerRadius = new CornerRadius(0, 0, 7, 7),
                    Padding = new Thickness(12, 10, 12, 10),
                    Child = bodyStack,
                });
            }

            SavedGroupsHost.Children.Add(new Border
            {
                Background = cardBrush,
                BorderBrush = isExpanded ? expandedBorder : subtleBorder,
                BorderThickness = new Thickness(isExpanded ? 1.5 : 1),
                CornerRadius = new CornerRadius(8),
                Child = cardRoot,
            });
        }
    }

    private static void PopulateMemberChips(
        WrapPanel target,
        IReadOnlyList<string> members,
        Brush? cardBrush,
        Brush? borderBrush,
        Brush? mutedBrush)
    {
        target.Children.Clear();
        const int maxPreview = 18;
        var count = Math.Min(members.Count, maxPreview);
        for (int i = 0; i < count; i++)
        {
            target.Children.Add(new Border
            {
                Background = cardBrush,
                BorderBrush = borderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 2, 6, 2),
                Child = new TextBlock { Text = members[i], FontSize = 11 },
            });
        }

        if (members.Count > maxPreview)
        {
            target.Children.Add(new Border
            {
                Background = cardBrush,
                BorderBrush = borderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 2, 6, 2),
                Child = new TextBlock
                {
                    Text = $"+{members.Count - maxPreview} 更多",
                    FontSize = 11,
                    Foreground = mutedBrush,
                },
            });
        }
    }

    private void ToggleExpandSavedGroup(string groupName)
    {
        if (string.Equals(ViewModel.ExpandedGroupName, groupName, StringComparison.Ordinal))
        {
            ViewModel.ExpandedGroupName = null;
        }
        else
        {
            ViewModel.ExpandedGroupName = groupName;
        }

        _memberFilterQuery = string.Empty;
        RenderGroupsHost();
    }

    private async void OpenSavedRulePicker_Click(object sender, RoutedEventArgs e)
    {
        await ThemeHelper.ShowDialogAsync(new SavedRulePickerDialog(ViewModel), this);
    }

    private void SyncBasicCombos()
    {
        _syncingBasicCombos = true;
        try
        {
            ThemeHelper.SelectComboByTag(ModeComboBox, ViewModel.Mode, fallbackToFirst: true);
            ThemeHelper.SelectComboByTag(LogLevelComboBox, ViewModel.LogLevel, fallbackToFirst: true);
        }
        finally
        {
            _syncingBasicCombos = false;
        }
    }

    private void ModeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_syncingBasicCombos && ModeComboBox.SelectedItem is ComboBoxItem { Tag: string tag })
        {
            ViewModel.Mode = tag;
        }
    }

    private void LogLevelComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_syncingBasicCombos && LogLevelComboBox.SelectedItem is ComboBoxItem { Tag: string tag })
        {
            ViewModel.LogLevel = tag;
        }
    }
}
