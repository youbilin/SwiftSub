using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SwiftSub.Native.Models;
using SwiftSub.WinUI.Helpers;

namespace SwiftSub.WinUI.Dialogs;

public sealed record ConfigRevisionDisplayItem(long Id, string HeaderText, string SummaryText);

public sealed partial class ConfigHistoryDialog : ContentDialog
{
    public long? SelectedRollbackRevisionId { get; private set; }

    public ConfigHistoryDialog(string configName, IReadOnlyList<ConfigRevision> revisions)
    {
        ArgumentNullException.ThrowIfNull(revisions);
        InitializeComponent();
        Title = $"历史版本 · {configName}";

        if (revisions.Count == 0)
        {
            EmptyStateText.Visibility = Visibility.Visible;
            RevisionsListView.Visibility = Visibility.Collapsed;
            return;
        }

        RevisionsListView.ItemsSource = revisions
            .Select(rev => new ConfigRevisionDisplayItem(
                rev.Id,
                $"{rev.Reason} · {UiFormat.FormatTimestamp(rev.CreatedAt)}",
                $"{rev.Name} — {rev.ProxyCount} 节点 · {rev.GroupCount} 策略组 · {rev.RuleCount} 规则"))
            .ToList();
    }

    private void RestoreRevision_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: long revId })
        {
            SelectedRollbackRevisionId = revId;
            Hide();
        }
    }
}
