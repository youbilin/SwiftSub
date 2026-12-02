using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SwiftSub.Native;
using SwiftSub.Native.Models;

namespace SwiftSub.ViewModels.Settings;

/// <summary>
/// ViewModel for「设置 → 基础与 DNS」, supporting lossless Form ↔ YAML dual-mode DNS editing,
/// all 8 flags / 3 scalar fields / 6 lists / 4 YAML maps, mixed-port / allow-lan, and global speedtest defaults.
/// </summary>
public sealed partial class BasicDnsSettingsViewModel : ObservableObject
{
    private readonly IEngineClient _engine;
    private readonly MainShellViewModel _shell;
    private string _baselineYaml = string.Empty;

    [ObservableProperty]
    public partial bool IsYamlMode { get; set; }

    [ObservableProperty]
    public partial string MixedPortText { get; set; } = "7890";

    [ObservableProperty]
    public partial bool AllowLan { get; set; }

    // Global speedtest defaults
    [ObservableProperty]
    public partial string TestUrl { get; set; } = "https://www.gstatic.com/generate_204";

    [ObservableProperty]
    public partial string TestIntervalText { get; set; } = "300";

    [ObservableProperty]
    public partial string TestToleranceText { get; set; } = "50";

    // Core DNS form fields
    [ObservableProperty]
    public partial bool DnsEnable { get; set; } = true;

    [ObservableProperty]
    public partial string EnhancedMode { get; set; } = "fake-ip";

    [ObservableProperty]
    public partial string FakeIpFilterMode { get; set; } = "blacklist";

    [ObservableProperty]
    public partial string NameserverText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string DefaultNameserverText { get; set; } = string.Empty;

    // Advanced DNS 7 flags
    [ObservableProperty]
    public partial bool FlagIpv6 { get; set; }

    [ObservableProperty]
    public partial bool FlagPreferH3 { get; set; }

    [ObservableProperty]
    public partial bool FlagRespectRules { get; set; }

    [ObservableProperty]
    public partial bool FlagUseHosts { get; set; }

    [ObservableProperty]
    public partial bool FlagUseSystemHosts { get; set; }

    [ObservableProperty]
    public partial bool FlagDirectFollowPolicy { get; set; }

    [ObservableProperty]
    public partial bool FlagFallbackLazyQuery { get; set; }

    // Advanced DNS 3 scalar fields
    [ObservableProperty]
    public partial string FieldListen { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string FieldFakeIpRange { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string FieldFakeIpRange6 { get; set; } = string.Empty;

    // Advanced DNS 4 extra lists
    [ObservableProperty]
    public partial string ListProxyServerNameserver { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ListDirectNameserver { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ListFallback { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ListFakeIpFilter { get; set; } = string.Empty;

    // Advanced DNS 4 YAML maps
    [ObservableProperty]
    public partial string MapNameserverPolicy { get; set; } = "{}\n";

    [ObservableProperty]
    public partial string MapProxyServerNameserverPolicy { get; set; } = "{}\n";

    [ObservableProperty]
    public partial string MapFallbackFilter { get; set; } = "{}\n";

    [ObservableProperty]
    public partial string MapHosts { get; set; } = "{}\n";

    // Full YAML mode text
    [ObservableProperty]
    public partial string DnsYamlText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? ErrorMessage { get; set; }

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    public BasicDnsSettingsViewModel(IEngineClient engine, MainShellViewModel shell)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _shell = shell ?? throw new ArgumentNullException(nameof(shell));
    }

    public void Load()
    {
        if (!_engine.IsStarted)
        {
            return;
        }

        try
        {
            ErrorMessage = null;
            var defaults = _engine.GetGenerationDefaults();
            ApplyDefaults(defaults);
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    public bool SwitchMode(bool yamlMode)
    {
        if (IsYamlMode == yamlMode || !_engine.IsStarted)
        {
            return true;
        }

        try
        {
            ErrorMessage = null;
            if (yamlMode)
            {
                var form = BuildDnsForm();
                DnsYamlText = _engine.ConvertDnsFormToYaml(form);
                IsYamlMode = true;
            }
            else
            {
                var form = _engine.ConvertDnsYamlToForm(DnsYamlText);
                ApplyDnsForm(form);
                IsYamlMode = false;
            }

            return true;
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
            return false;
        }
    }

    [RelayCommand]
    public void Save()
    {
        if (!_engine.IsStarted)
        {
            return;
        }

        if (!ushort.TryParse(MixedPortText.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var mixedPort) || mixedPort == 0)
        {
            ErrorMessage = "混合端口必须是 1–65535 之间的整数。";
            return;
        }

        if (!uint.TryParse(TestIntervalText.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var interval) || interval == 0)
        {
            ErrorMessage = "测速间隔必须是大于 0 的整数（秒）。";
            return;
        }

        if (!uint.TryParse(TestToleranceText.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var tolerance))
        {
            ErrorMessage = "测速容差必须是非负整数（毫秒）。";
            return;
        }

        try
        {
            ErrorMessage = null;
            var input = new SaveGenerationDefaultsInput(
                MixedPort: mixedPort,
                AllowLan: AllowLan,
                TestUrl: TestUrl.Trim(),
                TestInterval: interval,
                TestTolerance: tolerance,
                DnsYaml: IsYamlMode ? DnsYamlText : null,
                DnsForm: IsYamlMode ? null : BuildDnsForm());

            var updated = _engine.SaveGenerationDefaults(input);
            ApplyDefaults(updated);
            _shell.ShowToast(ToastSeverity.Success, "已保存基础、DNS 与全局测速设置");
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
            _shell.ShowToast(ToastSeverity.Error, ex.Message);
        }
    }

    public DnsForm BuildDnsForm() => new(
        Flags: new Dictionary<string, bool>
        {
            ["enable"] = DnsEnable,
            ["ipv6"] = FlagIpv6,
            ["prefer-h3"] = FlagPreferH3,
            ["respect-rules"] = FlagRespectRules,
            ["use-hosts"] = FlagUseHosts,
            ["use-system-hosts"] = FlagUseSystemHosts,
            ["direct-nameserver-follow-policy"] = FlagDirectFollowPolicy,
            ["fallback-lazy-query"] = FlagFallbackLazyQuery,
        },
        Fields: new Dictionary<string, string>
        {
            ["listen"] = FieldListen,
            ["fake-ip-range"] = FieldFakeIpRange,
            ["fake-ip-range6"] = FieldFakeIpRange6,
        },
        Lists: new Dictionary<string, string>
        {
            ["nameserver"] = NameserverText,
            ["default-nameserver"] = DefaultNameserverText,
            ["proxy-server-nameserver"] = ListProxyServerNameserver,
            ["direct-nameserver"] = ListDirectNameserver,
            ["fallback"] = ListFallback,
            ["fake-ip-filter"] = ListFakeIpFilter,
        },
        Maps: new Dictionary<string, string>
        {
            ["nameserver-policy"] = MapNameserverPolicy,
            ["proxy-server-nameserver-policy"] = MapProxyServerNameserverPolicy,
            ["fallback-filter"] = MapFallbackFilter,
            ["hosts"] = MapHosts,
        },
        EnhancedMode: EnhancedMode,
        FakeIpFilterMode: FakeIpFilterMode,
        BaselineYaml: _baselineYaml);

    private void ApplyDefaults(GenerationDefaults d)
    {
        MixedPortText = d.MixedPort.ToString(CultureInfo.InvariantCulture);
        AllowLan = d.AllowLan;
        TestUrl = d.TestUrl;
        TestIntervalText = d.TestInterval.ToString(CultureInfo.InvariantCulture);
        TestToleranceText = d.TestTolerance.ToString(CultureInfo.InvariantCulture);
        DnsYamlText = d.DnsYaml;
        ApplyDnsForm(d.DnsForm);
    }

    private void ApplyDnsForm(DnsForm f)
    {
        _baselineYaml = f.BaselineYaml;
        EnhancedMode = string.IsNullOrWhiteSpace(f.EnhancedMode) ? "fake-ip" : f.EnhancedMode;
        FakeIpFilterMode = string.IsNullOrWhiteSpace(f.FakeIpFilterMode) ? "blacklist" : f.FakeIpFilterMode;

        DnsEnable = GetFlag(f.Flags, "enable");
        FlagIpv6 = GetFlag(f.Flags, "ipv6");
        FlagPreferH3 = GetFlag(f.Flags, "prefer-h3");
        FlagRespectRules = GetFlag(f.Flags, "respect-rules");
        FlagUseHosts = GetFlag(f.Flags, "use-hosts");
        FlagUseSystemHosts = GetFlag(f.Flags, "use-system-hosts");
        FlagDirectFollowPolicy = GetFlag(f.Flags, "direct-nameserver-follow-policy");
        FlagFallbackLazyQuery = GetFlag(f.Flags, "fallback-lazy-query");

        FieldListen = GetString(f.Fields, "listen");
        FieldFakeIpRange = GetString(f.Fields, "fake-ip-range");
        FieldFakeIpRange6 = GetString(f.Fields, "fake-ip-range6");

        NameserverText = GetString(f.Lists, "nameserver");
        DefaultNameserverText = GetString(f.Lists, "default-nameserver");
        ListProxyServerNameserver = GetString(f.Lists, "proxy-server-nameserver");
        ListDirectNameserver = GetString(f.Lists, "direct-nameserver");
        ListFallback = GetString(f.Lists, "fallback");
        ListFakeIpFilter = GetString(f.Lists, "fake-ip-filter");

        MapNameserverPolicy = GetString(f.Maps, "nameserver-policy", "{}\n");
        MapProxyServerNameserverPolicy = GetString(f.Maps, "proxy-server-nameserver-policy", "{}\n");
        MapFallbackFilter = GetString(f.Maps, "fallback-filter", "{}\n");
        MapHosts = GetString(f.Maps, "hosts", "{}\n");
    }

    partial void OnErrorMessageChanged(string? value) => OnPropertyChanged(nameof(HasError));

    private static bool GetFlag(IReadOnlyDictionary<string, bool> dict, string key) =>
        dict.TryGetValue(key, out var val) && val;

    private static string GetString(IReadOnlyDictionary<string, string> dict, string key, string fallback = "") =>
        dict.TryGetValue(key, out var val) ? val : fallback;
}
