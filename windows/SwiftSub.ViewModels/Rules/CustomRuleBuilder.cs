using System.Net;
using System.Net.Sockets;

namespace SwiftSub.ViewModels.Rules;

public enum CustomRuleInputMode
{
    Guided = 0,
    Raw = 1,
}

public sealed record RuleMatchTypeOption(
    string Kind,
    string DisplayLabel,
    string Placeholder,
    string Hint,
    bool SupportsNoResolve = false,
    bool DefaultNoResolve = false);

/// <summary>
/// Pure helper for building and normalizing single or multi-line Clash/Mihomo custom rules
/// in both guided match-type mode and full manual (raw) mode.
/// </summary>
public static class CustomRuleBuilder
{
    public static readonly IReadOnlyList<RuleMatchTypeOption> MatchTypes =
    [
        new(
            Kind: "DOMAIN-SUFFIX",
            DisplayLabel: "域名后缀 (DOMAIN-SUFFIX)",
            Placeholder: "每行输入或粘贴一个域名后缀，例如：\nopenai.com\nchatgpt.com\nanthropic.com",
            Hint: "匹配该域名及其全部子域名（每行一项，可直接批量粘贴）。"),
        new(
            Kind: "DOMAIN",
            DisplayLabel: "完整域名 (DOMAIN)",
            Placeholder: "每行输入或粘贴一个完整域名，例如：\napi.openai.com\nchat.openai.com",
            Hint: "仅精确匹配该域名本身，不含子域名（每行一项，可批量粘贴）。"),
        new(
            Kind: "DOMAIN-KEYWORD",
            DisplayLabel: "域名关键词 (DOMAIN-KEYWORD)",
            Placeholder: "每行输入或粘贴一个关键词，例如：\nopenai\ngoogle",
            Hint: "域名中包含该关键词即命中（每行一项，可批量粘贴）。"),
        new(
            Kind: "DOMAIN-WILDCARD",
            DisplayLabel: "域名通配符 (DOMAIN-WILDCARD)",
            Placeholder: "每行输入一个通配符表达式，例如：\n*.openai.com\n+.anthropic.com",
            Hint: "支持 * / ? / + 通配符匹配域名（每行一项）。"),
        new(
            Kind: "DOMAIN-REGEX",
            DisplayLabel: "域名正则 (DOMAIN-REGEX)",
            Placeholder: "每行输入一个正则表达式，例如：\n^api\\..*\\.openai\\.com$",
            Hint: "使用正则表达式匹配域名（每行一项）。"),
        new(
            Kind: "IP-CIDR",
            DisplayLabel: "IPv4 网段 / IP (IP-CIDR)",
            Placeholder: "每行输入 IPv4 网段或单个 IP，例如：\n192.168.1.0/24\n1.1.1.1",
            Hint: "输入单个 IPv4 地址时会自动补全 /32，建议勾选 no-resolve 跳过 DNS 解析。",
            SupportsNoResolve: true,
            DefaultNoResolve: true),
        new(
            Kind: "IP-CIDR6",
            DisplayLabel: "IPv6 网段 / IP (IP-CIDR6)",
            Placeholder: "每行输入 IPv6 网段或单个 IP，例如：\n2001:db8::/32\n2606:4700:4700::1111",
            Hint: "输入单个 IPv6 地址时会自动补全 /128，建议勾选 no-resolve。",
            SupportsNoResolve: true,
            DefaultNoResolve: true),
        new(
            Kind: "SRC-IP-CIDR",
            DisplayLabel: "源 IP 网段 (SRC-IP-CIDR)",
            Placeholder: "每行输入来源局域网 IP 或网段，例如：\n192.168.1.100\n192.168.10.0/24",
            Hint: "按客户端源 IP 匹配（单个 IP 会自动补全 /32 或 /128）。"),
        new(
            Kind: "GEOIP",
            DisplayLabel: "IP 归属国家/地区 (GEOIP)",
            Placeholder: "每行输入一个国家/地区代码，例如：\nCN\nUS\nJP",
            Hint: "按目标 IP 所属国家或地区代码匹配，建议勾选 no-resolve。",
            SupportsNoResolve: true,
            DefaultNoResolve: true),
        new(
            Kind: "GEOSITE",
            DisplayLabel: "Geosite 分类 (GEOSITE)",
            Placeholder: "每行输入一个 Geosite 名称，例如：\nopenai\ncn\nnetflix",
            Hint: "按 GeoSite 域名分类标签匹配（每行一项）。"),
        new(
            Kind: "DST-PORT",
            DisplayLabel: "目标端口 (DST-PORT)",
            Placeholder: "每行输入端口或范围，例如：\n443\n8000-8080\n80/443",
            Hint: "支持单个端口、范围 (8000-8080) 或斜杠分隔多端口 (80/443)。"),
        new(
            Kind: "SRC-PORT",
            DisplayLabel: "源端口 (SRC-PORT)",
            Placeholder: "每行输入源端口或范围，例如：\n7890\n50000-60000",
            Hint: "按客户端来源端口匹配（每行一项）。"),
        new(
            Kind: "PROCESS-NAME",
            DisplayLabel: "进程名称 (PROCESS-NAME)",
            Placeholder: "每行输入进程名，例如：\nchrome.exe\ncurl.exe",
            Hint: "按发起连接的进程名精确匹配（Windows 含 .exe 后缀）。"),
        new(
            Kind: "PROCESS-PATH",
            DisplayLabel: "进程路径 (PROCESS-PATH)",
            Placeholder: "每行输入完整进程路径，例如：\nC:\\Program Files\\App\\app.exe",
            Hint: "按进程完整可执行文件路径精确匹配（每行一项）。"),
        new(
            Kind: "PROCESS-NAME-WILDCARD",
            DisplayLabel: "进程名通配符 (PROCESS-NAME-WILDCARD)",
            Placeholder: "每行输入通配符，例如：\n*discord*\n*steam*",
            Hint: "使用通配符匹配进程名（每行一项）。"),
        new(
            Kind: "PROCESS-PATH-WILDCARD",
            DisplayLabel: "进程路径通配符 (PROCESS-PATH-WILDCARD)",
            Placeholder: "每行输入路径通配符，例如：\n*\\Steam\\*\n*\\Games\\*.exe",
            Hint: "使用通配符匹配进程完整路径（每行一项）。"),
        new(
            Kind: "PROCESS-NAME-REGEX",
            DisplayLabel: "进程名正则 (PROCESS-NAME-REGEX)",
            Placeholder: "每行输入正则表达式，例如：\n^code.*\\.exe$",
            Hint: "使用正则表达式匹配进程名（每行一项）。"),
        new(
            Kind: "NETWORK",
            DisplayLabel: "传输协议 (NETWORK)",
            Placeholder: "输入 TCP 或 UDP",
            Hint: "匹配 TCP 或 UDP 流量。"),
        new(
            Kind: "IP-ASN",
            DisplayLabel: "IP ASN 编号 (IP-ASN)",
            Placeholder: "每行输入一个 ASN 数字，例如：\n13335\n15169",
            Hint: "按目标 IP 所属自治系统编号 (ASN) 匹配。",
            SupportsNoResolve: true,
            DefaultNoResolve: true),
        new(
            Kind: "RULE-SET",
            DisplayLabel: "规则集引用 (RULE-SET)",
            Placeholder: "每行输入一个已定义的规则集名称",
            Hint: "引用已配置的 rule-providers 名称。",
            SupportsNoResolve: true,
            DefaultNoResolve: false),
    ];

    private static readonly HashSet<string> KnownRuleKinds = new(StringComparer.OrdinalIgnoreCase)
    {
        "DOMAIN",
        "DOMAIN-SUFFIX",
        "DOMAIN-KEYWORD",
        "DOMAIN-WILDCARD",
        "DOMAIN-REGEX",
        "IP-CIDR",
        "IP-CIDR6",
        "SRC-IP-CIDR",
        "IP-SUFFIX",
        "SRC-IP-SUFFIX",
        "IP-ASN",
        "SRC-IP-ASN",
        "GEOIP",
        "SRC-GEOIP",
        "GEOSITE",
        "DST-PORT",
        "SRC-PORT",
        "IN-PORT",
        "IN-TYPE",
        "IN-USER",
        "IN-NAME",
        "NETWORK",
        "UID",
        "DSCP",
        "PROCESS-NAME",
        "PROCESS-PATH",
        "PROCESS-NAME-WILDCARD",
        "PROCESS-PATH-WILDCARD",
        "PROCESS-NAME-REGEX",
        "PROCESS-PATH-REGEX",
        "REMATCH-NAME",
        "RULE-SET",
        "AND",
        "OR",
        "NOT",
        "SUB-RULE",
        "MATCH",
        "FINAL",
    };

    private static readonly HashSet<string> RegexRuleKinds = new(StringComparer.OrdinalIgnoreCase)
    {
        "DOMAIN-REGEX",
        "PROCESS-NAME-REGEX",
        "PROCESS-PATH-REGEX",
    };

    private static readonly HashSet<string> LogicalRuleKinds = new(StringComparer.OrdinalIgnoreCase)
    {
        "AND",
        "OR",
        "NOT",
        "SUB-RULE",
    };

    public static RuleMatchTypeOption FindOption(string? kind)
    {
        if (!string.IsNullOrWhiteSpace(kind))
        {
            foreach (var opt in MatchTypes)
            {
                if (string.Equals(opt.Kind, kind, StringComparison.OrdinalIgnoreCase))
                {
                    return opt;
                }
            }
        }

        return MatchTypes[0];
    }

    /// <summary>
    /// Normalizes a single pasted line: trims, skips blanks/comments, strips optional YAML `- ` prefix and outer quotes.
    /// </summary>
    public static string? NormalizeLine(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var text = raw.Trim();
        if (text.StartsWith('#') || text.StartsWith("//", StringComparison.Ordinal))
        {
            return null;
        }

        if (text.StartsWith("- ", StringComparison.Ordinal) || text.StartsWith("-\t", StringComparison.Ordinal))
        {
            text = text[2..].Trim();
        }

        if (text.Length >= 2
            && ((text[0] == '\'' && text[^1] == '\'') || (text[0] == '"' && text[^1] == '"')))
        {
            text = text[1..^1].Trim();
        }

        if (string.IsNullOrWhiteSpace(text) || text.StartsWith('#') || text.StartsWith("//", StringComparison.Ordinal))
        {
            return null;
        }

        return text;
    }

    /// <summary>
    /// Returns true if a normalized line already starts with a recognized Clash/Mihomo rule kind.
    /// </summary>
    public static bool IsFullRuleLine(string cleaned)
    {
        if (string.IsNullOrWhiteSpace(cleaned))
        {
            return false;
        }

        if (string.Equals(cleaned, "MATCH", StringComparison.OrdinalIgnoreCase)
            || string.Equals(cleaned, "FINAL", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var comma = cleaned.IndexOf(',');
        if (comma <= 0)
        {
            return false;
        }

        var head = cleaned[..comma].Trim();
        return KnownRuleKinds.Contains(head);
    }

    /// <summary>
    /// Builds Clash/Mihomo rule lines from guided match-type input (one value per line; also accepts pasted full rules).
    /// </summary>
    public static IReadOnlyList<string> BuildGuidedRules(
        string matchKind,
        string rawValues,
        string targetGroup,
        bool noResolve,
        bool includeTarget,
        IReadOnlyCollection<string>? knownTargets = null)
    {
        if (string.IsNullOrWhiteSpace(rawValues))
        {
            return [];
        }

        var option = FindOption(matchKind);
        var results = new List<string>();
        var target = targetGroup.Trim();

        foreach (var rawLine in rawValues.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n'))
        {
            var cleaned = NormalizeLine(rawLine);
            if (cleaned is null)
            {
                continue;
            }

            if (IsFullRuleLine(cleaned))
            {
                results.Add(includeTarget ? EnsureTarget(cleaned, target, knownTargets) : cleaned);
                continue;
            }

            var value = NormalizeGuidedValue(option.Kind, cleaned);
            var line = includeTarget && !string.IsNullOrEmpty(target)
                ? $"{option.Kind},{value},{target}"
                : $"{option.Kind},{value}";

            if (noResolve && option.SupportsNoResolve)
            {
                line += ",no-resolve";
            }

            results.Add(line);
        }

        return results;
    }

    /// <summary>
    /// Extracts normalized rule lines from raw manual input (multi-line paste supported).
    /// </summary>
    public static IReadOnlyList<string> BuildRawRules(
        string rawText,
        string targetGroup,
        bool ensureTarget,
        IReadOnlyCollection<string>? knownTargets = null)
    {
        if (string.IsNullOrWhiteSpace(rawText))
        {
            return [];
        }

        var results = new List<string>();
        var target = targetGroup.Trim();

        foreach (var rawLine in rawText.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n'))
        {
            var cleaned = NormalizeLine(rawLine);
            if (cleaned is null)
            {
                continue;
            }

            results.Add(ensureTarget ? EnsureTarget(cleaned, target, knownTargets) : cleaned);
        }

        return results;
    }

    /// <summary>
    /// Ensures a Clash rule line includes an outbound target, inserting <paramref name="targetGroup"/>
    /// before trailing options (`src`, `no-resolve`) when omitted.
    /// </summary>
    public static string EnsureTarget(
        string cleanedLine,
        string targetGroup,
        IReadOnlyCollection<string>? knownTargets = null)
    {
        if (string.IsNullOrWhiteSpace(cleanedLine) || string.IsNullOrWhiteSpace(targetGroup))
        {
            return cleanedLine;
        }

        if (string.Equals(cleanedLine, "MATCH", StringComparison.OrdinalIgnoreCase)
            || string.Equals(cleanedLine, "FINAL", StringComparison.OrdinalIgnoreCase))
        {
            return $"MATCH,{targetGroup}";
        }

        var firstComma = cleanedLine.IndexOf(',');
        if (firstComma <= 0)
        {
            return cleanedLine;
        }

        var kind = cleanedLine[..firstComma].Trim().ToUpperInvariant();
        if (kind is "MATCH" or "FINAL")
        {
            var rest = cleanedLine[(firstComma + 1)..].Trim();
            return string.IsNullOrEmpty(rest) ? $"MATCH,{targetGroup}" : cleanedLine;
        }

        if (RegexRuleKinds.Contains(kind))
        {
            var body = cleanedLine[(firstComma + 1)..];
            var lastComma = body.LastIndexOf(',');
            if (lastComma < 0)
            {
                return $"{cleanedLine},{targetGroup}";
            }

            var tail = body[(lastComma + 1)..].Trim();
            if (IsRuleOption(tail) || (knownTargets is not null && !knownTargets.Contains(tail, StringComparer.Ordinal)))
            {
                return $"{cleanedLine},{targetGroup}";
            }

            return cleanedLine;
        }

        var parts = LogicalRuleKinds.Contains(kind)
            ? SplitTopLevelCommas(cleanedLine)
            : [.. cleanedLine.Split(',').Select(p => p.Trim())];

        if (parts.Count == 2)
        {
            return $"{parts[0]},{parts[1]},{targetGroup}";
        }

        if (parts.Count >= 3 && IsRuleOption(parts[2]))
        {
            var reassembled = new List<string>(parts.Count + 1)
            {
                parts[0],
                parts[1],
                targetGroup,
            };
            for (int i = 2; i < parts.Count; i++)
            {
                reassembled.Add(parts[i]);
            }

            return string.Join(',', reassembled);
        }

        return cleanedLine;
    }

    public static string FormatPreviewSummary(
        IReadOnlyList<string> previewRules,
        CustomRuleInputMode mode,
        RuleMatchTypeOption guidedOption)
    {
        ArgumentNullException.ThrowIfNull(previewRules);
        ArgumentNullException.ThrowIfNull(guidedOption);

        if (previewRules.Count == 0)
        {
            return mode == CustomRuleInputMode.Guided
                ? guidedOption.Hint
                : "支持每行粘贴一条完整规则，省略目标策略组时将自动绑定当前策略组；自动忽略空行、# 注释与 YAML 前缀 \"- \"。";
        }

        return previewRules.Count == 1
            ? $"将添加：{previewRules[0]}"
            : $"将批量添加 {previewRules.Count} 条 · 首条：{previewRules[0]}";
    }

    private static string NormalizeGuidedValue(string kind, string cleaned)
    {
        if (kind is "IP-CIDR" or "IP-CIDR6" or "SRC-IP-CIDR"
            && !cleaned.Contains('/', StringComparison.Ordinal)
            && IPAddress.TryParse(cleaned, out var ip))
        {
            return ip.AddressFamily == AddressFamily.InterNetworkV6
                ? $"{cleaned}/128"
                : $"{cleaned}/32";
        }

        return cleaned;
    }

    private static bool IsRuleOption(string token) =>
        string.Equals(token, "no-resolve", StringComparison.OrdinalIgnoreCase)
        || string.Equals(token, "src", StringComparison.OrdinalIgnoreCase);

    private static List<string> SplitTopLevelCommas(string line)
    {
        var result = new List<string>();
        var depth = 0;
        var start = 0;
        for (int i = 0; i < line.Length; i++)
        {
            switch (line[i])
            {
                case '(':
                    depth++;
                    break;
                case ')':
                    if (depth > 0)
                    {
                        depth--;
                    }

                    break;
                case ',' when depth == 0:
                    result.Add(line[start..i].Trim());
                    start = i + 1;
                    break;
            }
        }

        result.Add(line[start..].Trim());
        return result;
    }
}
