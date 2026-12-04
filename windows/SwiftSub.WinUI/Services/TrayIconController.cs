using CommunityToolkit.Mvvm.Input;
using H.NotifyIcon;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;

namespace SwiftSub.WinUI.Services;

/// <summary>
/// Owns the native <see cref="System.Drawing.Icon"/> lifetime and safely initializes
/// <see cref="TaskbarIcon"/> with graceful fallback in headless CI sessions without Explorer.
/// </summary>
internal sealed class TrayIconController : IDisposable
{
    private readonly TaskbarIcon _trayIcon;
    private System.Drawing.Icon? _icon;
    private bool _disposed;

    public bool IsCreated { get; private set; }

    public TrayIconController(TaskbarIcon trayIcon)
    {
        _trayIcon = trayIcon ?? throw new ArgumentNullException(nameof(trayIcon));
    }

    public void Initialize(
        DispatcherQueue dispatcherQueue,
        bool startMinimized,
        Action onOpen,
        Action onCopyUrl,
        Action onRefreshAll,
        Action onExit)
    {
        ArgumentNullException.ThrowIfNull(dispatcherQueue);
        ArgumentNullException.ThrowIfNull(onOpen);
        ArgumentNullException.ThrowIfNull(onCopyUrl);
        ArgumentNullException.ThrowIfNull(onRefreshAll);
        ArgumentNullException.ThrowIfNull(onExit);

        // H.NotifyIcon ContextMenuMode=PopupMenu converts MenuFlyout into a native Win32 menu
        // and dispatches MenuFlyoutItem.Command (NOT the WinUI MenuFlyoutItem.Click event).
        // Enqueue onto DispatcherQueue so callbacks run on the UI thread AFTER TrackPopupMenuEx returns.
        RelayCommand MakeMenuCommand(Action action) => new(() =>
        {
            if (!dispatcherQueue.TryEnqueue(() => action()))
            {
                action();
            }
        });

        var menu = new MenuFlyout();

        menu.Items.Add(new MenuFlyoutItem
        {
            Text = "打开 SwiftSub",
            Icon = new FontIcon { Glyph = "\xE8A7" },
            Command = MakeMenuCommand(onOpen),
        });

        menu.Items.Add(new MenuFlyoutItem
        {
            Text = "复制当前订阅链接",
            Icon = new FontIcon { Glyph = "\xE71B" },
            Command = MakeMenuCommand(onCopyUrl),
        });

        menu.Items.Add(new MenuFlyoutItem
        {
            Text = "刷新全部订阅",
            Icon = new FontIcon { Glyph = "\xE72C" },
            Command = MakeMenuCommand(onRefreshAll),
        });

        menu.Items.Add(new MenuFlyoutSeparator());

        menu.Items.Add(new MenuFlyoutItem
        {
            Text = "退出 SwiftSub",
            Icon = new FontIcon { Glyph = "\xE7E8" },
            Command = MakeMenuCommand(onExit),
        });

        _trayIcon.ContextFlyout = menu;

        var icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "swiftsub.ico");
        if (File.Exists(icoPath))
        {
            _icon = new System.Drawing.Icon(icoPath);
        }

        try
        {
            if (_icon is not null)
            {
                _trayIcon.Icon = _icon;
            }

            _trayIcon.ForceCreate(enablesEfficiencyMode: startMinimized);
            IsCreated = true;
        }
        catch (InvalidOperationException)
        {
            // Headless / CI sessions without an interactive Explorer shell cannot register Shell_NotifyIcon.
            IsCreated = false;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            _trayIcon.Dispose();
        }
        catch (InvalidOperationException)
        {
        }

        _icon?.Dispose();
        _icon = null;
    }
}
