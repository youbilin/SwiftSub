using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace SwiftSub.WinUI.Helpers;

/// <summary>
/// Centralized WinUI 3 UI helpers: theme-aware brush lookup, re-entrancy-safe
/// <see cref="ContentDialog"/> presentation, radio-style <see cref="ToggleButton"/> locking,
/// <see cref="InfoBar"/> visibility synchronization, ComboBox tag selection, debounce timers,
/// safe shell launch helpers, and drag-reorder math.
/// </summary>
public static class ThemeHelper
{
    private static bool _isDialogShowing;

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

    /// <summary>
    /// Safely presents a <see cref="ContentDialog"/> with re-entrancy and COMException protection
    /// so rapid double-clicks or racing window closures can never crash WinUI 3.
    /// </summary>
    public static async Task<ContentDialogResult> ShowDialogAsync(ContentDialog dialog, FrameworkElement host)
    {
        ArgumentNullException.ThrowIfNull(dialog);
        ArgumentNullException.ThrowIfNull(host);

        if (_isDialogShowing || host.XamlRoot is null)
        {
            return ContentDialogResult.None;
        }

        if (VisualTreeHelper.GetOpenPopupsForXamlRoot(host.XamlRoot).Any(p => p.Child is ContentDialog))
        {
            return ContentDialogResult.None;
        }

        _isDialogShowing = true;
        try
        {
            PrepareDialog(dialog, host);
            return await dialog.ShowAsync();
        }
        catch (COMException)
        {
            return ContentDialogResult.None;
        }
        finally
        {
            _isDialogShowing = false;
        }
    }

    /// <summary>
    /// Schedules a single-shot UI-thread debounce callback, lazily creating and restarting
    /// <paramref name="timer"/> so rapid input events coalesce cleanly without boilerplate.
    /// </summary>
    public static void Debounce(
        DispatcherQueue? queue,
        ref DispatcherQueueTimer? timer,
        int delayMs,
        Action callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        if (queue is null)
        {
            callback();
            return;
        }

        if (timer is null)
        {
            timer = queue.CreateTimer();
            timer.Interval = TimeSpan.FromMilliseconds(delayMs);
            timer.IsRepeating = false;
            timer.Tick += (_, _) => callback();
        }

        timer.Stop();
        timer.Start();
    }

    public static void SetInfoBar(InfoBar bar, string? message)
    {
        ArgumentNullException.ThrowIfNull(bar);
        var open = !string.IsNullOrWhiteSpace(message);
        bar.Message = message ?? string.Empty;
        bar.IsOpen = open;
        bar.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
    }

    public static void SelectComboByTag(ComboBox combo, string? tag, bool fallbackToFirst = false)
    {
        ArgumentNullException.ThrowIfNull(combo);
        if (!string.IsNullOrEmpty(tag))
        {
            foreach (var item in combo.Items)
            {
                if (item is ComboBoxItem cbi && string.Equals(cbi.Tag as string, tag, StringComparison.OrdinalIgnoreCase))
                {
                    combo.SelectedItem = cbi;
                    return;
                }
            }
        }

        if (fallbackToFirst && combo.Items.Count > 0)
        {
            combo.SelectedIndex = 0;
        }
    }

    /// <summary>
    /// Opens an HTTP/HTTPS URL in the user's default browser without risking unhandled Win32 exceptions.
    /// </summary>
    public static bool TryLaunchExternalUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)
            || !Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return false;
        }

        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            return false;
        }
    }

    /// <summary>
    /// Opens an existing local directory in Windows Explorer safely.
    /// </summary>
    public static bool TryOpenDirectory(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            return false;
        }

        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", path) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            return false;
        }
    }

    /// <summary>
    /// Computes the neighbor target item matching Rust engine's reorder semantics
    /// after WinUI's ListView has moved an item from <paramref name="oldIndex"/> to <paramref name="newIndex"/>.
    /// </summary>
    public static T? ResolveReorderTarget<T>(IReadOnlyList<T> items, int oldIndex, int newIndex)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(items);
        if (newIndex < 0 || newIndex == oldIndex || items.Count < 2)
        {
            return null;
        }

        if (newIndex < oldIndex)
        {
            return newIndex + 1 < items.Count ? items[newIndex + 1] : null;
        }

        return newIndex - 1 >= 0 ? items[newIndex - 1] : null;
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
