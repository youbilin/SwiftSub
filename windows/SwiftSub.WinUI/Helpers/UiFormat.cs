using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SwiftSub.Native.Models;
using SwiftSub.ViewModels;
using SwiftSub.ViewModels.Configs;
using SwiftSub.ViewModels.Generator;

namespace SwiftSub.WinUI.Helpers;

/// <summary>
/// Zero-reflection static formatting helpers used directly from WinUI 3 <c>{x:Bind}</c> expressions.
/// </summary>
public static class UiFormat
{
    public static Visibility Visible(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
    public static Visibility Collapsed(bool value) => value ? Visibility.Collapsed : Visibility.Visible;
    public static Visibility VisibleIfNotEmpty(string? value) =>
        string.IsNullOrWhiteSpace(value) ? Visibility.Collapsed : Visibility.Visible;
    public static bool HasText(string? value) => !string.IsNullOrWhiteSpace(value);

    public static bool Not(bool value) => !value;

    public static double EnabledOpacity(bool enabled) => enabled ? 1.0 : 0.55;

    public static string SavedRuleToggleLabel(bool enabled) => enabled ? "停用" : "启用";

    public static string FormatFilterGroupSummary(
        IReadOnlyList<string>? regions,
        IReadOnlyList<string>? sources,
        IReadOnlyList<string>? includeKeywords,
        IReadOnlyList<string>? excludeKeywords)
    {
        var parts = new List<string>(4);
        if (regions is { Count: > 0 })
        {
            parts.Add($"地区: {string.Join("/", regions)}");
        }

        if (sources is { Count: > 0 })
        {
            parts.Add($"来源: {string.Join(", ", sources)}");
        }

        if (includeKeywords is { Count: > 0 })
        {
            parts.Add($"包含: {string.Join(", ", includeKeywords)}");
        }

        if (excludeKeywords is { Count: > 0 })
        {
            parts.Add($"排除: {string.Join(", ", excludeKeywords)}");
        }

        return parts.Count > 0 ? string.Join(" · ", parts) : "匹配全部启用节点";
    }

    public static string SavedGroupKindLabel(string? kind) => (kind ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        "select" => "手动选择",
        "url-test" => "自动测速",
        "fallback" => "故障转移",
        "load-balance" => "负载均衡",
        "relay" => "链式转发",
        "" => "手动选择",
        var other => other,
    };

    public static InfoBarSeverity ToInfoBarSeverity(ToastSeverity severity) => severity switch
    {
        ToastSeverity.Success => InfoBarSeverity.Success,
        ToastSeverity.Warning => InfoBarSeverity.Warning,
        ToastSeverity.Error => InfoBarSeverity.Error,
        _ => InfoBarSeverity.Informational,
    };

    public static string ThemeTooltip(ThemeMode mode) => mode switch
    {
        ThemeMode.Light => "外观：浅色（点击切换）",
        ThemeMode.Dark => "外观：深色（点击切换）",
        _ => "外观：跟随系统（点击切换）",
    };

    public static string ThemeGlyph(ThemeMode mode) => mode switch
    {
        ThemeMode.Light => "\uE706", // Brightness / Sun
        ThemeMode.Dark => "\uE708",  // QuietHours / Moon
        _ => "\uE793",               // System / Half-circle contrast
    };

    public static string ServerStatusText(bool running, ushort port) =>
        running ? $"本地订阅 :{port}" : "本地服务未启动";

    public static string ExpandChevronGlyph(bool expanded) =>
        expanded ? "\uE70D" : "\uE76C"; // ChevronDown : ChevronRight

    public static string GroupKindLabel(GroupKind kind) => kind switch
    {
        GroupKind.Select => "\u624B\u52A8\u9009\u62E9",
        GroupKind.UrlTest => "\u81EA\u52A8\u6D4B\u901F",
        GroupKind.Fallback => "\u6545\u969C\u8F6C\u79FB",
        GroupKind.LoadBalance => "\u8D1F\u8F7D\u5747\u8861",
        GroupKind.Relay => "\u94FE\u5F0F\u8F6C\u53D1",
        _ => "\u624B\u52A8\u9009\u62E9",
    };

    public static string UndoTooltip(string? label) =>
        string.IsNullOrWhiteSpace(label) ? "撤销 (Ctrl+Z)" : $"撤销：{label} (Ctrl+Z)";

    public static bool IsTab(ShellTab current, ShellTab target) => current == target;
    public static bool IsRoutingTab(RoutingSectionTab current, RoutingSectionTab target) => current == target;
    public static bool IsGroupTab(GroupDetailTab current, GroupDetailTab target) => current == target;
    public static Visibility VisibleIfRoutingTab(RoutingSectionTab current, RoutingSectionTab target) =>
        current == target ? Visibility.Visible : Visibility.Collapsed;
    public static Visibility VisibleIfGroupTab(GroupDetailTab current, GroupDetailTab target) =>
        current == target ? Visibility.Visible : Visibility.Collapsed;
    public static bool IsSavedTab(SavedEditorTab current, SavedEditorTab target) => current == target;
    public static Visibility VisibleIfSavedTab(SavedEditorTab current, SavedEditorTab target) =>
        current == target ? Visibility.Visible : Visibility.Collapsed;
    public static string ConfigKindLabel(bool isGenerated) => isGenerated ? "生成配置" : "YAML 配置";
    public static InfoBarSeverity MihomoSeverity(bool ok) => ok ? InfoBarSeverity.Success : InfoBarSeverity.Error;
    public static bool IsTheme(ThemeMode current, ThemeMode target) => current == target;
    public static bool IsProxyMode(FetchProxyMode current, FetchProxyMode target) => current == target;

    public static string FormatBytes(ulong bytes)
    {
        const double Kb = 1024.0;
        const double Mb = Kb * 1024.0;
        const double Gb = Mb * 1024.0;
        const double Tb = Gb * 1024.0;

        if (bytes >= Tb) return $"{bytes / Tb:F2} TB";
        if (bytes >= Gb) return $"{bytes / Gb:F2} GB";
        if (bytes >= Mb) return $"{bytes / Mb:F1} MB";
        if (bytes >= Kb) return $"{bytes / Kb:F0} KB";
        return $"{bytes} B";
    }

    public static string FormatTimestamp(long? unixSeconds)
    {
        if (unixSeconds is null || unixSeconds <= 0)
        {
            return "—";
        }

        return DateTimeOffset.FromUnixTimeSeconds(unixSeconds.Value)
            .ToLocalTime()
            .ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);
    }
}
