using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using SwiftSub.Native.Models;
using SwiftSub.ViewModels.Generator;
using SwiftSub.WinUI.Helpers;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace SwiftSub.WinUI.Controls;

public sealed partial class NodeSidebarControl : UserControl
{
    public GeneratorViewModel? ViewModel
    {
        get => (GeneratorViewModel?)GetValue(ViewModelProperty);
        set => SetValue(ViewModelProperty, value);
    }

    public static readonly DependencyProperty ViewModelProperty =
        DependencyProperty.Register(
            nameof(ViewModel),
            typeof(GeneratorViewModel),
            typeof(NodeSidebarControl),
            new PropertyMetadata(null));

    public event EventHandler? AddSourceRequested;
    public event EventHandler? SubscriptionsLogsRequested;
    public event EventHandler? BatchRenameRequested;
    public event EventHandler<string>? EditNodeRequested;
    public event EventHandler<string>? ShareNodeQrRequested;

    private string? _draggingKey;
    private int _dragStartIndex = -1;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _searchDebounceTimer;

    public NodeSidebarControl()
    {
        InitializeComponent();
        Unloaded += (_, _) => _searchDebounceTimer?.Stop();
    }

    public bool FocusSearchBox()
    {
        if (ViewModel is null)
        {
            return false;
        }

        if (!ViewModel.ShowNodeSearch)
        {
            ViewModel.IsNodeSearchForcedOpen = true;
            UpdateLayout();
        }

        if (NodeSearchBorder.Visibility == Visibility.Visible)
        {
            NodeSearchBox.Focus(FocusState.Programmatic);
            NodeSearchBox.SelectAll();
            return true;
        }

        return false;
    }

    private void NodeSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (ViewModel is null)
        {
            return;
        }

        var current = NodeSearchBox.Text ?? string.Empty;
        if (string.Equals(current, ViewModel.NodeSearchQuery, StringComparison.Ordinal))
        {
            return;
        }

        ThemeHelper.Debounce(DispatcherQueue, ref _searchDebounceTimer, 90, () =>
        {
            if (ViewModel is not null)
            {
                ViewModel.NodeSearchQuery = NodeSearchBox.Text ?? string.Empty;
            }
        });
    }

    private void NodeSearchBox_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape && ViewModel is not null)
        {
            _searchDebounceTimer?.Stop();
            NodeSearchBox.Text = string.Empty;
            ViewModel.NodeSearchQuery = string.Empty;
            ViewModel.IsNodeSearchForcedOpen = false;
            NodesListView.Focus(FocusState.Programmatic);
            e.Handled = true;
        }
    }

    private void ClearSearch_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not null)
        {
            _searchDebounceTimer?.Stop();
            NodeSearchBox.Text = string.Empty;
            ViewModel.NodeSearchQuery = string.Empty;
            ViewModel.IsNodeSearchForcedOpen = false;
        }
    }

    private void AddSourceButton_Click(object sender, RoutedEventArgs e) =>
        AddSourceRequested?.Invoke(this, EventArgs.Empty);

    private void SubscriptionsButton_Click(object sender, RoutedEventArgs e) =>
        SubscriptionsLogsRequested?.Invoke(this, EventArgs.Empty);

    private void BatchEnable_Click(object sender, RoutedEventArgs e) =>
        ViewModel?.BatchToggleFilteredNodes(BatchToggleMode.Enable);

    private void BatchDisable_Click(object sender, RoutedEventArgs e) =>
        ViewModel?.BatchToggleFilteredNodes(BatchToggleMode.Disable);

    private void BatchInvert_Click(object sender, RoutedEventArgs e) =>
        ViewModel?.BatchToggleFilteredNodes(BatchToggleMode.Invert);

    private void BatchRename_Click(object sender, RoutedEventArgs e) =>
        BatchRenameRequested?.Invoke(this, EventArgs.Empty);

    private void NodeShareQr_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string key })
        {
            ShareNodeQrRequested?.Invoke(this, key);
        }
    }

    private void NodeEdit_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string key })
        {
            EditNodeRequested?.Invoke(this, key);
        }
    }

    private void NodeDelete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string key })
        {
            ViewModel?.DeleteNode(key);
        }
    }

    private void NodeEnabledToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (ViewModel is null || sender is not ToggleSwitch { Tag: string key } toggle)
        {
            return;
        }

        var item = ViewModel.Nodes.FirstOrDefault(n => n.Key == key);
        if (item is not null && item.Enabled != toggle.IsOn)
        {
            ViewModel.ToggleNodeEnabled(key, toggle.IsOn);
        }
    }

    private void NodeRow_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (sender is Border border && border.FindName("HoverActions") is UIElement actions)
        {
            actions.Visibility = Visibility.Visible;
            actions.IsHitTestVisible = true;
        }
    }

    private void NodeRow_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (sender is Border border)
        {
            ResetHoverActions(border);
        }
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "XAML event handler requires an instance method.")]
    private void NodesListView_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.ItemContainer?.ContentTemplateRoot is Border border)
        {
            ResetHoverActions(border);
        }
    }

    private static void ResetHoverActions(FrameworkElement rowRoot)
    {
        if (rowRoot.FindName("HoverActions") is UIElement actions)
        {
            actions.Visibility = Visibility.Collapsed;
            actions.IsHitTestVisible = false;
        }
    }

    private void NodesListView_DragItemsStarting(object sender, DragItemsStartingEventArgs e)
    {
        if (ViewModel is null || e.Items.FirstOrDefault() is not NodeRowItemViewModel item)
        {
            return;
        }

        e.Data.RequestedOperation = DataPackageOperation.Move;
        _draggingKey = item.Key;
        _dragStartIndex = ViewModel.Nodes.IndexOf(item);
    }

    private void NodesListView_DragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args)
    {
        if (ViewModel is null || string.IsNullOrWhiteSpace(_draggingKey))
        {
            return;
        }

        var fromKey = _draggingKey;
        var oldIndex = _dragStartIndex;
        _draggingKey = null;
        _dragStartIndex = -1;

        var newIndex = -1;
        for (int i = 0; i < ViewModel.Nodes.Count; i++)
        {
            if (ViewModel.Nodes[i].Key == fromKey)
            {
                newIndex = i;
                break;
            }
        }

        if (newIndex < 0 || newIndex == oldIndex || ViewModel.Nodes.Count < 2)
        {
            return;
        }

        // Determine target neighbor key matching Rust engine's reorder semantics
        var target = ThemeHelper.ResolveReorderTarget(ViewModel.Nodes, oldIndex, newIndex);
        if (!string.IsNullOrWhiteSpace(target?.Key))
        {
            ViewModel.ReorderNode(fromKey, target.Key);
        }
    }
}
