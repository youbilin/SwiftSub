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
using Windows.System;

namespace SwiftSub.WinUI.Views.Configs;

public sealed partial class SavedConfigEditorPage : Page, IShortcutHandlerPage
{
    public SavedConfigEditorViewModel ViewModel { get; }

    private readonly IClipboardService _clipboard;
    private readonly IFileDialogService _fileDialog;
    private string? _draggingNodeName;
    private int _dragStartIndex = -1;
    private bool _syncingBasicCombos;
    private bool _suppressInlineMemberRebuild;
    private string _memberFilterQuery = string.Empty;

    public SavedConfigEditorPage()
    {
        ViewModel = App.Current.Services.GetRequiredService<SavedConfigEditorViewModel>();
        _clipboard = App.Current.Services.GetRequiredService<IClipboardService>();
        _fileDialog = App.Current.Services.GetRequiredService<IFileDialogService>();

        InitializeComponent();
        Loaded += SavedConfigEditorPage_Loaded;
        Unloaded += SavedConfigEditorPage_Unloaded;
        ActualThemeChanged += (_, _) => RerenderThemeDependentSections();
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
        ViewModel.SnapshotApplied -= OnSnapshotApplied;
        App.Current.ThemeService.EffectiveThemeChanged -= OnEffectiveThemeChanged;
        SavedNodesListView.ItemsSource = null;
    }

    private void OnEffectiveThemeChanged(object? sender, ElementTheme theme) => RerenderThemeDependentSections();

    private void RerenderThemeDependentSections()
    {
        RenderGroupsHost();
        RenderRulesLists();
    }

    private void OnSnapshotApplied(object? sender, EventArgs e)
    {
        SyncBasicCombos();
        RenderRulesLists();
        if (!_suppressInlineMemberRebuild)
        {
            RenderGroupsHost();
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
        SavedNodeSearchBox.Focus(FocusState.Programmatic);
        SavedNodeSearchBox.SelectAll();
        return true;
    }

    public bool HandleEscapeShortcut()
    {
        var dismissed = ViewModel.TryDismissInlineOverlay();
        if (dismissed)
        {
            _memberFilterQuery = string.Empty;
            RenderGroupsHost();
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
            var dialog = ThemeHelper.PrepareDialog(new ConfigHistoryDialog(ViewModel.Name, revisions), this);
            await dialog.ShowAsync();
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
            var dialog = ThemeHelper.PrepareDialog(
                new QrCodeDialog(
                    title: $"局域网订阅 · {ViewModel.Name}",
                    content: ViewModel.LanUrl,
                    svg: qr.Svg,
                    showCredentialWarning: false,
                    suggestedFileName: $"{ViewModel.Name}-lan-qr",
                    _clipboard,
                    _fileDialog),
                this);
            await dialog.ShowAsync();
        }
        catch (SwiftSubEngineException ex)
        {
            ViewModel.ErrorMessage = ex.Message;
        }
    }

    private async void ExportSingbox_Click(object sender, RoutedEventArgs e)
    {
        var dest = await _fileDialog.PickSaveFileAsync($"{ViewModel.Name}.sing-box", "sing-box JSON 配置", [".json"]);
        if (string.IsNullOrWhiteSpace(dest))
        {
            return;
        }

        try
        {
            ViewModel.ExportSingboxJson(dest);
        }
        catch (SwiftSubEngineException ex)
        {
            ViewModel.ErrorMessage = ex.Message;
        }
    }

    private async void EditRawYaml_Click(object sender, RoutedEventArgs e)
    {
        var dialog = ThemeHelper.PrepareDialog(new SavedRawYamlDialog(ViewModel, _fileDialog), this);
        await dialog.ShowAsync();
    }

    private async void SaveCopy_Click(object sender, RoutedEventArgs e)
    {
        var dialog = ThemeHelper.PrepareDialog(new SaveCopyDialog(ViewModel.Name), this);
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            ViewModel.Save(saveAsNew: true, newName: dialog.CopyName, acceptExternal: false);
        }
    }

    // -------------------------------------------------------------------------
    // Left Nodes Column
    // -------------------------------------------------------------------------

    private void SavedNodeSearchBox_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape)
        {
            ViewModel.NodeSearchQuery = string.Empty;
            SavedNodesListView.Focus(FocusState.Programmatic);
            e.Handled = true;
        }
    }

    private async void ImportFromSource_Click(object sender, RoutedEventArgs e)
    {
        var dialog = ThemeHelper.PrepareDialog(new SavedNodeImportDialog(ViewModel), this);
        await dialog.ShowAsync();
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

        var dialog = ThemeHelper.PrepareDialog(new EditSavedNodeDialog(ViewModel, node), this);
        await dialog.ShowAsync();
    }

    private void DeleteSavedNode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string name })
        {
            ViewModel.Mutate(new SavedEditorAction.DeleteNode(name));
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

        if (newIndex < 0 || newIndex == oldIndex || ViewModel.FilteredNodes.Count < 2)
        {
            return;
        }

        var to = newIndex < oldIndex
            ? (newIndex + 1 < ViewModel.FilteredNodes.Count ? ViewModel.FilteredNodes[newIndex + 1].Name : null)
            : (newIndex - 1 >= 0 ? ViewModel.FilteredNodes[newIndex - 1].Name : null);

        if (!string.IsNullOrWhiteSpace(to))
        {
            ViewModel.Mutate(new SavedEditorAction.ReorderNode(from, to));
        }
    }

    // -------------------------------------------------------------------------
    // Right Column: Tabs, Inline Accordion Groups, Rules, Basic Settings
    // -------------------------------------------------------------------------

    private void GroupsTab_Click(object sender, RoutedEventArgs e)
    {
        ThemeHelper.KeepChecked(sender);
        ViewModel.ActiveTab = SavedEditorTab.Groups;
    }

    private void RulesTab_Click(object sender, RoutedEventArgs e)
    {
        ThemeHelper.KeepChecked(sender);
        ViewModel.ActiveTab = SavedEditorTab.Rules;
        RenderRulesLists();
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

    private void RenderGroupsHost()
    {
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

        foreach (var group in ViewModel.Groups)
        {
            var groupName = group.Name;
            var isExpanded = string.Equals(ViewModel.ExpandedGroupName, groupName, StringComparison.Ordinal);

            var cardRoot = new StackPanel();

            // Header row
            var headerGrid = new Grid { ColumnSpacing = 8 };
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var chevronBtn = new Button
            {
                Style = (Style)Application.Current.Resources["SwiftIconButtonStyle"],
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
                Text = $"{group.Kind} · {group.Members.Count} 个成员",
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
                Style = (Style)Application.Current.Resources["SwiftIconButtonStyle"],
                Content = new FontIcon { Glyph = "\uE74D", FontSize = 13, Foreground = dangerBrush },
            };
            ToolTipService.SetToolTip(delBtn, "删除策略组");
            delBtn.Click += (_, _) => ViewModel.Mutate(new SavedEditorAction.DeleteGroup(groupName));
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

            // Wrapping member preview chips (when collapsed or quick glance)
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

            // Inline Member Picker Body (inside the expanded group card!)
            if (isExpanded)
            {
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
                    ItemContainerStyle = CreateStretchListViewItemStyle(),
                };

                void PopulateCandidatesList(string filterText)
                {
                    var latestGroup = ViewModel.Groups.FirstOrDefault(g => g.Name == groupName);
                    var selectedSet = new HashSet<string>(latestGroup?.Members ?? [], StringComparer.Ordinal);
                    memberListView.Items.Clear();

                    foreach (var member in uniqueCandidates)
                    {
                        if (!string.IsNullOrWhiteSpace(filterText)
                            && !member.Contains(filterText, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        var m = member;
                        var cb = new CheckBox
                        {
                            Content = m,
                            IsChecked = selectedSet.Contains(m),
                            MinHeight = 28,
                        };
                        cb.Click += (_, _) =>
                        {
                            // Mutate without destroying the expanded list container -> ZERO scroll jump!
                            _suppressInlineMemberRebuild = true;
                            try
                            {
                                var ok = ViewModel.Mutate(new SavedEditorAction.SetGroupMember(groupName, m, cb.IsChecked == true));
                                if (!ok)
                                {
                                    cb.IsChecked = !cb.IsChecked;
                                    return;
                                }

                                var updated = ViewModel.Groups.FirstOrDefault(g => g.Name == groupName);
                                if (updated is not null)
                                {
                                    subtitleText.Text = $"{updated.Kind} · {updated.Members.Count} 个成员";
                                    PopulateMemberChips(
                                        chipsWrap,
                                        updated.Members,
                                        ThemeHelper.GetBrush(this, "SwiftSurfaceCardBrush"),
                                        ThemeHelper.GetBrush(this, "SwiftBorderSubtleBrush"),
                                        ThemeHelper.GetBrush(this, "SwiftTextMutedBrush"));
                                }
                            }
                            finally
                            {
                                _suppressInlineMemberRebuild = false;
                            }
                        };
                        memberListView.Items.Add(cb);
                    }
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
                        _memberFilterQuery = filterBox.Text.Trim();
                        PopulateCandidatesList(_memberFilterQuery);
                    };
                    bodyStack.Children.Add(filterBox);
                }

                PopulateCandidatesList(_memberFilterQuery);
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

    private static Style CreateStretchListViewItemStyle()
    {
        var style = new Style(typeof(ListViewItem));
        style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        style.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 30.0));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(2, 1, 2, 1)));
        return style;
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
        var dialog = ThemeHelper.PrepareDialog(new SavedRulePickerDialog(ViewModel), this);
        await dialog.ShowAsync();
    }

    private void RenderRulesLists()
    {
        var mono = (FontFamily)Application.Current.Resources["SwiftMonoFontFamily"];
        var muted = ThemeHelper.GetBrush(this, "SwiftTextMutedBrush");

        ActiveRulesListView.Items.Clear();
        if (ViewModel.Rules.Count == 0)
        {
            ActiveRulesListView.Items.Add(new TextBlock
            {
                Text = "暂无已启用规则，可点击右上角「+ 添加规则」。",
                FontSize = 12,
                Foreground = muted,
                Margin = new Thickness(4, 8, 4, 8),
            });
        }
        else
        {
            for (uint i = 0; i < ViewModel.Rules.Count; i++)
            {
                ActiveRulesListView.Items.Add(BuildRuleRow(ViewModel.Rules[(int)i], enabled: true, i, mono));
            }
        }

        DisabledRulesListView.Items.Clear();
        var hasDisabled = ViewModel.DisabledRules.Count > 0;
        DisabledRulesHeader.Visibility = hasDisabled ? Visibility.Visible : Visibility.Collapsed;
        DisabledRulesListView.Visibility = hasDisabled ? Visibility.Visible : Visibility.Collapsed;

        for (uint i = 0; i < ViewModel.DisabledRules.Count; i++)
        {
            DisabledRulesListView.Items.Add(BuildRuleRow(ViewModel.DisabledRules[(int)i], enabled: false, i, mono));
        }
    }

    private Grid BuildRuleRow(string line, bool enabled, uint index, FontFamily mono)
    {
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var tb = new TextBlock
        {
            Text = line,
            FontFamily = mono,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = enabled ? 1.0 : 0.6,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ToolTipService.SetToolTip(tb, line);
        Grid.SetColumn(tb, 0);
        grid.Children.Add(tb);

        var toggleBtn = new Button
        {
            Content = enabled ? "停用" : "启用",
            Padding = new Thickness(8, 3, 8, 3),
            FontSize = 11,
        };
        toggleBtn.Click += (_, _) => ViewModel.Mutate(new SavedEditorAction.ToggleRule(index, !enabled));
        Grid.SetColumn(toggleBtn, 1);
        grid.Children.Add(toggleBtn);

        if (enabled)
        {
            var delBtn = new Button
            {
                Content = "删除",
                Padding = new Thickness(8, 3, 8, 3),
                FontSize = 11,
            };
            delBtn.Click += (_, _) => ViewModel.Mutate(new SavedEditorAction.DeleteRule(index));
            Grid.SetColumn(delBtn, 2);
            grid.Children.Add(delBtn);
        }

        return grid;
    }

    private void SyncBasicCombos()
    {
        _syncingBasicCombos = true;
        try
        {
            SelectComboByTag(ModeComboBox, ViewModel.Mode);
            SelectComboByTag(LogLevelComboBox, ViewModel.LogLevel);
        }
        finally
        {
            _syncingBasicCombos = false;
        }
    }

    private static void SelectComboByTag(ComboBox combo, string value)
    {
        foreach (var item in combo.Items)
        {
            if (item is ComboBoxItem cbi && string.Equals(cbi.Tag as string, value, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedItem = cbi;
                return;
            }
        }

        if (combo.Items.Count > 0)
        {
            combo.SelectedIndex = 0;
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
