using H.NotifyIcon;
using Microsoft.UI.Xaml;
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
        bool startMinimized,
        RoutedEventHandler onOpen,
        RoutedEventHandler onCopyUrl,
        RoutedEventHandler onRefreshAll,
        RoutedEventHandler onExit)
    {
        var menu = new MenuFlyout();

        var openItem = new MenuFlyoutItem { Text = "打开 SwiftSub", Icon = new FontIcon { Glyph = "\uE8A7" } };
        openItem.Click += onOpen;
        menu.Items.Add(openItem);

        var copyItem = new MenuFlyoutItem { Text = "复制当前订阅链接", Icon = new FontIcon { Glyph = "\uE71B" } };
        copyItem.Click += onCopyUrl;
        menu.Items.Add(copyItem);

        var refreshItem = new MenuFlyoutItem { Text = "刷新全部订阅", Icon = new FontIcon { Glyph = "\uE72C" } };
        refreshItem.Click += onRefreshAll;
        menu.Items.Add(refreshItem);

        menu.Items.Add(new MenuFlyoutSeparator());

        var exitItem = new MenuFlyoutItem { Text = "退出 SwiftSub", Icon = new FontIcon { Glyph = "\uE7E8" } };
        exitItem.Click += onExit;
        menu.Items.Add(exitItem);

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
