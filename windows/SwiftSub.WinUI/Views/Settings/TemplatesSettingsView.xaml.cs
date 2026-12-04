using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using SwiftSub.Native.Models;
using SwiftSub.ViewModels.Settings;
using SwiftSub.WinUI.Dialogs;
using SwiftSub.WinUI.Helpers;
using Windows.System;

namespace SwiftSub.WinUI.Views.Settings;

public sealed partial class TemplatesSettingsView : UserControl
{
    public TemplatesViewModel ViewModel { get; }

    public TemplatesSettingsView()
    {
        ViewModel = App.Current.Services.GetRequiredService<TemplatesViewModel>();
        InitializeComponent();
        Loaded += TemplatesSettingsView_Loaded;
        Unloaded += TemplatesSettingsView_Unloaded;
        ActualThemeChanged += (_, _) =>
        {
            if (ViewModel.IsEditorOpen)
            {
                RenderEditorUi();
            }
        };
    }

    private void TemplatesSettingsView_Loaded(object sender, RoutedEventArgs e)
    {
        App.Current.ThemeService.EffectiveThemeChanged -= OnEffectiveThemeChanged;
        App.Current.ThemeService.EffectiveThemeChanged += OnEffectiveThemeChanged;
        ViewModel.RefreshList();
        if (ViewModel.IsEditorOpen)
        {
            RenderEditorUi();
        }
    }

    private void TemplatesSettingsView_Unloaded(object sender, RoutedEventArgs e)
    {
        App.Current.ThemeService.EffectiveThemeChanged -= OnEffectiveThemeChanged;
    }

    private void OnEffectiveThemeChanged(object? sender, ElementTheme theme)
    {
        if (ViewModel.IsEditorOpen)
        {
            RenderEditorUi();
        }
    }

    private void ErrorBar_Closed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        ViewModel.ErrorMessage = null;
    }

    public bool HandleSaveShortcut()
    {
        if (!ViewModel.IsEditorOpen)
        {
            return false;
        }

        _ = ViewModel.SaveEditor();
        return true;
    }

    public bool HandleEscapeShortcut()
    {
        var handled = ViewModel.TryDismissOverlay();
        if (handled && ViewModel.IsEditorOpen)
        {
            RenderEditorUi();
        }
        return handled;
    }

    private void OpenFromCurrent_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.OpenFromCurrentEditor("我的工作区模板");
        RenderEditorUi();
    }

    private void OpenBlank_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.OpenBlankEditor("新建空白模板");
        RenderEditorUi();
    }

    private void CopyPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: Preset preset })
        {
            var presetCard = ViewModel.Builtins.FirstOrDefault(b => b.Preset == preset);
            var displayName = string.IsNullOrWhiteSpace(presetCard?.Name) ? preset.ToString() : presetCard.Name;
            ViewModel.OpenCopyPresetEditor(preset, $"{displayName} 自定义副本");
            RenderEditorUi();
        }
    }

    private void ApplyPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: Preset preset })
        {
            ViewModel.ApplyBuiltinPreset(preset);
        }
    }

    private void EditCustomTemplate_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: long id })
        {
            ViewModel.OpenEditCustomEditor(id);
            RenderEditorUi();
        }
    }

    private void ApplyCustomTemplate_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: long id })
        {
            ViewModel.ApplyCustomTemplate(id);
        }
    }

    private async void DeleteCustomTemplate_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: long id })
        {
            return;
        }

        var tpl = ViewModel.CustomTemplates.FirstOrDefault(t => t.Id == id);
        var tplName = tpl?.Name ?? "自定义模板";
        var dialog = new ConfirmDeleteDialog(
            itemName: tplName,
            title: "确认删除自定义模板",
            message: $"确定要删除自定义模板「{tplName}」吗？",
            warning: "删除后将无法恢复该模板定义，但不会影响已保存到「我的配置」中的配置文件。");
        if (await ThemeHelper.ShowDialogAsync(dialog, this) == ContentDialogResult.Primary)
        {
            ViewModel.DeleteCustomTemplate(id);
        }
    }

    private void CloseEditor_Click(object sender, RoutedEventArgs e) => ViewModel.CloseEditor();

    private void NewGroupName_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            ViewModel.CreateEditorGroup();
            RenderEditorUi();
        }
    }

    private void NewGroupKindCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (NewGroupKindCombo.SelectedItem is ComboBoxItem { Tag: string tag }
            && Enum.TryParse<GroupKind>(tag, out var parsed))
        {
            ViewModel.NewGroupKind = parsed;
        }
    }

    private void CreateEditorGroup_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.CreateEditorGroup();
        RenderEditorUi();
    }

    private async void OpenTemplateRulePickerAsync(string groupName)
    {
        var dialog = new WorkspaceRulePickerDialog(ViewModel, groupName);
        var result = await ThemeHelper.ShowDialogAsync(dialog, this);
        if ((result == ContentDialogResult.Primary || dialog.DidMutate) && ViewModel.IsEditorOpen)
        {
            RenderEditorUi();
        }
    }

    private void RenderEditorUi()
    {
        if (!ViewModel.IsEditorOpen)
        {
            return;
        }

        // Render all builtin module toggle chips in wrapping panel
        BuiltinModulesChipsPanel.Children.Clear();
        foreach (var (id, label) in TemplatesViewModel.BuiltinModuleChips)
        {
            var moduleId = id;
            var chip = new ToggleButton
            {
                Content = label,
                IsChecked = ViewModel.IsModuleEnabled(moduleId),
                Padding = new Thickness(8, 3, 8, 3),
                FontSize = 11,
            };
            chip.Click += (_, _) =>
            {
                ViewModel.MutateEditor(new TemplateEditorAction.ToggleBuiltinModule(moduleId, chip.IsChecked == true));
                RenderEditorUi();
            };
            BuiltinModulesChipsPanel.Children.Add(chip);
        }

        // Render accordion group cards
        TemplateGroupsHost.Children.Clear();
        var cardBrush = ThemeHelper.GetBrush(this, "SwiftSurfaceCardBrush");
        var insetBrush = ThemeHelper.GetBrush(this, "SwiftSurfaceInsetBrush");
        var subtleBorder = ThemeHelper.GetBrush(this, "SwiftBorderSubtleBrush");
        var expandedBorder = ThemeHelper.GetBrush(this, "SwiftBorderExpandedBrush");
        var headerExpandedBg = ThemeHelper.GetBrush(this, "SwiftBrandAccentSoftBrush");
        var mutedBrush = ThemeHelper.GetBrush(this, "SwiftTextMutedBrush");
        var dangerBrush = ThemeHelper.GetBrush(this, "SwiftDangerBrush");
        var iconBtnStyle = (Style)Application.Current.Resources["SwiftIconButtonStyle"];
        var mono = (FontFamily)Application.Current.Resources["SwiftMonoFontFamily"];

        foreach (var group in ViewModel.EditorGroups)
        {
            var isExpanded = string.Equals(ViewModel.ExpandedGroupName, group.Name, StringComparison.Ordinal);
            var groupName = group.Name;

            var cardPanel = new StackPanel();
            var headerGrid = new Grid { ColumnSpacing = 8 };
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var expandBtn = new Button
            {
                Style = iconBtnStyle,
                Content = new FontIcon
                {
                    Glyph = UiFormat.ExpandChevronGlyph(isExpanded),
                    FontSize = 12,
                },
            };
            expandBtn.Click += (_, _) =>
            {
                ViewModel.ExpandedGroupName = isExpanded ? null : groupName;
                RenderEditorUi();
            };
            Grid.SetColumn(expandBtn, 0);
            headerGrid.Children.Add(expandBtn);

            var titleStack = new StackPanel
            {
                Spacing = 2,
                VerticalAlignment = VerticalAlignment.Center,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            };
            titleStack.Tapped += (_, _) =>
            {
                ViewModel.ExpandedGroupName = isExpanded ? null : groupName;
                RenderEditorUi();
            };
            titleStack.Children.Add(new TextBlock
            {
                Text = group.Name,
                FontSize = 14,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            });
            titleStack.Children.Add(new TextBlock
            {
                Text = $"{UiFormat.GroupKindLabel(group.Kind)} · {group.RuleCount} 条规则",
                FontSize = 12,
                Foreground = mutedBrush,
            });
            Grid.SetColumn(titleStack, 1);
            headerGrid.Children.Add(titleStack);

            if (group.CustomIndex is uint customIdx)
            {
                var delBtn = new Button
                {
                    Style = iconBtnStyle,
                    Content = new FontIcon { Glyph = "", FontSize = 13, Foreground = dangerBrush },
                };
                ToolTipService.SetToolTip(delBtn, "删除自定义策略组");
                delBtn.Click += (_, _) =>
                {
                    if (string.Equals(ViewModel.ExpandedGroupName, groupName, StringComparison.Ordinal))
                    {
                        ViewModel.ExpandedGroupName = null;
                    }

                    ViewModel.MutateEditor(new TemplateEditorAction.DeleteGroup(customIdx));
                    RenderEditorUi();
                };
                Grid.SetColumn(delBtn, 3);
                headerGrid.Children.Add(delBtn);
            }

            var headerBorder = new Border
            {
                Background = isExpanded ? headerExpandedBg : null,
                CornerRadius = isExpanded ? new CornerRadius(7, 7, 0, 0) : new CornerRadius(7),
                Padding = new Thickness(10, 8, 10, 8),
                Child = headerGrid,
            };
            cardPanel.Children.Add(headerBorder);

            if (isExpanded)
            {
                var body = new StackPanel { Spacing = 8 };
                var ruleSets = ViewModel.RuleSetsForGroup(groupName);
                var manualRules = ViewModel.ManualRulesForGroup(groupName);

                // Action row: open full 129-rule catalog / URL / manual picker
                var actionBar = new Grid { ColumnSpacing = 8 };
                actionBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                actionBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                actionBar.Children.Add(new TextBlock
                {
                    Text = ruleSets.Count + manualRules.Count > 0
                        ? $"已配置 {ruleSets.Count} 条规则集 · {manualRules.Count} 条手写规则"
                        : "该组暂无分流规则，点击右侧添加规则集、链接或手写规则。",
                    FontSize = 11,
                    Foreground = mutedBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                });

                var addPickerBtn = new Button
                {
                    Padding = new Thickness(10, 4, 10, 4),
                    Content = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 5,
                        Children =
                        {
                            new FontIcon { Glyph = "", FontSize = 11 },
                            new TextBlock { Text = "新增规则", FontSize = 12 },
                        },
                    },
                };
                addPickerBtn.Click += (_, _) => OpenTemplateRulePickerAsync(groupName);
                Grid.SetColumn(addPickerBtn, 1);
                actionBar.Children.Add(addPickerBtn);
                body.Children.Add(actionBar);

                // Rule sets belonging to this group
                foreach (var rs in ruleSets)
                {
                    var rsId = rs.Id;
                    var row = new Grid { ColumnSpacing = 6 };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    var title = new TextBlock
                    {
                        Text = rs.Name,
                        FontSize = 12,
                        VerticalAlignment = VerticalAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        Opacity = UiFormat.EnabledOpacity(rs.Enabled),
                    };
                    ToolTipService.SetToolTip(title, $"{rs.Name} ({rs.Source})");
                    row.Children.Add(title);

                    var srcText = new TextBlock
                    {
                        Text = rs.Source,
                        FontSize = 11,
                        Foreground = mutedBrush,
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    Grid.SetColumn(srcText, 1);
                    row.Children.Add(srcText);

                    var removeBtn = new Button
                    {
                        Style = iconBtnStyle,
                        MinWidth = 26,
                        MinHeight = 26,
                        Content = new FontIcon { Glyph = "", FontSize = 12, Foreground = dangerBrush },
                    };
                    ToolTipService.SetToolTip(removeBtn, "移除规则集");
                    removeBtn.Click += (_, _) =>
                    {
                        ViewModel.MutateEditor(new TemplateEditorAction.RemoveRuleSet(rsId));
                        RenderEditorUi();
                    };
                    Grid.SetColumn(removeBtn, 2);
                    row.Children.Add(removeBtn);

                    var rsSwitch = new ToggleSwitch
                    {
                        MinWidth = 0,
                        OnContent = string.Empty,
                        OffContent = string.Empty,
                        Margin = new Thickness(0, 0, -8, 0),
                        IsOn = rs.Enabled,
                    };
                    var initialEnabled = rs.Enabled;
                    rsSwitch.Toggled += (_, _) =>
                    {
                        if (rsSwitch.IsOn != initialEnabled)
                        {
                            ViewModel.MutateEditor(new TemplateEditorAction.ToggleRuleSet(rsId, rsSwitch.IsOn));
                            RenderEditorUi();
                        }
                    };
                    Grid.SetColumn(rsSwitch, 3);
                    row.Children.Add(rsSwitch);

                    body.Children.Add(new Border
                    {
                        Background = cardBrush,
                        BorderBrush = subtleBorder,
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(6),
                        Padding = new Thickness(8, 4, 8, 4),
                        Child = row,
                    });
                }

                // Manual rules belonging to this group
                foreach (var mr in manualRules)
                {
                    var mrIdx = mr.Index;
                    var row = new Grid { ColumnSpacing = 6 };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    var lineTb = new TextBlock
                    {
                        Text = mr.Line,
                        FontFamily = mono,
                        FontSize = 12,
                        VerticalAlignment = VerticalAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                    };
                    ToolTipService.SetToolTip(lineTb, mr.Line);
                    row.Children.Add(lineTb);

                    var delBtn = new Button
                    {
                        Style = iconBtnStyle,
                        MinWidth = 26,
                        MinHeight = 26,
                        Content = new FontIcon { Glyph = "", FontSize = 12, Foreground = dangerBrush },
                    };
                    ToolTipService.SetToolTip(delBtn, "删除手写规则");
                    delBtn.Click += (_, _) =>
                    {
                        ViewModel.MutateEditor(new TemplateEditorAction.DeleteManualRule(mrIdx));
                        RenderEditorUi();
                    };
                    Grid.SetColumn(delBtn, 1);
                    row.Children.Add(delBtn);

                    body.Children.Add(new Border
                    {
                        Background = cardBrush,
                        BorderBrush = subtleBorder,
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(6),
                        Padding = new Thickness(8, 4, 8, 4),
                        Child = row,
                    });
                }

                // Quick inline manual rule entry (Enter to add immediately)
                var quickGrid = new Grid { ColumnSpacing = 6 };
                quickGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                quickGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var inputBox = new TextBox
                {
                    FontFamily = mono,
                    FontSize = 12,
                    PlaceholderText = "快速添加手写规则，例如：DOMAIN-SUFFIX,example.com (Enter 添加)",
                };
                Grid.SetColumn(inputBox, 0);
                quickGrid.Children.Add(inputBox);

                void SubmitQuickRule()
                {
                    var text = inputBox.Text.Trim();
                    if (string.IsNullOrWhiteSpace(text)) return;

                    if (ViewModel.MutateEditor(new TemplateEditorAction.UpsertManualRule(null, groupName, text)))
                    {
                        RenderEditorUi();
                    }
                }

                inputBox.PreviewKeyDown += (_, eArgs) =>
                {
                    if (eArgs.Key == VirtualKey.Enter)
                    {
                        eArgs.Handled = true;
                        SubmitQuickRule();
                    }
                };

                var addBtn = new Button { Content = "快速添加", Padding = new Thickness(10, 4, 10, 4) };
                addBtn.Click += (_, _) => SubmitQuickRule();
                Grid.SetColumn(addBtn, 1);
                quickGrid.Children.Add(addBtn);

                body.Children.Add(quickGrid);

                cardPanel.Children.Add(new Border
                {
                    Background = insetBrush,
                    BorderBrush = subtleBorder,
                    BorderThickness = new Thickness(0, 1, 0, 0),
                    CornerRadius = new CornerRadius(0, 0, 7, 7),
                    Padding = new Thickness(12, 10, 12, 10),
                    Child = body,
                });
            }

            TemplateGroupsHost.Children.Add(new Border
            {
                Background = cardBrush,
                BorderBrush = isExpanded ? expandedBorder : subtleBorder,
                BorderThickness = new Thickness(isExpanded ? 1.5 : 1),
                CornerRadius = new CornerRadius(8),
                Child = cardPanel,
            });
        }
    }
}
