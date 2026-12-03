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
    [ObservableProperty]
    public partial string CurrentVersion { get; set; } = AppMetadata.Version;

    [ObservableProperty]
    public partial string UpdateRepo { get; set; } = "youbilin/SwiftSub";

    [ObservableProperty]
    public partial bool IsCheckingUpdate { get; set; }

    [ObservableProperty]
    public partial ReleaseInfo? LatestRelease { get; set; }

    [ObservableProperty]
    public partial string? UpdateStatusMessage { get; set; }

    [ObservableProperty]
    public partial string? ErrorMessage { get; set; }

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);
    public bool HasReleaseUpdate => LatestRelease is { HasUpdate: true };
    public bool HasSavedConfigs => SavedConfigs.Count > 0;
    public string VersionBannerText => $"SwiftSub v{CurrentVersion}（WinUI 3 + Rust UniFFI 核心引擎）";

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

    [RelayCommand]
    public void CheckForUpdates()
    {
        if (!_engine.IsStarted || IsCheckingUpdate)
        {
            return;
        }

        try
        {
            ErrorMessage = null;
            IsCheckingUpdate = true;
            UpdateStatusMessage = "正在检查 GitHub 最新版本…";
            _engine.CheckForUpdates();
        }
        catch (SwiftSubEngineException ex)
        {
            IsCheckingUpdate = false;
            UpdateStatusMessage = ex.Message;
            ErrorMessage = ex.Message;
        }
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
        BackupRestorePending = s.BackupRestorePending;
        OnPropertyChanged(nameof(ShowCustomProxyUrl));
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
    partial void OnErrorMessageChanged(string? value) => OnPropertyChanged(nameof(HasError));
    partial void OnLatestReleaseChanged(ReleaseInfo? value) => OnPropertyChanged(nameof(HasReleaseUpdate));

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

            case EngineEvent.StateChanged { Domain: StateDomain.ServerAndLan or StateDomain.SavedConfigs }:
                if (_engine.IsStarted)
                {
                    ApplyServerStatus(_engine.GetServerStatus());
                    RefreshSavedConfigs();
                }
                break;
        }
    }
}
