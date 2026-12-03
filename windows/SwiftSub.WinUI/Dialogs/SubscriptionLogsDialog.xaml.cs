using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SwiftSub.Native.Models;
using SwiftSub.ViewModels;
using SwiftSub.ViewModels.Generator;
using SwiftSub.WinUI.Helpers;

namespace SwiftSub.WinUI.Dialogs;

public sealed partial class SubscriptionLogsDialog : ContentDialog
{
    private readonly GeneratorViewModel _viewModel;
    private readonly MainShellViewModel _shell;

    public SubscriptionLogsDialog(GeneratorViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        _viewModel = viewModel;
        _shell = App.Current.Services.GetRequiredService<MainShellViewModel>();
        InitializeComponent();
        Opened += OnDialogOpened;
        Closed += OnDialogClosed;
    }

    private void OnDialogOpened(ContentDialog sender, ContentDialogOpenedEventArgs args)
    {
        _shell.EngineEventDispatched -= OnEngineEventDispatched;
        _shell.EngineEventDispatched += OnEngineEventDispatched;
        Reload();
    }

    private void OnDialogClosed(ContentDialog sender, ContentDialogClosedEventArgs args)
    {
        _shell.EngineEventDispatched -= OnEngineEventDispatched;
    }

    private void OnEngineEventDispatched(object? sender, EngineEvent ev)
    {
        if (ev is EngineEvent.RefreshStateChanged
            or EngineEvent.StateChanged { Domain: StateDomain.NodesAndSubscriptions })
        {
            Reload();
        }
    }

    private void Reload()
    {
        var snap = _viewModel.GetSubscriptionsAndLogs(40);
        SubscriptionsListView.Items.Clear();

        var hasRemoteSubs = false;
        foreach (var sub in snap.Subscriptions)
        {
            if (!string.IsNullOrWhiteSpace(sub.Url))
            {
                hasRemoteSubs = true;
            }

            SubscriptionsListView.Items.Add(BuildSubscriptionCard(sub));
        }

        IsPrimaryButtonEnabled = hasRemoteSubs;

        if (snap.Subscriptions.Count == 0)
        {
            SubscriptionsListView.Items.Add(new TextBlock
            {
                Text = "暂无订阅源",
                FontSize = 12,
                Opacity = 0.65,
            });
        }

        LogsListView.Items.Clear();
        if (snap.Logs.Count == 0)
        {
            LogsListView.Items.Add(new TextBlock
            {
                Text = "暂无刷新日志",
                FontSize = 12,
                Opacity = 0.65,
            });
        }
        else
        {
            var mono = (FontFamily)Application.Current.Resources["SwiftMonoFontFamily"];
            foreach (var log in snap.Logs)
            {
                var status = log.Ok ? "成功" : "失败";
                LogsListView.Items.Add(new TextBlock
                {
                    Text = $"[{UiFormat.FormatTimestamp(log.CreatedAt)}] {status} · {log.Message ?? "—"}",
                    FontFamily = mono,
                    FontSize = 11,
                    TextWrapping = TextWrapping.Wrap,
                });
            }
        }
    }

    private Border BuildSubscriptionCard(SubscriptionHealth sub)
    {
        var panel = new StackPanel { Spacing = 6 };
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var title = new TextBlock
        {
            Text = $"{sub.Name} ({sub.NodeCount} 节点)",
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ToolTipService.SetToolTip(title, title.Text);
        Grid.SetColumn(title, 0);
        header.Children.Add(title);

        if (!string.IsNullOrWhiteSpace(sub.Url))
        {
            var refreshBtn = new Button
            {
                Content = sub.IsRefreshing ? "刷新中…" : "刷新",
                IsEnabled = !sub.IsRefreshing,
                Margin = new Thickness(6, 0, 0, 0),
            };
            refreshBtn.Click += (_, _) =>
            {
                _viewModel.RefreshSubscription(sub.Id);
                Reload();
            };
            Grid.SetColumn(refreshBtn, 1);
            header.Children.Add(refreshBtn);
        }

        var delBtn = new Button
        {
            Content = "删除",
            Margin = new Thickness(6, 0, 0, 0),
        };
        var confirmFlyout = new Flyout();
        var confirmPanel = new StackPanel { Spacing = 8, MaxWidth = 260 };
        confirmPanel.Children.Add(new TextBlock
        {
            Text = $"确认删除订阅源「{sub.Name}」？其关联节点也会一并移除。",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
        });
        var confirmDeleteBtn = new Button
        {
            Content = "确认删除",
            HorizontalAlignment = HorizontalAlignment.Right,
            Style = (Style)Application.Current.Resources["AccentButtonStyle"],
        };
        confirmDeleteBtn.Click += (_, _) =>
        {
            confirmFlyout.Hide();
            _viewModel.DeleteSubscription(sub.Id);
            Reload();
        };
        confirmPanel.Children.Add(confirmDeleteBtn);
        confirmFlyout.Content = confirmPanel;
        delBtn.Flyout = confirmFlyout;
        Grid.SetColumn(delBtn, 2);
        header.Children.Add(delBtn);

        panel.Children.Add(header);

        if (sub.TrafficTotal > 0)
        {
            var used = sub.TrafficUpload + sub.TrafficDownload;
            var pct = Math.Min(100.0, used * 100.0 / sub.TrafficTotal);
            var bar = new ProgressBar
            {
                Minimum = 0,
                Maximum = 100,
                Value = pct,
                ShowError = pct >= 90.0,
            };
            panel.Children.Add(bar);
            panel.Children.Add(new TextBlock
            {
                Text = $"流量：{UiFormat.FormatBytes(used)} / {UiFormat.FormatBytes(sub.TrafficTotal)} ({pct:F1}%) · 到期：{UiFormat.FormatTimestamp(sub.ExpireAt)}",
                FontSize = 11,
                Opacity = 0.8,
            });
        }

        if (!string.IsNullOrWhiteSpace(sub.LastError))
        {
            panel.Children.Add(new TextBlock
            {
                Text = $"最近错误：{sub.LastError}",
                FontSize = 11,
                Foreground = ThemeHelper.GetBrush(this, "SwiftDangerBrush"),
                TextWrapping = TextWrapping.Wrap,
            });
        }

        return new Border
        {
            Background = ThemeHelper.GetBrush(this, "SwiftSurfaceInsetBrush"),
            BorderBrush = ThemeHelper.GetBrush(this, "SwiftBorderSubtleBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 9, 12, 9),
            Child = panel,
        };
    }

    private void ContentDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true;
        _viewModel.RefreshAllSubscriptions();
        Reload();
    }
}
