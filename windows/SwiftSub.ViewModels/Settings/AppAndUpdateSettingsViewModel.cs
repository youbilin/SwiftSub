using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SwiftSub.Native;
using SwiftSub.Native.Models;
using SwiftSub.ViewModels.Services;

namespace SwiftSub.ViewModels.Settings;

/// <summary>
/// ViewModel for「设置 → 应用与更新」: app behavior (close-to-tray, auto-start, theme, data dir,
/// backup export/restore, Mihomo core path), fetch proxy, local/LAN HTTP server &amp; firewall command,
/// saved config subscription URL management, and GitHub release update check.
/// </summary>
public sealed partial class AppAndUpdateSettingsViewModel : ObservableObject, IDisposable
{
    private readonly IEngineClient _engine;
    private readonly MainShellViewModel _shell;
    private readonly IClipboardService _clipboard;
    private bool _disposed;

    // App Behavior
    [ObservableProperty]
    public partial string DataDir { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool CloseToTray { get; set; } = true;

    [ObservableProperty]
    public partial bool AutoStart { get; set; }

    [ObservableProperty]
    public partial ThemeMode ThemeMode { get; set; } = ThemeMode.System;

    [ObservableProperty]
    public partial string MihomoBinaryPath { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool BackupRestorePending { get; set; }

    // Network Fetch Proxy
    [ObservableProperty]
    public partial FetchProxyMode FetchProxyMode { get; set; } = FetchProxyMode.System;

    [ObservableProperty]
    public partial string FetchProxyUrl { get; set; } = string.Empty;

    public bool ShowCustomProxyUrl => FetchProxyMode == FetchProxyMode.Custom;

    // Local & LAN Server
    [ObservableProperty]
    public partial bool ServerRunning { get; set; }

    [ObservableProperty]
    public partial ushort ServerPort { get; set; }

    [ObservableProperty]
    public partial string FixedPortText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool BindLan { get; set; }

    [ObservableProperty]
    public partial bool LanPrivateOnly { get; set; } = true;

    [ObservableProperty]
    public partial string? SelectedLanHost { get; set; }

    [ObservableProperty]
    public partial string? ActiveLanHost { get; set; }

    [ObservableProperty]
    public partial bool IsRefreshingLan { get; set; }

    [ObservableProperty]
    public partial string FirewallCommand { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? ServerError { get; set; }

    public ObservableCollection<LanInterfaceInfo> LanInterfaces { get; } = [];
    public ObservableCollection<SavedConfigCard> SavedConfigs { get; } = [];

    // Version & Updates
    public static readonly IReadOnlyList<(string Key, string Label, string MirrorUrl)> UpdateMirrorPresets =
    [
        ("official", "GitHub 官方源（自动复用抓取代理）", string.Empty),
        ("ghfast", "ghfast.top 镜像加速", "https://ghfast.top/"),
        ("ghproxy", "gh-proxy.com 镜像加速", "https://gh-proxy.com/"),
        ("custom", "自定义镜像前缀", string.Empty),
    ];

    public event EventHandler<string>? UpdateReadyForInstall;

    [ObservableProperty]
    public partial string CurrentVersion { get; set; } = AppMetadata.Version;

    [ObservableProperty]
    public partial string UpdateRepo { get; set; } = "youbilin/SwiftSub";

    [ObservableProperty]
    public partial string UpdateMirrorUrl { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SelectedUpdateMirrorKey { get; set; } = "official";

    [ObservableProperty]
    public partial bool IsCheckingUpdate { get; set; }

    [ObservableProperty]
    public partial bool IsDownloadingUpdate { get; set; }

    [ObservableProperty]
    public partial bool IsVerifyingUpdate { get; set; }

    [ObservableProperty]
    public partial bool IsUpdateProgressIndeterminate { get; set; }

    [ObservableProperty]
    public partial double UpdateDownloadPercent { get; set; }

    [ObservableProperty]
    public partial string? UpdateDownloadProgressText { get; set; }

    [ObservableProperty]
    public partial string? DownloadedInstallerPath { get; set; }

    [ObservableProperty]
    public partial bool UpdateSha256Verified { get; set; }

    [ObservableProperty]
    public partial ReleaseInfo? LatestRelease { get; set; }

    [ObservableProperty]
    public partial string? UpdateStatusMessage { get; set; }

    [ObservableProperty]
    public partial string? ErrorMessage { get; set; }

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);
    public bool ShowCustomUpdateMirror => string.Equals(SelectedUpdateMirrorKey, "custom", StringComparison.Ordinal);
    public bool HasReleaseUpdate => LatestRelease is { HasUpdate: true };
    public bool HasDirectDownloadUrl => !string.IsNullOrWhiteSpace(LatestRelease?.DownloadUrl);
    public bool HasReleaseNotes => !string.IsNullOrWhiteSpace(LatestRelease?.Notes);
    public bool IsUpdateTransferActive => IsDownloadingUpdate || IsVerifyingUpdate;
    public bool IsUpdateBusy => IsCheckingUpdate || IsDownloadingUpdate || IsVerifyingUpdate;
    public bool IsUpdateReady => !string.IsNullOrWhiteSpace(DownloadedInstallerPath) && !IsUpdateTransferActive;
    public bool CanStartInAppDownload => HasReleaseUpdate && HasDirectDownloadUrl && !IsUpdateTransferActive && !IsUpdateReady;
    public bool ShowNoInstallerHint => HasReleaseUpdate && !HasDirectDownloadUrl;
    public bool HasSavedConfigs => SavedConfigs.Count > 0;
    public string VersionBannerText => $"SwiftSub v{CurrentVersion}（WinUI 3 + Rust UniFFI 核心引擎）";
    public string RepoReleasesPageUrl => $"https://github.com/{UpdateRepo.Trim().Trim('/')}/releases";
    public string LatestReleaseTitle => LatestRelease is null ? string.Empty : $"发现新版本 v{LatestRelease.LatestVersion}";
    public string LatestReleaseNotes => LatestRelease?.Notes ?? string.Empty;

    public string ReleaseAssetSummary
    {
        get
        {
            if (LatestRelease is null)
            {
                return string.Empty;
            }

            if (string.IsNullOrWhiteSpace(LatestRelease.DownloadUrl))
            {
                return "当前 Release 暂未检测到可直接安装的 Windows 安装包，请点击「在浏览器打开」手动查看。";
            }

            var name = string.IsNullOrWhiteSpace(LatestRelease.AssetName)
                ? "Windows 安装包"
                : LatestRelease.AssetName;
            var sizePart = LatestRelease.AssetSize is > 0
                ? $" · {FormatBytes(LatestRelease.AssetSize.Value)}"
                : string.Empty;
            var shaPart = !string.IsNullOrWhiteSpace(LatestRelease.Sha256Url)
                ? " · 支持 SHA-256 校验"
                : string.Empty;
            return $"{name}{sizePart}{shaPart}";
        }
    }

    public string? EffectiveDownloadUrl =>
        string.IsNullOrWhiteSpace(LatestRelease?.DownloadUrl)
            ? null
            : ApplyMirrorPrefix(LatestRelease.DownloadUrl, UpdateMirrorUrl);

    public AppAndUpdateSettingsViewModel(
        IEngineClient engine,
        MainShellViewModel shell,
        IClipboardService clipboard)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _shell = shell ?? throw new ArgumentNullException(nameof(shell));
        _clipboard = clipboard ?? throw new ArgumentNullException(nameof(clipboard));

        _shell.EngineEventDispatched += OnEngineEventDispatched;
        _shell.PropertyChanged += OnShellPropertyChanged;
    }

    private void OnShellPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainShellViewModel.ThemeMode) && ThemeMode != _shell.ThemeMode)
        {
            ThemeMode = _shell.ThemeMode;
        }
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
            ApplyAppSettings(_engine.GetAppSettings());
            ApplyServerStatus(_engine.GetServerStatus());
            RefreshSavedConfigs();
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    public void RefreshSavedConfigs()
    {
        if (!_engine.IsStarted)
        {
            return;
        }

        var prevHasSaved = HasSavedConfigs;
        var list = _engine.ListSavedConfigs();
        CollectionSync.ReconcileByKey(SavedConfigs, list, c => c.Id, StringComparer.Ordinal);
        if (prevHasSaved != HasSavedConfigs)
        {
            OnPropertyChanged(nameof(HasSavedConfigs));
        }
    }

    // -------------------------------------------------------------------------
    // App Behavior Actions
    // -------------------------------------------------------------------------

    public void SetCloseToTray(bool enabled)
    {
        try
        {
            ErrorMessage = null;
            _engine.SetCloseToTray(enabled);
            CloseToTray = enabled;
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
            Load();
        }
    }

    public void SetAutoStart(bool enabled)
    {
        try
        {
            ErrorMessage = null;
            _engine.SetAutoStart(enabled);
            AutoStart = enabled;
            _shell.ShowToast(ToastSeverity.Success, enabled ? "已开启开机静默自启（--background）" : "已关闭开机自启");
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
            Load();
        }
    }

    public void SetTheme(ThemeMode mode)
    {
        ThemeMode = mode;
        _shell.SetTheme(mode);
    }

    [RelayCommand]
    public void DetectMihomo()
    {
        var detected = _engine.DetectMihomoBinary();
        if (string.IsNullOrWhiteSpace(detected))
        {
            _shell.ShowToast(ToastSeverity.Warning, "未自动检测到本机 Mihomo / Clash Verge 内核，可手动选择可执行文件");
            return;
        }

        SetMihomoBinaryPath(detected);
    }

    public void SetMihomoBinaryPath(string? path)
    {
        try
        {
            ErrorMessage = null;
            var normalized = string.IsNullOrWhiteSpace(path) ? null : path.Trim();
            _engine.SetMihomoBinaryPath(normalized);
            MihomoBinaryPath = normalized ?? string.Empty;
            _shell.ShowToast(ToastSeverity.Success, normalized is null ? "已清除 Mihomo 内核路径" : "已保存 Mihomo 内核路径");
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    public bool ExportBackup(string destPath, string? passphrase)
    {
        try
        {
            ErrorMessage = null;
            _engine.ExportBackup(destPath, string.IsNullOrEmpty(passphrase) ? null : passphrase);
            _shell.ShowToast(ToastSeverity.Success, $"已导出{(string.IsNullOrEmpty(passphrase) ? "明文" : "加密")}备份至 {Path.GetFileName(destPath)}");
            return true;
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
            _shell.ShowToast(ToastSeverity.Error, ex.Message);
            return false;
        }
    }

    public void MarkBackupRestoreStaged()
    {
        BackupRestorePending = true;
        _shell.ShowToast(ToastSeverity.Warning, "已暂存备份恢复，请重启 SwiftSub 以生效");
    }

    // -------------------------------------------------------------------------
    // Fetch Proxy
    // -------------------------------------------------------------------------

    public void SetFetchProxyMode(FetchProxyMode mode)
    {
        FetchProxyMode = mode;
        OnPropertyChanged(nameof(ShowCustomProxyUrl));
        if (mode != FetchProxyMode.Custom)
        {
            SaveFetchProxy();
        }
    }

    [RelayCommand]
    public void SaveFetchProxy()
    {
        if (!_engine.IsStarted)
        {
            return;
        }

        try
        {
            ErrorMessage = null;
            var custom = FetchProxyMode == FetchProxyMode.Custom ? FetchProxyUrl.Trim() : null;
            _engine.SetFetchProxy(FetchProxyMode, custom);
            _shell.ShowToast(ToastSeverity.Success, "已保存订阅抓取代理配置");
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
            _shell.ShowToast(ToastSeverity.Error, ex.Message);
        }
    }

    // -------------------------------------------------------------------------
    // Local & LAN Server
    // -------------------------------------------------------------------------

    [RelayCommand]
    public void ApplyFixedPort()
    {
        if (!_engine.IsStarted)
        {
            return;
        }

        ushort? port = null;
        var trimmed = FixedPortText.Trim();
        if (!string.IsNullOrEmpty(trimmed))
        {
            if (!ushort.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) || parsed < 1024)
            {
                ErrorMessage = "固定端口留空表示自动分配，或输入 1024–65535 之间的端口。";
                return;
            }

            port = parsed;
        }

        try
        {
            ErrorMessage = null;
            var st = _engine.SetServerFixedPort(port);
            ApplyServerStatus(st);
            RefreshSavedConfigs();
            _shell.ShowToast(ToastSeverity.Success, port is null ? "已切换为自动端口分配" : $"已绑定固定端口 :{st.Port}");
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
            _shell.ShowToast(ToastSeverity.Error, ex.Message);
        }
    }

    public void SetBindLan(bool enabled)
    {
        try
        {
            ErrorMessage = null;
            var st = _engine.SetServerLanEnabled(enabled);
            ApplyServerStatus(st);
            RefreshSavedConfigs();
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
            Load();
        }
    }

    public void SetLanPrivateOnly(bool enabled)
    {
        try
        {
            ErrorMessage = null;
            var st = _engine.SetServerLanPrivateOnly(enabled);
            ApplyServerStatus(st);
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
            Load();
        }
    }

    public void SetSelectedLanHost(string? host)
    {
        try
        {
            ErrorMessage = null;
            var st = _engine.SetServerLanHost(string.IsNullOrWhiteSpace(host) ? null : host.Trim());
            ApplyServerStatus(st);
            RefreshSavedConfigs();
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    [RelayCommand]
    public void RefreshLanInterfaces()
    {
        if (!_engine.IsStarted || IsRefreshingLan)
        {
            return;
        }

        try
        {
            ErrorMessage = null;
            IsRefreshingLan = true;
            _engine.RefreshLanInterfaces();
        }
        catch (SwiftSubEngineException ex)
        {
            IsRefreshingLan = false;
            ErrorMessage = ex.Message;
        }
    }

    [RelayCommand]
    public void CopyFirewallCommand()
    {
        if (!string.IsNullOrWhiteSpace(FirewallCommand))
        {
            _clipboard.SetText(FirewallCommand);
            _shell.ShowToast(ToastSeverity.Success, "已复制 Windows 防火墙放行命令（请在管理员终端执行）");
        }
    }

    public void CopyUrl(string url, string label)
    {
        if (!string.IsNullOrWhiteSpace(url))
        {
            _clipboard.SetText(url);
            _shell.ShowToast(ToastSeverity.Success, $"已复制{label}");
        }
    }

    public QrSvgResult EncodeQrSvg(string content) => _engine.EncodeQrSvg(content);

    public void RotateConfigToken(string configId)
    {
        try
        {
            ErrorMessage = null;
            var rotated = _engine.RotateSavedConfigToken(configId);
            RefreshSavedConfigs();
            _shell.ShowToast(ToastSeverity.Success, $"已轮换「{rotated.Name}」的订阅链接");
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    // -------------------------------------------------------------------------
    // Version & Updates
    // -------------------------------------------------------------------------

    public void SelectUpdateMirrorPreset(string key)
    {
        SelectedUpdateMirrorKey = key;
        OnPropertyChanged(nameof(ShowCustomUpdateMirror));

        if (!string.Equals(key, "custom", StringComparison.Ordinal))
        {
            var preset = UpdateMirrorPresets.FirstOrDefault(p => string.Equals(p.Key, key, StringComparison.Ordinal));
            UpdateMirrorUrl = preset.MirrorUrl ?? string.Empty;
            SaveUpdateMirror();
        }
    }

    [RelayCommand]
    public void SaveUpdateMirror()
    {
        if (!_engine.IsStarted)
        {
            return;
        }

        try
        {
            ErrorMessage = null;
            var saved = _engine.SetUpdateMirror(UpdateMirrorUrl.Trim());
            UpdateMirrorUrl = saved;
            SelectedUpdateMirrorKey = DetectUpdateMirrorKey(saved);
            OnPropertyChanged(nameof(ShowCustomUpdateMirror));
            OnPropertyChanged(nameof(EffectiveDownloadUrl));
            _shell.ShowToast(
                ToastSeverity.Success,
                string.IsNullOrEmpty(saved) ? "已切换为 GitHub 官方更新源" : "已保存更新加速镜像配置");
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
            _shell.ShowToast(ToastSeverity.Error, ex.Message);
        }
    }

    [RelayCommand]
    public void CheckForUpdates()
    {
        if (!_engine.IsStarted || IsUpdateBusy)
        {
            return;
        }

        try
        {
            ErrorMessage = null;
            IsCheckingUpdate = true;
            DownloadedInstallerPath = null;
            UpdateSha256Verified = false;
            UpdateDownloadProgressText = null;
            UpdateDownloadPercent = 0;
            UpdateStatusMessage = "正在检查最新版本（API 限流时自动切换直连解析）…";
            _engine.CheckForUpdates();
        }
        catch (SwiftSubEngineException ex)
        {
            IsCheckingUpdate = false;
            UpdateStatusMessage = ex.Message;
            ErrorMessage = ex.Message;
        }
    }

    [RelayCommand]
    public void StartUpdateDownload()
    {
        if (!_engine.IsStarted || IsUpdateTransferActive || LatestRelease is not { HasUpdate: true } release)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(release.DownloadUrl))
        {
            ErrorMessage = "当前版本没有可用的 Windows 安装包下载链接。";
            return;
        }

        try
        {
            ErrorMessage = null;
            DownloadedInstallerPath = null;
            UpdateSha256Verified = false;
            IsDownloadingUpdate = true;
            IsVerifyingUpdate = false;
            IsUpdateProgressIndeterminate = true;
            UpdateDownloadPercent = 0;
            UpdateDownloadProgressText = "正在连接更新下载源…";
            var assetName = string.IsNullOrWhiteSpace(release.AssetName)
                ? $"SwiftSub-v{release.LatestVersion}-Setup.exe"
                : release.AssetName;
            _engine.DownloadAppUpdate(release.DownloadUrl, assetName, release.Sha256Url);
        }
        catch (SwiftSubEngineException ex)
        {
            IsDownloadingUpdate = false;
            IsVerifyingUpdate = false;
            UpdateDownloadProgressText = ex.Message;
            ErrorMessage = ex.Message;
            _shell.ShowToast(ToastSeverity.Error, ex.Message);
        }
    }

    [RelayCommand]
    public void CancelUpdateDownload()
    {
        if (!_engine.IsStarted || !IsUpdateTransferActive)
        {
            return;
        }

        _engine.CancelAppUpdateDownload();
        UpdateDownloadProgressText = "正在取消下载…";
    }

    [RelayCommand]
    public void CopyDownloadUrl()
    {
        var url = EffectiveDownloadUrl ?? LatestRelease?.ReleaseUrl;
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        _clipboard.SetText(url);
        _shell.ShowToast(ToastSeverity.Success, "已复制更新下载链接");
    }

    public static string ApplyMirrorPrefix(string url, string? mirrorUrl)
    {
        var trimmed = mirrorUrl?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(trimmed))
        {
            return url;
        }

        return trimmed.Contains("{url}", StringComparison.Ordinal)
            ? trimmed.Replace("{url}", url, StringComparison.Ordinal)
            : $"{trimmed.TrimEnd('/')}/{url}";
    }

    public static string FormatBytes(ulong bytes) => bytes switch
    {
        >= 1024UL * 1024 * 1024 => $"{bytes / (1024.0 * 1024 * 1024):F2} GB",
        >= 1024UL * 1024 => $"{bytes / (1024.0 * 1024):F1} MB",
        >= 1024UL => $"{bytes / 1024.0:F0} KB",
        _ => $"{bytes} B",
    };

    private static string DetectUpdateMirrorKey(string? mirrorUrl)
    {
        var trimmed = mirrorUrl?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(trimmed))
        {
            return "official";
        }

        foreach (var preset in UpdateMirrorPresets)
        {
            if (!string.IsNullOrEmpty(preset.MirrorUrl)
                && string.Equals(preset.MirrorUrl.TrimEnd('/'), trimmed.TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
            {
                return preset.Key;
            }
        }

        return "custom";
    }

    private void ApplyAppSettings(AppSettings s)
    {
        DataDir = s.DataDir;
        ThemeMode = s.ThemeMode;
        CloseToTray = s.CloseToTray;
        AutoStart = s.AutoStart;
        FetchProxyMode = s.FetchProxyMode;
        FetchProxyUrl = s.FetchProxyUrl;
        MihomoBinaryPath = s.MihomoBinaryPath ?? string.Empty;
        UpdateRepo = s.UpdateRepo;
        UpdateMirrorUrl = s.UpdateMirrorUrl;
        SelectedUpdateMirrorKey = DetectUpdateMirrorKey(s.UpdateMirrorUrl);
        BackupRestorePending = s.BackupRestorePending;
        OnPropertyChanged(nameof(ShowCustomProxyUrl));
        OnPropertyChanged(nameof(ShowCustomUpdateMirror));
        OnPropertyChanged(nameof(RepoReleasesPageUrl));
        OnPropertyChanged(nameof(EffectiveDownloadUrl));
    }

    private void ApplyServerStatus(ServerStatus st)
    {
        ServerRunning = st.Running;
        ServerPort = st.Port;
        FixedPortText = st.FixedPort?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        BindLan = st.BindLan;
        LanPrivateOnly = st.LanPrivateOnly;
        SelectedLanHost = st.SelectedLanHost;
        ActiveLanHost = st.ActiveLanHost;
        ServerError = st.Error;

        CollectionSync.ReconcileByKey(LanInterfaces, st.LanInterfaces, i => $"{i.Name}|{i.Ip}", StringComparer.Ordinal);

        var exePath = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "swiftsub.exe");
        FirewallCommand = _engine.BuildLanFirewallCommand(exePath, st.Port > 0 ? st.Port : (ushort)7899);
    }

    partial void OnCurrentVersionChanged(string value) => OnPropertyChanged(nameof(VersionBannerText));
    partial void OnUpdateRepoChanged(string value) => OnPropertyChanged(nameof(RepoReleasesPageUrl));
    partial void OnUpdateMirrorUrlChanged(string value) => OnPropertyChanged(nameof(EffectiveDownloadUrl));
    partial void OnErrorMessageChanged(string? value) => OnPropertyChanged(nameof(HasError));

    partial void OnIsCheckingUpdateChanged(bool value) => NotifyUpdateStateProperties();
    partial void OnIsDownloadingUpdateChanged(bool value) => NotifyUpdateStateProperties();
    partial void OnIsVerifyingUpdateChanged(bool value) => NotifyUpdateStateProperties();
    partial void OnDownloadedInstallerPathChanged(string? value) => NotifyUpdateStateProperties();

    partial void OnLatestReleaseChanged(ReleaseInfo? value)
    {
        OnPropertyChanged(nameof(HasReleaseUpdate));
        OnPropertyChanged(nameof(HasDirectDownloadUrl));
        OnPropertyChanged(nameof(HasReleaseNotes));
        OnPropertyChanged(nameof(LatestReleaseTitle));
        OnPropertyChanged(nameof(LatestReleaseNotes));
        OnPropertyChanged(nameof(ReleaseAssetSummary));
        OnPropertyChanged(nameof(EffectiveDownloadUrl));
        OnPropertyChanged(nameof(ShowNoInstallerHint));
        NotifyUpdateStateProperties();
    }

    private void NotifyUpdateStateProperties()
    {
        OnPropertyChanged(nameof(IsUpdateTransferActive));
        OnPropertyChanged(nameof(IsUpdateBusy));
        OnPropertyChanged(nameof(IsUpdateReady));
        OnPropertyChanged(nameof(CanStartInAppDownload));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _shell.EngineEventDispatched -= OnEngineEventDispatched;
        _shell.PropertyChanged -= OnShellPropertyChanged;
    }

    private void OnEngineEventDispatched(object? sender, EngineEvent ev)
    {
        switch (ev)
        {
            case EngineEvent.LanInterfacesUpdated lan:
                IsRefreshingLan = lan.Refreshing;
                CollectionSync.ReconcileByKey(LanInterfaces, lan.Interfaces, i => $"{i.Name}|{i.Ip}", StringComparer.Ordinal);
                break;

            case EngineEvent.UpdateCheckFinished update:
                IsCheckingUpdate = false;
                if (update.Error is not null)
                {
                    UpdateStatusMessage = $"检查更新失败：{update.Error}";
                    _shell.ShowToast(ToastSeverity.Warning, UpdateStatusMessage);
                }
                else if (update.Result is not null)
                {
                    LatestRelease = update.Result;
                    UpdateStatusMessage = update.Result.HasUpdate
                        ? $"发现新版本 v{update.Result.LatestVersion}（当前 v{update.Result.CurrentVersion}）"
                        : $"当前已是最新版本 v{update.Result.CurrentVersion}";
                    _shell.ShowToast(
                        update.Result.HasUpdate ? ToastSeverity.Success : ToastSeverity.Info,
                        UpdateStatusMessage);
                }
                break;

            case EngineEvent.UpdateDownloadProgress prog:
                ApplyUpdateDownloadProgress(prog);
                break;

            case EngineEvent.StateChanged { Domain: StateDomain.ServerAndLan or StateDomain.SavedConfigs }:
                if (_engine.IsStarted)
                {
                    ApplyServerStatus(_engine.GetServerStatus());
                    RefreshSavedConfigs();
                }
                break;
        }
    }

    private void ApplyUpdateDownloadProgress(EngineEvent.UpdateDownloadProgress prog)
    {
        switch (prog.Stage)
        {
            case UpdateDownloadStage.Downloading:
                IsDownloadingUpdate = true;
                IsVerifyingUpdate = false;
                if (prog.TotalBytes is > 0)
                {
                    IsUpdateProgressIndeterminate = false;
                    UpdateDownloadPercent = Math.Clamp(prog.DownloadedBytes * 100.0 / prog.TotalBytes.Value, 0, 100);
                    var speedPart = prog.SpeedBytesPerSec > 0 ? $" · {FormatBytes(prog.SpeedBytesPerSec)}/s" : string.Empty;
                    UpdateDownloadProgressText =
                        $"{prog.Message} {FormatBytes(prog.DownloadedBytes)} / {FormatBytes(prog.TotalBytes.Value)} ({UpdateDownloadPercent:F0}%){speedPart}";
                }
                else
                {
                    IsUpdateProgressIndeterminate = true;
                    var speedPart = prog.SpeedBytesPerSec > 0 ? $" · {FormatBytes(prog.SpeedBytesPerSec)}/s" : string.Empty;
                    UpdateDownloadProgressText = prog.DownloadedBytes > 0
                        ? $"{prog.Message} 已下载 {FormatBytes(prog.DownloadedBytes)}{speedPart}"
                        : prog.Message;
                }
                break;

            case UpdateDownloadStage.Verifying:
                IsDownloadingUpdate = false;
                IsVerifyingUpdate = true;
                IsUpdateProgressIndeterminate = true;
                UpdateDownloadPercent = 100;
                UpdateDownloadProgressText = prog.Message;
                break;

            case UpdateDownloadStage.Ready:
                IsDownloadingUpdate = false;
                IsVerifyingUpdate = false;
                IsUpdateProgressIndeterminate = false;
                UpdateDownloadPercent = 100;
                UpdateSha256Verified = prog.Sha256Verified;
                DownloadedInstallerPath = prog.InstallerPath;
                UpdateDownloadProgressText = prog.Message;
                _shell.ShowToast(ToastSeverity.Success, prog.Message);
                if (!string.IsNullOrWhiteSpace(prog.InstallerPath))
                {
                    UpdateReadyForInstall?.Invoke(this, prog.InstallerPath);
                }
                break;

            case UpdateDownloadStage.Cancelled:
                IsDownloadingUpdate = false;
                IsVerifyingUpdate = false;
                IsUpdateProgressIndeterminate = false;
                UpdateDownloadPercent = 0;
                DownloadedInstallerPath = null;
                UpdateDownloadProgressText = prog.Message;
                _shell.ShowToast(ToastSeverity.Info, prog.Message);
                break;

            case UpdateDownloadStage.Failed:
                IsDownloadingUpdate = false;
                IsVerifyingUpdate = false;
                IsUpdateProgressIndeterminate = false;
                DownloadedInstallerPath = null;
                UpdateDownloadProgressText = prog.Message;
                ErrorMessage = prog.Message;
                _shell.ShowToast(ToastSeverity.Error, prog.Message);
                break;
        }
    }
}
