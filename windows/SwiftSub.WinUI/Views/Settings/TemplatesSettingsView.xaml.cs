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
            ViewModel.OpenCopyPresetEditor(preset, $"{preset} 自定义副本");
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
        var dialog = ThemeHelper.PrepareDialog(
            new ConfirmDeleteDialog(
                itemName: tplName,
                title: "确认删除自定义模板",
                message: $"确定要删除自定义模板「{tplName}」吗？",
                warning: "删除后将无法恢复该模板定义，但不会影响已保存到「我的配置」中的配置文件。"),
            this);
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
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
                Style = (Style)Application.Current.Resources["SwiftIconButtonStyle"],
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
                    Content = "删除组",
                    FontSize = 11,
                    Padding = new Thickness(8, 3, 8, 3),
                };
                delBtn.Click += (_, _) =>
                {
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

                // Rule sets belonging to this group
                foreach (var rs in ViewModel.RuleSetsForGroup(groupName))
                {
                    var rsId = rs.Id;
                    var row = new Grid { ColumnSpacing = 6 };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    row.Children.Add(new TextBlock
                    {
                        Text = $"{rs.Name} ({rs.Source})",
                        FontSize = 12,
                        VerticalAlignment = VerticalAlignment.Center,
                    });

                    var toggleBtn = new Button
                    {
                        Content = rs.Enabled ? "停用" : "启用",
                        FontSize = 11,
                        Padding = new Thickness(7, 2, 7, 2),
                    };
                    toggleBtn.Click += (_, _) =>
                    {
                        ViewModel.MutateEditor(new TemplateEditorAction.ToggleRuleSet(rsId, !rs.Enabled));
                        RenderEditorUi();
                    };
                    Grid.SetColumn(toggleBtn, 1);
                    row.Children.Add(toggleBtn);

                    var removeBtn = new Button
                    {
                        Content = "移除",
                        FontSize = 11,
                        Padding = new Thickness(7, 2, 7, 2),
                    };
                    removeBtn.Click += (_, _) =>
                    {
                        ViewModel.MutateEditor(new TemplateEditorAction.RemoveRuleSet(rsId));
                        RenderEditorUi();
                    };
                    Grid.SetColumn(removeBtn, 2);
                    row.Children.Add(removeBtn);

                    body.Children.Add(row);
                }

                // Manual rules belonging to this group
                foreach (var mr in ViewModel.ManualRulesForGroup(groupName))
                {
                    var mrIdx = mr.Index;
                    var row = new Grid { ColumnSpacing = 6 };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    row.Children.Add(new TextBlock
                    {
                        Text = mr.Line,
                        FontFamily = mono,
                        FontSize = 12,
                        VerticalAlignment = VerticalAlignment.Center,
                    });

                    var delBtn = new Button
                    {
                        Content = "删除",
                        FontSize = 11,
                        Padding = new Thickness(7, 2, 7, 2),
                    };
                    delBtn.Click += (_, _) =>
                    {
                        ViewModel.MutateEditor(new TemplateEditorAction.DeleteManualRule(mrIdx));
                        RenderEditorUi();
                    };
                    Grid.SetColumn(delBtn, 1);
                    row.Children.Add(delBtn);

                    body.Children.Add(row);
                }

                // Inline 3-mode rule adder: Catalog / URL / Manual
                var adderGrid = new Grid { ColumnSpacing = 6 };
                adderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                adderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                adderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var modeCombo = new ComboBox { SelectedIndex = 0, Width = 110 };
                modeCombo.Items.Add("手写规则");
                modeCombo.Items.Add("规则链接");
                modeCombo.Items.Add("规则库 ID");
                Grid.SetColumn(modeCombo, 0);
                adderGrid.Children.Add(modeCombo);

                var inputBox = new TextBox
                {
                    FontFamily = mono,
                    FontSize = 12,
                    PlaceholderText = "例如：DOMAIN-SUFFIX,example.com 或规则集 URL / 内置规则 ID",
                };
                Grid.SetColumn(inputBox, 1);
                adderGrid.Children.Add(inputBox);

                void SubmitInlineRule()
                {
                    var text = inputBox.Text.Trim();
                    if (string.IsNullOrWhiteSpace(text)) return;

                    var ok = modeCombo.SelectedIndex switch
                    {
                        0 => ViewModel.MutateEditor(new TemplateEditorAction.UpsertManualRule(null, groupName, text)),
                        1 => ViewModel.MutateEditor(new TemplateEditorAction.AddCustomRuleUrl(groupName, text)),
                        _ => ViewModel.MutateEditor(new TemplateEditorAction.AddCatalogRule(groupName, text)),
                    };
                    if (ok)
                    {
                        RenderEditorUi();
                    }
                }

                inputBox.PreviewKeyDown += (_, eArgs) =>
                {
                    if (eArgs.Key == VirtualKey.Enter)
                    {
                        eArgs.Handled = true;
                        SubmitInlineRule();
                    }
                };

                var addBtn = new Button { Content = "添加", Padding = new Thickness(10, 4, 10, 4) };
                addBtn.Click += (_, _) => SubmitInlineRule();
                Grid.SetColumn(addBtn, 2);
                adderGrid.Children.Add(addBtn);

                body.Children.Add(adderGrid);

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
