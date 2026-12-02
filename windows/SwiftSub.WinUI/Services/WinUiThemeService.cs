using Microsoft.UI;
using Microsoft.UI.Xaml;
using SwiftSub.Native.Models;
using SwiftSub.ViewModels.Services;

namespace SwiftSub.WinUI.Services;

public sealed class WinUiThemeService : IThemeService
{
    private Window? _window;
    private FrameworkElement? _rootElement;
    private ElementTheme _lastEffectiveTheme = ElementTheme.Light;

    public ThemeMode CurrentTheme { get; private set; } = ThemeMode.System;

    public ElementTheme EffectiveTheme => _rootElement?.ActualTheme ?? ElementTheme.Light;

    public event EventHandler<ElementTheme>? EffectiveThemeChanged;

    public void Attach(Window window, FrameworkElement rootElement)
    {
        if (_rootElement is not null)
        {
            _rootElement.ActualThemeChanged -= OnRootActualThemeChanged;
        }

        _window = window ?? throw new ArgumentNullException(nameof(window));
        _rootElement = rootElement ?? throw new ArgumentNullException(nameof(rootElement));
        _lastEffectiveTheme = _rootElement.ActualTheme;
        _rootElement.ActualThemeChanged += OnRootActualThemeChanged;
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
        UpdateTitleBarColors(elementTheme);
        NotifyIfEffectiveThemeChanged();
    }

    private void OnRootActualThemeChanged(FrameworkElement sender, object args)
    {
        UpdateTitleBarColors(_rootElement?.RequestedTheme ?? ElementTheme.Default);
        NotifyIfEffectiveThemeChanged();
    }

    private void NotifyIfEffectiveThemeChanged()
    {
        if (_rootElement is null)
        {
            return;
        }

        var current = _rootElement.ActualTheme;
        if (current != _lastEffectiveTheme)
        {
            _lastEffectiveTheme = current;
            EffectiveThemeChanged?.Invoke(this, current);
        }
    }

    private void UpdateTitleBarColors(ElementTheme elementTheme)
    {
        if (_rootElement is null || _window is null)
        {
            return;
        }

        var effectiveDark = elementTheme == ElementTheme.Dark
            || (elementTheme == ElementTheme.Default && _rootElement.ActualTheme == ElementTheme.Dark);

        var titleBar = _window.AppWindow.TitleBar;
        titleBar.ButtonBackgroundColor = Colors.Transparent;
        titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;

        if (effectiveDark)
        {
            titleBar.ButtonForegroundColor = Windows.UI.Color.FromArgb(255, 230, 232, 238);
            titleBar.ButtonInactiveForegroundColor = Windows.UI.Color.FromArgb(255, 138, 147, 166);
            titleBar.ButtonHoverForegroundColor = Colors.White;
            titleBar.ButtonHoverBackgroundColor = Windows.UI.Color.FromArgb(28, 255, 255, 255);
            titleBar.ButtonPressedForegroundColor = Colors.White;
            titleBar.ButtonPressedBackgroundColor = Windows.UI.Color.FromArgb(46, 255, 255, 255);
        }
        else
        {
            titleBar.ButtonForegroundColor = Windows.UI.Color.FromArgb(255, 31, 41, 55);
            titleBar.ButtonInactiveForegroundColor = Windows.UI.Color.FromArgb(255, 95, 108, 130);
            titleBar.ButtonHoverForegroundColor = Windows.UI.Color.FromArgb(255, 17, 24, 39);
            titleBar.ButtonHoverBackgroundColor = Windows.UI.Color.FromArgb(18, 0, 0, 0);
            titleBar.ButtonPressedForegroundColor = Windows.UI.Color.FromArgb(255, 17, 24, 39);
            titleBar.ButtonPressedBackgroundColor = Windows.UI.Color.FromArgb(32, 0, 0, 0);
        }
    }
}
