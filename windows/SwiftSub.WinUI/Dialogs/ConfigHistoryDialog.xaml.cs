using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SwiftSub.Native.Models;
using SwiftSub.WinUI.Helpers;

namespace SwiftSub.WinUI.Dialogs;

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
            RevisionsListView.Items.Add(new TextBlock
            {
                Text = "暂无历史版本记录",
                Opacity = 0.7,
                Margin = new Thickness(4, 12, 4, 12),
            });
            return;
        }

        foreach (var rev in revisions)
        {
            var grid = new Grid { ColumnSpacing = 10 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var info = new StackPanel { Spacing = 2 };
            info.Children.Add(new TextBlock
            {
                Text = $"{rev.Reason} · {UiFormat.FormatTimestamp(rev.CreatedAt)}",
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                FontSize = 13,
            });
            info.Children.Add(new TextBlock
            {
                Text = $"{rev.Name} — {rev.ProxyCount} 节点 · {rev.GroupCount} 策略组 · {rev.RuleCount} 规则",
                FontSize = 12,
                Opacity = 0.75,
            });
            Grid.SetColumn(info, 0);
            grid.Children.Add(info);

            var revId = rev.Id;
            var restoreBtn = new Button
            {
                Content = "恢复此版本",
                VerticalAlignment = VerticalAlignment.Center,
            };
            restoreBtn.Click += (_, _) =>
            {
                SelectedRollbackRevisionId = revId;
                Hide();
            };
            Grid.SetColumn(restoreBtn, 1);
            grid.Children.Add(restoreBtn);

            RevisionsListView.Items.Add(new Border
            {
                BorderBrush = (Brush)Application.Current.Resources["SwiftBorderSubtleBrush"],
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 2, 0, 2),
                Child = grid,
            });
        }
    }
}
