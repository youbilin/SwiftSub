using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using SwiftSub.Native.Models;
using SwiftSub.ViewModels.Generator;
using SwiftSub.ViewModels.Services;
using SwiftSub.WinUI.Controls;
using SwiftSub.WinUI.Dialogs;
using SwiftSub.WinUI.Helpers;
using SwiftSub.WinUI.Shell;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace SwiftSub.WinUI.Views.Generator;

public sealed partial class GeneratorPage : Page, IShortcutHandlerPage
{
    public GeneratorViewModel ViewModel { get; }

    private readonly IClipboardService _clipboard;
    private readonly IFileDialogService _fileDialog;
    private bool _isDraggingSplitter;
    private double _dragStartX;
    private double _dragStartWidth;
    private string? _draggingGroupId;
    private int _dragGroupStartIndex = -1;
    private int _dragGroupRawStartIndex = -1;

    public GeneratorPage()
    {
        ViewModel = App.Current.Services.GetRequiredService<GeneratorViewModel>();
        _clipboard = App.Current.Services.GetRequiredService<IClipboardService>();
        _fileDialog = App.Current.Services.GetRequiredService<IFileDialogService>();

        InitializeComponent();
        SidebarColumn.Width = new GridLength(ViewModel.SidebarWidth);
        Loaded += (_, _) =>
        {
            // ViewModel stays live via EngineEventDispatched; avoid redundant full FFI refresh on every cached tab switch.
            if (ViewModel.PolicyGroups.Count == 0)
            {
                ViewModel.RefreshAll();
            }
        };
    }

    // -------------------------------------------------------------------------
    // IShortcutHandlerPage (Ctrl+S, Ctrl+Z, Ctrl+F, Esc)
    // -------------------------------------------------------------------------

    public bool HandleSaveShortcut()
    {
        ViewModel.SaveCurrent();
        return true;
    }

    public bool HandleUndoShortcut()
    {
        if (!ViewModel.UndoAvailable)
        {
            return false;
        }

        ViewModel.Undo();
        return true;
    }

    public bool HandleFindShortcut()
    {
        // Priority: expanded group member search (>8) -> left node sidebar search
        if (ViewModel.ExpandedGroupId is not null)
        {
            var container = PolicyGroupsListView.ContainerFromItem(
                ViewModel.PolicyGroups.FirstOrDefault(g => g.Id == ViewModel.ExpandedGroupId));
            if (container is ListViewItem { ContentTemplateRoot: PolicyGroupAccordionCard card }
                && card.FocusMemberSearchBox())
            {
                return true;
            }
        }

        return NodeSidebar.FocusSearchBox();
    }

    public bool HandleEscapeShortcut() => ViewModel.TryDismissInlineOverlay();

    // -------------------------------------------------------------------------
    // Top Bar Dialog Triggers
    // -------------------------------------------------------------------------

    private async void PreviewButton_Click(object sender, RoutedEventArgs e)
    {
        var preview = ViewModel.BuildGenerationPreview();
        if (preview is null)
        {
            return;
        }

        await ThemeHelper.ShowDialogAsync(new GenerationPreviewDialog(preview, _clipboard), this);
    }

    private async void SaveAsNewButton_Click(object sender, RoutedEventArgs e)
    {
        await ThemeHelper.ShowDialogAsync(new SaveConfigAsDialog(ViewModel, ViewModel.ConfigName), this);
    }

    private async void ShowLanQrButton_Click(object sender, RoutedEventArgs e)
    {
        var url = ViewModel.LanSubscriptionUrl;
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        try
        {
            var qr = ViewModel.EncodeQrSvg(url);
            await ThemeHelper.ShowDialogAsync(
                new QrCodeDialog(
                    title: "局域网订阅二维码",
                    content: url,
                    svg: qr.Svg,
                    showCredentialWarning: false,
                    suggestedFileName: "swiftsub-lan-qr",
                    _clipboard,
                    _fileDialog),
                this);
        }
        catch (SwiftSubEngineException ex)
        {
            ViewModel.ErrorMessage = ex.Message;
        }
    }

    private void ErrorInfoBar_Closed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        ViewModel.ErrorMessage = null;
    }

    // -------------------------------------------------------------------------
    // Node Sidebar Dialog Triggers
    // -------------------------------------------------------------------------

    private async void NodeSidebar_AddSourceRequested(object? sender, EventArgs e)
    {
        await ThemeHelper.ShowDialogAsync(new AddSourceDialog(ViewModel, _clipboard, _fileDialog), this);
    }

    private async void NodeSidebar_SubscriptionsLogsRequested(object? sender, EventArgs e)
    {
        await ThemeHelper.ShowDialogAsync(new SubscriptionLogsDialog(ViewModel), this);
    }

    private async void NodeSidebar_BatchRenameRequested(object? sender, EventArgs e)
    {
        await ThemeHelper.ShowDialogAsync(new BatchRenameDialog(ViewModel), this);
    }

    private async void NodeSidebar_EditNodeRequested(object? sender, string nodeKey)
    {
        var item = ViewModel.Nodes.FirstOrDefault(n => n.Key == nodeKey);
        if (item is { IsChain: true })
        {
            var chain = ViewModel.Chains.FirstOrDefault(c => c.Name == item.Name);
            if (chain is not null)
            {
                ViewModel.BeginEditChain(chain);
            }
            return;
        }

        try
        {
            var detail = ViewModel.GetNodeEditDetail(nodeKey);
            await ThemeHelper.ShowDialogAsync(new EditWorkspaceNodeDialog(ViewModel, detail), this);
        }
        catch (SwiftSubEngineException ex)
        {
            ViewModel.ErrorMessage = ex.Message;
        }
    }

    private async void NodeSidebar_ShareNodeQrRequested(object? sender, string nodeKey)
    {
        try
        {
            var link = ViewModel.ExportNodeShareLink(nodeKey);
            var qr = ViewModel.EncodeQrSvg(link);
            var item = ViewModel.Nodes.FirstOrDefault(n => n.Key == nodeKey);
            await ThemeHelper.ShowDialogAsync(
                new QrCodeDialog(
                    title: $"节点分享 · {item?.Name ?? nodeKey}",
                    content: link,
                    svg: qr.Svg,
                    showCredentialWarning: true,
                    suggestedFileName: "swiftsub-node-qr",
                    _clipboard,
                    _fileDialog),
                this);
        }
        catch (SwiftSubEngineException ex)
        {
            ViewModel.ErrorMessage = ex.Message;
        }
    }

    // -------------------------------------------------------------------------
    // Resizable Sidebar Splitter
    // -------------------------------------------------------------------------

    private void WorkbenchGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width <= 0)
        {
            return;
        }

        var maxWidth = Math.Clamp(e.NewSize.Width * 0.42, 280, 440);
        if (SidebarColumn.Width.IsAbsolute && SidebarColumn.Width.Value > maxWidth)
        {
            SidebarColumn.Width = new GridLength(Math.Max(GeneratorViewModel.MinSidebarWidth, maxWidth));
        }
    }

    private void SplitterThumb_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        SplitterAccentBar.Opacity = 1;
    }

    private void SplitterThumb_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (_isDraggingSplitter)
        {
            return;
        }

        SplitterAccentBar.Opacity = 0;
    }

    private void SplitterThumb_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        _isDraggingSplitter = true;
        _dragStartX = e.GetCurrentPoint(WorkbenchGrid).Position.X;
        _dragStartWidth = SidebarColumn.ActualWidth;
        SplitterAccentBar.Opacity = 1;
        SplitterThumb.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void SplitterThumb_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDraggingSplitter)
        {
            return;
        }

        var delta = e.GetCurrentPoint(WorkbenchGrid).Position.X - _dragStartX;
        var maxWidth = Math.Clamp(WorkbenchGrid.ActualWidth * 0.42, 280, 440);
        var next = Math.Clamp(_dragStartWidth + delta, GeneratorViewModel.MinSidebarWidth, maxWidth);
        SidebarColumn.Width = new GridLength(next);
        e.Handled = true;
    }

    private void SplitterThumb_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDraggingSplitter)
        {
            return;
        }

        _isDraggingSplitter = false;
        SplitterThumb.ReleasePointerCapture(e.Pointer);
        SplitterAccentBar.Opacity = 0;
        ViewModel.PersistSidebarWidth(SidebarColumn.ActualWidth, WorkbenchGrid.ActualWidth);
        e.Handled = true;
    }

    private void SplitterThumb_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (_isDraggingSplitter)
        {
            _isDraggingSplitter = false;
            SplitterAccentBar.Opacity = 0;
            ViewModel.PersistSidebarWidth(SidebarColumn.ActualWidth, WorkbenchGrid.ActualWidth);
        }
    }

    // -------------------------------------------------------------------------
    // Right Routing Area Handlers
    // -------------------------------------------------------------------------

    private void ToggleAddGroupPanel_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.ToggleAddGroupPanel();
        if (ViewModel.IsAddGroupPanelOpen)
        {
            UpdateLayout();
            NewGroupNameBox.Focus(FocusState.Programmatic);
        }
    }

    private void GroupsTab_Click(object sender, RoutedEventArgs e)
    {
        ThemeHelper.KeepChecked(sender);
        ViewModel.ActiveRoutingTab = RoutingSectionTab.Groups;
    }

    private void ChainsTab_Click(object sender, RoutedEventArgs e)
    {
        ThemeHelper.KeepChecked(sender);
        ViewModel.ActiveRoutingTab = RoutingSectionTab.Chains;
    }

    private void NewGroupName_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            ViewModel.CreatePolicyGroup();
        }
        else if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            ViewModel.IsAddGroupPanelOpen = false;
        }
    }

    private void DnsOverrideToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleSwitch toggle && ViewModel.DnsOverride != toggle.IsOn)
        {
            ViewModel.SetDnsOverride(toggle.IsOn);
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

    private void RestoreBuiltinGroup_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string moduleId })
        {
            ViewModel.RestoreBuiltinGroup(moduleId);
        }
    }

    private async void OpenNewFilterGroup_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.IsAddGroupPanelOpen = false;
        await ThemeHelper.ShowDialogAsync(new FilterGroupDialog(ViewModel), this);
    }

    private async void EditFilterGroup_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string name })
        {
            return;
        }

        var existing = ViewModel.FilterGroups.FirstOrDefault(f => f.Name == name);
        if (existing is null)
        {
            return;
        }

        await ThemeHelper.ShowDialogAsync(new FilterGroupDialog(ViewModel, existing), this);
    }

    private void DeleteFilterGroup_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string name })
        {
            ViewModel.DeleteFilterGroup(name);
        }
    }

    private void PolicyGroupCard_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not PolicyGroupAccordionCard card)
        {
            return;
        }

        card.Workspace = ViewModel;
        card.OpenRulePickerRequested -= Card_OpenRulePickerRequested;
        card.OpenRulePickerRequested += Card_OpenRulePickerRequested;
        card.OpenRuleContentRequested -= Card_OpenRuleContentRequested;
        card.OpenRuleContentRequested += Card_OpenRuleContentRequested;
    }

    private void PolicyGroupCard_Unloaded(object sender, RoutedEventArgs e)
    {
        if (sender is PolicyGroupAccordionCard card)
        {
            card.OpenRulePickerRequested -= Card_OpenRulePickerRequested;
            card.OpenRuleContentRequested -= Card_OpenRuleContentRequested;
        }
    }

    private async void Card_OpenRulePickerRequested(object? sender, PolicyGroupCardViewModel card)
    {
        await ThemeHelper.ShowDialogAsync(new WorkspaceRulePickerDialog(ViewModel, card.Name), this);
    }

    private async void Card_OpenRuleContentRequested(object? sender, RuleSetItem ruleSet)
    {
        await ThemeHelper.ShowDialogAsync(new RuleContentDialog(ViewModel, ruleSet), this);
    }

    private void PolicyGroupsListView_DragItemsStarting(object sender, DragItemsStartingEventArgs e)
    {
        if (e.Items.FirstOrDefault() is not PolicyGroupCardViewModel card)
        {
            return;
        }

        if (card.IsExpanded || card.IsSystemTarget)
        {
            e.Cancel = true;
            return;
        }

        e.Data.RequestedOperation = DataPackageOperation.Move;
        _draggingGroupId = card.Id;
        _dragGroupRawStartIndex = ViewModel.PolicyGroups.IndexOf(card);
        _dragGroupStartIndex = IndexInReorderableGroups(card.Id);
    }

    private void PolicyGroupsListView_DragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args)
    {
        if (string.IsNullOrWhiteSpace(_draggingGroupId))
        {
            return;
        }

        var fromId = _draggingGroupId;
        var oldIndex = _dragGroupStartIndex;
        var rawOldIndex = _dragGroupRawStartIndex;
        _draggingGroupId = null;
        _dragGroupStartIndex = -1;
        _dragGroupRawStartIndex = -1;

        var reorderable = ViewModel.PolicyGroups.Where(g => !g.IsSystemTarget).ToList();
        var newIndex = -1;
        for (int i = 0; i < reorderable.Count; i++)
        {
            if (reorderable[i].Id == fromId)
            {
                newIndex = i;
                break;
            }
        }

        var rawNewIndex = -1;
        for (int i = 0; i < ViewModel.PolicyGroups.Count; i++)
        {
            if (ViewModel.PolicyGroups[i].Id == fromId)
            {
                rawNewIndex = i;
                break;
            }
        }

        var target = ThemeHelper.ResolveReorderTarget(reorderable, oldIndex, newIndex);
        if (!string.IsNullOrWhiteSpace(target?.Id))
        {
            ViewModel.ReorderPolicyGroup(fromId, target.Id);
        }
        else if (rawNewIndex >= 0 && rawNewIndex != rawOldIndex)
        {
            ViewModel.RefreshWorkspace();
        }
    }

    private int IndexInReorderableGroups(string groupId)
    {
        var idx = 0;
        foreach (var group in ViewModel.PolicyGroups)
        {
            if (group.IsSystemTarget)
            {
                continue;
            }

            if (string.Equals(group.Id, groupId, StringComparison.Ordinal))
            {
                return idx;
            }

            idx++;
        }

        return -1;
    }
}
