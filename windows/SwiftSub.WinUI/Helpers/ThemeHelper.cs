using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace SwiftSub.WinUI.Helpers;

/// <summary>
/// Helpers for resolving theme-aware resources dynamically in code-behind,
/// theming <see cref="ContentDialog"/> instances, and preventing radio-style
/// <see cref="ToggleButton"/> tabs from visually unchecking on repeat click.
/// </summary>
public static class ThemeHelper
{
    public static Brush? GetBrush(FrameworkElement? scope, string resourceKey)
    {
        var effectiveTheme = ResolveEffectiveTheme(scope);
        var themeKey = effectiveTheme == ElementTheme.Dark ? "Dark" : "Light";

        if (TryGetFromThemeDictionary(Application.Current.Resources, themeKey, resourceKey) is Brush themed)
        {
            return themed;
        }

        if (scope is not null && scope.Resources.TryGetValue(resourceKey, out var local) && local is Brush localBrush)
        {
            return localBrush;
        }

        return Application.Current.Resources.TryGetValue(resourceKey, out var fallback) && fallback is Brush fb
            ? fb
            : null;
    }

    public static T PrepareDialog<T>(T dialog, FrameworkElement host) where T : ContentDialog
    {
        ArgumentNullException.ThrowIfNull(dialog);
        ArgumentNullException.ThrowIfNull(host);

        dialog.XamlRoot = host.XamlRoot;
        dialog.RequestedTheme = ResolveEffectiveTheme(host);
        return dialog;
    }

    public static ElementTheme ResolveEffectiveTheme(FrameworkElement? scope)
    {
        if (scope is not null)
        {
            if (scope.RequestedTheme is ElementTheme.Dark or ElementTheme.Light)
            {
                return scope.RequestedTheme;
            }

            if (scope.IsLoaded)
            {
                return scope.ActualTheme;
            }
        }

        if (App.Current?.MainWindow?.RootElement is { } root)
        {
            return root.ActualTheme;
        }

        return scope?.ActualTheme ?? ElementTheme.Light;
    }

    public static void KeepChecked(object sender)
    {
        if (sender is ToggleButton toggle && toggle.IsChecked != true)
        {
            toggle.IsChecked = true;
        }
    }

    private static object? TryGetFromThemeDictionary(ResourceDictionary dict, string themeKey, string resourceKey)
    {
        if (dict.ThemeDictionaries.TryGetValue(themeKey, out var tdObj)
            && tdObj is ResourceDictionary td
            && td.TryGetValue(resourceKey, out var value))
        {
            return value;
        }

        foreach (var merged in dict.MergedDictionaries)
        {
            var found = TryGetFromThemeDictionary(merged, themeKey, resourceKey);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }
}
