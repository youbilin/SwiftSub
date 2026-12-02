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

    public GeneratorPage()
    {
        ViewModel = App.Current.Services.GetRequiredService<GeneratorViewModel>();
        _clipboard = App.Current.Services.GetRequiredService<IClipboardService>();
        _fileDialog = App.Current.Services.GetRequiredService<IFileDialogService>();

        InitializeComponent();
        SidebarColumn.Width = new GridLength(ViewModel.SidebarWidth);
        Loaded += (_, _) => ViewModel.RefreshAll();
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

        var dialog = ThemeHelper.PrepareDialog(new GenerationPreviewDialog(preview, _clipboard), this);
        await dialog.ShowAsync();
    }

    private async void SaveAsNewButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = ThemeHelper.PrepareDialog(new SaveConfigAsDialog(ViewModel, ViewModel.ConfigName), this);
        await dialog.ShowAsync();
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
            var dialog = ThemeHelper.PrepareDialog(
                new QrCodeDialog(
                    title: "局域网订阅二维码",
                    content: url,
                    svg: qr.Svg,
                    showCredentialWarning: false,
                    suggestedFileName: "swiftsub-lan-qr",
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

    private void ErrorInfoBar_Closed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        ViewModel.ErrorMessage = null;
    }

    // -------------------------------------------------------------------------
    // Node Sidebar Dialog Triggers
    // -------------------------------------------------------------------------

    private async void NodeSidebar_AddSourceRequested(object? sender, EventArgs e)
    {
        var dialog = ThemeHelper.PrepareDialog(new AddSourceDialog(ViewModel, _clipboard, _fileDialog), this);
        await dialog.ShowAsync();
    }

    private async void NodeSidebar_SubscriptionsLogsRequested(object? sender, EventArgs e)
    {
        var dialog = ThemeHelper.PrepareDialog(new SubscriptionLogsDialog(ViewModel), this);
        await dialog.ShowAsync();
    }

    private async void NodeSidebar_BatchRenameRequested(object? sender, EventArgs e)
    {
        var dialog = ThemeHelper.PrepareDialog(new BatchRenameDialog(ViewModel), this);
        await dialog.ShowAsync();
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
            var dialog = ThemeHelper.PrepareDialog(new EditWorkspaceNodeDialog(ViewModel, detail), this);
            await dialog.ShowAsync();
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
            var dialog = ThemeHelper.PrepareDialog(
                new QrCodeDialog(
                    title: $"节点分享 · {item?.Name ?? nodeKey}",
                    content: link,
                    svg: qr.Svg,
                    showCredentialWarning: true,
                    suggestedFileName: "swiftsub-node-qr",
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

    // -------------------------------------------------------------------------
    // Resizable Sidebar Splitter
    // -------------------------------------------------------------------------

    private void SplitterThumb_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (ThemeHelper.GetBrush(this, "SwiftBrandAccentBrush") is { } accent)
        {
            SplitterBar.Background = accent;
        }
        SplitterBar.Height = 68;
    }

    private void SplitterThumb_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (_isDraggingSplitter)
        {
            return;
        }

        if (ThemeHelper.GetBrush(this, "SwiftBorderItemBrush") is { } itemBrush)
        {
            SplitterBar.Background = itemBrush;
        }
        SplitterBar.Height = 44;
    }

    private void SplitterThumb_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        _isDraggingSplitter = true;
        _dragStartX = e.GetCurrentPoint(WorkbenchGrid).Position.X;
        _dragStartWidth = SidebarColumn.ActualWidth;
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
        if (ThemeHelper.GetBrush(this, "SwiftBorderItemBrush") is { } itemBrush)
        {
            SplitterBar.Background = itemBrush;
        }
        SplitterBar.Height = 44;
        ViewModel.PersistSidebarWidth(SidebarColumn.ActualWidth, WorkbenchGrid.ActualWidth);
        e.Handled = true;
    }

    private void SplitterThumb_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (_isDraggingSplitter)
        {
            _isDraggingSplitter = false;
            if (ThemeHelper.GetBrush(this, "SwiftBorderItemBrush") is { } itemBrush)
            {
                SplitterBar.Background = itemBrush;
            }
            SplitterBar.Height = 44;
            ViewModel.PersistSidebarWidth(SidebarColumn.ActualWidth, WorkbenchGrid.ActualWidth);
        }
    }

    // -------------------------------------------------------------------------
    // Right Routing Area Handlers
    // -------------------------------------------------------------------------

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
        var dialog = ThemeHelper.PrepareDialog(new FilterGroupDialog(ViewModel), this);
        await dialog.ShowAsync();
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

        var dialog = ThemeHelper.PrepareDialog(new FilterGroupDialog(ViewModel, existing), this);
        await dialog.ShowAsync();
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

    private async void Card_OpenRulePickerRequested(object? sender, PolicyGroupCardViewModel card)
    {
        var dialog = ThemeHelper.PrepareDialog(new WorkspaceRulePickerDialog(ViewModel, card.Name), this);
        await dialog.ShowAsync();
    }

    private async void Card_OpenRuleContentRequested(object? sender, RuleSetItem ruleSet)
    {
        var dialog = ThemeHelper.PrepareDialog(new RuleContentDialog(ViewModel, ruleSet), this);
        await dialog.ShowAsync();
    }

    private void PolicyGroupsListView_DragItemsStarting(object sender, DragItemsStartingEventArgs e)
    {
        if (e.Items.FirstOrDefault() is not PolicyGroupCardViewModel card)
        {
            return;
        }

        if (card.IsExpanded)
        {
            e.Cancel = true;
            return;
        }

        _draggingGroupId = card.Id;
        _dragGroupStartIndex = ViewModel.PolicyGroups.IndexOf(card);
    }

    private void PolicyGroupsListView_DragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args)
    {
        if (string.IsNullOrWhiteSpace(_draggingGroupId))
        {
            return;
        }

        var fromId = _draggingGroupId;
        var oldIndex = _dragGroupStartIndex;
        _draggingGroupId = null;
        _dragGroupStartIndex = -1;

        var newIndex = -1;
        for (int i = 0; i < ViewModel.PolicyGroups.Count; i++)
        {
            if (ViewModel.PolicyGroups[i].Id == fromId)
            {
                newIndex = i;
                break;
            }
        }

        if (newIndex < 0 || newIndex == oldIndex || ViewModel.PolicyGroups.Count < 2)
        {
            return;
        }

        string? toId = newIndex < oldIndex
            ? (newIndex + 1 < ViewModel.PolicyGroups.Count ? ViewModel.PolicyGroups[newIndex + 1].Id : null)
            : (newIndex - 1 >= 0 ? ViewModel.PolicyGroups[newIndex - 1].Id : null);

        if (!string.IsNullOrWhiteSpace(toId))
        {
            ViewModel.ReorderPolicyGroup(fromId, toId);
        }
    }
}
