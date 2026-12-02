using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SwiftSub.Native.Models;
using SwiftSub.ViewModels.Configs;
using SwiftSub.ViewModels.Services;
using SwiftSub.WinUI.Dialogs;
using SwiftSub.WinUI.Shell;

namespace SwiftSub.WinUI.Views.Configs;

public sealed partial class SavedConfigEditorPage : Page, IShortcutHandlerPage
{
    public SavedConfigEditorViewModel ViewModel { get; }

    private readonly IClipboardService _clipboard;
    private readonly IFileDialogService _fileDialog;
    private string? _draggingNodeName;
    private int _dragStartIndex = -1;

    public SavedConfigEditorPage()
    {
        ViewModel = App.Current.Services.GetRequiredService<SavedConfigEditorViewModel>();
        _clipboard = App.Current.Services.GetRequiredService<IClipboardService>();
        _fileDialog = App.Current.Services.GetRequiredService<IFileDialogService>();

        InitializeComponent();
        Loaded += (_, _) =>
        {
            ViewModel.LoadActiveSession();
            RenderRulesLists();
        };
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
        RenderRulesLists();
        RenderGroupMemberEditor();
        return true;
    }

    public bool HandleRedoShortcut()
    {
        if (!ViewModel.CanRedo) return false;
        ViewModel.Redo();
        RenderRulesLists();
        RenderGroupMemberEditor();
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
            GroupMemberEditorBorder.Visibility = Visibility.Collapsed;
        }
        return dismissed;
    }

    // -------------------------------------------------------------------------
    // Top Toolbar Actions
    // -------------------------------------------------------------------------

    private void BackButton_Click(object sender, RoutedEventArgs e)
    {
        Frame?.Navigate(typeof(ConfigsLibraryPage));
    }

    private void ConfigNameBox_LostFocus(object sender, RoutedEventArgs e)
    {
        ViewModel.CommitName(ConfigNameBox.Text);
    }

    private async void HistoryButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var revisions = ViewModel.ListRevisions();
            var dialog = new ConfigHistoryDialog(ViewModel.Name, revisions) { XamlRoot = XamlRoot };
            await dialog.ShowAsync();
            if (dialog.SelectedRollbackRevisionId is long revId)
            {
                ViewModel.RollbackRevision(revId);
                RenderRulesLists();
                RenderGroupMemberEditor();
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

        var qr = ViewModel.EncodeQrSvg(ViewModel.LanUrl);
        var dialog = new QrCodeDialog(
            title: $"局域网订阅 · {ViewModel.Name}",
            content: ViewModel.LanUrl,
            svg: qr.Svg,
            showCredentialWarning: false,
            suggestedFileName: $"{ViewModel.Name}-lan-qr",
            _clipboard,
            _fileDialog)
        {
            XamlRoot = XamlRoot,
        };
        await dialog.ShowAsync();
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
        var dialog = new SavedRawYamlDialog(ViewModel, _fileDialog) { XamlRoot = XamlRoot };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            RenderRulesLists();
            RenderGroupMemberEditor();
        }
    }

    private async void SaveCopy_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveCopyDialog(ViewModel.Name) { XamlRoot = XamlRoot };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            ViewModel.Save(saveAsNew: true, newName: dialog.CopyName, acceptExternal: false);
        }
    }

    // -------------------------------------------------------------------------
    // Left Nodes Column
    // -------------------------------------------------------------------------

    private async void ImportFromSource_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SavedNodeImportDialog(ViewModel) { XamlRoot = XamlRoot };
        await dialog.ShowAsync();
        RenderGroupMemberEditor();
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

        var dialog = new EditSavedNodeDialog(ViewModel, node) { XamlRoot = XamlRoot };
        await dialog.ShowAsync();
        RenderGroupMemberEditor();
    }

    private void DeleteSavedNode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string name })
        {
            ViewModel.Mutate(new SavedEditorAction.DeleteNode(name));
            RenderGroupMemberEditor();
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
    // Right Column: Tabs, Groups, Rules
    // -------------------------------------------------------------------------

    private void GroupsTab_Click(object sender, RoutedEventArgs e) => ViewModel.ActiveTab = SavedEditorTab.Groups;

    private void RulesTab_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.ActiveTab = SavedEditorTab.Rules;
        RenderRulesLists();
    }

    private void BasicTab_Click(object sender, RoutedEventArgs e) => ViewModel.ActiveTab = SavedEditorTab.BasicSettings;

    private void ToggleExpandSavedGroup_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string groupName })
        {
            return;
        }

        if (string.Equals(ViewModel.ExpandedGroupName, groupName, StringComparison.Ordinal))
        {
            ViewModel.ExpandedGroupName = null;
            GroupMemberEditorBorder.Visibility = Visibility.Collapsed;
            return;
        }

        ViewModel.ExpandedGroupName = groupName;
        RenderGroupMemberEditor();
    }

    private void RenderGroupMemberEditor()
    {
        var groupName = ViewModel.ExpandedGroupName;
        if (string.IsNullOrWhiteSpace(groupName))
        {
            GroupMemberEditorBorder.Visibility = Visibility.Collapsed;
            return;
        }

        var group = ViewModel.Groups.FirstOrDefault(g => g.Name == groupName);
        if (group is null)
        {
            GroupMemberEditorBorder.Visibility = Visibility.Collapsed;
            return;
        }

        GroupMemberEditorBorder.Visibility = Visibility.Visible;
        EditingGroupTitle.Text = $"勾选策略组「{group.Name}」的成员";
        SavedGroupMembersListView.Items.Clear();

        var selected = new HashSet<string>(group.Members, StringComparer.Ordinal);
        var candidates = new List<string> { "DIRECT", "REJECT" };
        candidates.AddRange(ViewModel.Groups.Where(g => g.Name != group.Name).Select(g => g.Name));
        candidates.AddRange(ViewModel.AllNodes.Select(n => n.Name));

        foreach (var member in candidates.Distinct(StringComparer.Ordinal))
        {
            var cb = new CheckBox
            {
                Content = member,
                IsChecked = selected.Contains(member),
            };
            var m = member;
            cb.Click += (_, _) =>
            {
                ViewModel.Mutate(new SavedEditorAction.SetGroupMember(group.Name, m, cb.IsChecked == true));
                RenderGroupMemberEditor();
            };
            SavedGroupMembersListView.Items.Add(cb);
        }
    }

    private void DeleteSavedGroup_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string name })
        {
            ViewModel.Mutate(new SavedEditorAction.DeleteGroup(name));
            RenderGroupMemberEditor();
        }
    }

    private void SavedGroupEnabled_Toggled(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleSwitch { Tag: string name } toggle)
        {
            return;
        }

        var existing = ViewModel.Groups.FirstOrDefault(g => g.Name == name);
        if (existing is not null && existing.Enabled != toggle.IsOn)
        {
            ViewModel.Mutate(new SavedEditorAction.ToggleGroup(name, toggle.IsOn));
        }
    }

    private async void OpenSavedRulePicker_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SavedRulePickerDialog(ViewModel) { XamlRoot = XamlRoot };
        await dialog.ShowAsync();
        RenderRulesLists();
    }

    private void RenderRulesLists()
    {
        var mono = (FontFamily)Application.Current.Resources["SwiftMonoFontFamily"];

        ActiveRulesListView.Items.Clear();
        for (uint i = 0; i < ViewModel.Rules.Count; i++)
        {
            var idx = i;
            var line = ViewModel.Rules[(int)i];
            ActiveRulesListView.Items.Add(BuildRuleRow(line, enabled: true, idx, mono));
        }

        DisabledRulesListView.Items.Clear();
        for (uint i = 0; i < ViewModel.DisabledRules.Count; i++)
        {
            var idx = i;
            var line = ViewModel.DisabledRules[(int)i];
            DisabledRulesListView.Items.Add(BuildRuleRow(line, enabled: false, idx, mono));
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
        Grid.SetColumn(tb, 0);
        grid.Children.Add(tb);

        var toggleBtn = new Button
        {
            Content = enabled ? "停用" : "启用",
            Padding = new Thickness(8, 3, 8, 3),
            FontSize = 11,
        };
        toggleBtn.Click += (_, _) =>
        {
            ViewModel.Mutate(new SavedEditorAction.ToggleRule(index, !enabled));
            RenderRulesLists();
        };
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
            delBtn.Click += (_, _) =>
            {
                ViewModel.Mutate(new SavedEditorAction.DeleteRule(index));
                RenderRulesLists();
            };
            Grid.SetColumn(delBtn, 2);
            grid.Children.Add(delBtn);
        }

        return grid;
    }
}
