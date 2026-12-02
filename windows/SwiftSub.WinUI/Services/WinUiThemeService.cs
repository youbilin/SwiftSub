using Microsoft.UI;
using Microsoft.UI.Xaml;
using SwiftSub.Native.Models;
using SwiftSub.ViewModels.Services;

namespace SwiftSub.WinUI.Services;

public sealed class WinUiThemeService : IThemeService
{
    private Window? _window;
    private FrameworkElement? _rootElement;

    public ThemeMode CurrentTheme { get; private set; } = ThemeMode.System;

    public void Attach(Window window, FrameworkElement rootElement)
    {
        _window = window ?? throw new ArgumentNullException(nameof(window));
        _rootElement = rootElement ?? throw new ArgumentNullException(nameof(rootElement));
        ApplyTheme(CurrentTheme);
    }

    public void ApplyTheme(ThemeMode mode)
    {
        CurrentTheme = mode;
        if (_rootElement is null || _window is null)
        {
            return;
        }

        var elementTheme = mode switch
        {
            ThemeMode.Light => ElementTheme.Light,
            ThemeMode.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };

        _rootElement.RequestedTheme = elementTheme;

        var effectiveDark = elementTheme == ElementTheme.Dark
            || (elementTheme == ElementTheme.Default && _rootElement.ActualTheme == ElementTheme.Dark);

        var titleBar = _window.AppWindow.TitleBar;
        titleBar.ButtonBackgroundColor = Colors.Transparent;
        titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        titleBar.ButtonForegroundColor = effectiveDark ? Colors.White : Windows.UI.Color.FromArgb(255, 31, 41, 55);
    }
}
