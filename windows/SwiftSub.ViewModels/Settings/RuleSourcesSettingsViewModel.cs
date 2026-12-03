using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SwiftSub.Native;
using SwiftSub.Native.Models;

namespace SwiftSub.ViewModels.Settings;

/// <summary>
/// ViewModel for「设置 → 规则来源」: mirror preset selection, custom base URL persistence,
/// and 4-thread asynchronous builtin rules update with live status feedback.
/// </summary>
public sealed partial class RuleSourcesSettingsViewModel : ObservableObject, IDisposable
{
    private readonly IEngineClient _engine;
    private readonly MainShellViewModel _shell;
    private bool _applyingPreset;
    private bool _disposed;

    public static readonly IReadOnlyList<(string Key, string Label, string BaseUrl)> MirrorPresets =
    [
        ("github", "GitHub 官方源", "https://raw.githubusercontent.com/MetaCubeX/meta-rules-dat/meta/geo"),
        ("jsdelivr", "jsDelivr CDN", "https://cdn.jsdelivr.net/gh/MetaCubeX/meta-rules-dat@meta/geo"),
        ("fastly", "Fastly jsDelivr", "https://fastly.jsdelivr.net/gh/MetaCubeX/meta-rules-dat@meta/geo"),
        ("testingcf", "TestingCF jsDelivr", "https://testingcf.jsdelivr.net/gh/MetaCubeX/meta-rules-dat@meta/geo"),
        ("custom", "自定义镜像地址", string.Empty),
    ];

    [ObservableProperty]
    public partial string SelectedMirrorKey { get; set; } = "github";

    [ObservableProperty]
    public partial string BaseUrl { get; set; } = string.Empty;

    [ObservableProperty]
    public partial long? RulesUpdatedAt { get; set; }

    [ObservableProperty]
    public partial bool IsUpdating { get; set; }

    [ObservableProperty]
    public partial string? StatusMessage { get; set; }

    [ObservableProperty]
    public partial string? ErrorMessage { get; set; }

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    public RuleSourcesSettingsViewModel(IEngineClient engine, MainShellViewModel shell)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _shell = shell ?? throw new ArgumentNullException(nameof(shell));
        _shell.EngineEventDispatched += OnEngineEventDispatched;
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
            BaseUrl = defaults.RuleProviderBaseUrl;
            RulesUpdatedAt = defaults.RulesUpdatedAt;
            SelectedMirrorKey = DetectMirrorKey(BaseUrl);
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    public void SelectMirrorPreset(string key)
    {
        _applyingPreset = true;
        try
        {
            SelectedMirrorKey = key;
            var match = MirrorPresets.FirstOrDefault(p => string.Equals(p.Key, key, StringComparison.Ordinal));
            if (!string.IsNullOrEmpty(match.BaseUrl))
            {
                BaseUrl = match.BaseUrl;
            }
        }
        finally
        {
            _applyingPreset = false;
        }
    }

    [RelayCommand]
    public void SaveMirror()
    {
        if (!_engine.IsStarted)
        {
            return;
        }

        try
        {
            ErrorMessage = null;
            var state = _engine.SaveRuleProviderMirror(BaseUrl.Trim());
            BaseUrl = state.BaseUrl;
            RulesUpdatedAt = state.RulesUpdatedAt;
            SelectedMirrorKey = DetectMirrorKey(BaseUrl);
            StatusMessage = "已保存规则下载镜像并同步更新目录地址";
            _shell.ShowToast(ToastSeverity.Success, StatusMessage);
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
            _shell.ShowToast(ToastSeverity.Error, ex.Message);
        }
    }

    [RelayCommand]
    public void UpdateBuiltinRules()
    {
        if (!_engine.IsStarted || IsUpdating)
        {
            return;
        }

        try
        {
            ErrorMessage = null;
            IsUpdating = true;
            StatusMessage = "正在使用 4 线程并发更新内置规则缓存…";
            _engine.TriggerBuiltinRulesUpdate();
        }
        catch (SwiftSubEngineException ex)
        {
            IsUpdating = false;
            ErrorMessage = ex.Message;
            _shell.ShowToast(ToastSeverity.Error, ex.Message);
        }
    }

    partial void OnBaseUrlChanged(string value)
    {
        if (_applyingPreset)
        {
            return;
        }

        var detected = DetectMirrorKey(value);
        if (!string.Equals(SelectedMirrorKey, detected, StringComparison.Ordinal))
        {
            SelectedMirrorKey = detected;
        }
    }

    partial void OnErrorMessageChanged(string? value) => OnPropertyChanged(nameof(HasError));

    private static string DetectMirrorKey(string url)
    {
        var trimmed = url.Trim().TrimEnd('/');
        if (string.Equals(trimmed, "https://github.com/MetaCubeX/meta-rules-dat/raw/refs/heads/meta/geo", StringComparison.OrdinalIgnoreCase))
        {
            return "github";
        }

        foreach (var preset in MirrorPresets)
        {
            if (!string.IsNullOrEmpty(preset.BaseUrl)
                && string.Equals(trimmed, preset.BaseUrl, StringComparison.OrdinalIgnoreCase))
            {
                return preset.Key;
            }
        }

        return "custom";
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _shell.EngineEventDispatched -= OnEngineEventDispatched;
    }

    private void OnEngineEventDispatched(object? sender, EngineEvent ev)
    {
        if (ev is EngineEvent.BuiltinRulesUpdateFinished done)
        {
            IsUpdating = false;
            if (done.UpdatedAt is not null)
            {
                RulesUpdatedAt = done.UpdatedAt;
            }

            if (done.Ok)
            {
                ErrorMessage = null;
                StatusMessage = done.Message;
                _shell.ShowToast(ToastSeverity.Success, done.Message);
            }
            else
            {
                ErrorMessage = done.Message;
                _shell.ShowToast(ToastSeverity.Error, done.Message);
            }
        }
    }
}
