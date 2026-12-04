using System.Collections.Specialized;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using SwiftSub.Native;
using SwiftSub.Native.Models;
using SwiftSub.ViewModels.Services;
using SwiftSub.ViewModels.Settings;
using SwiftSub.WinUI.Dialogs;
using SwiftSub.WinUI.Helpers;
using Windows.System;

namespace SwiftSub.WinUI.Views.Settings;

public sealed partial class AppAndUpdateSettingsView : UserControl
{
    public AppAndUpdateSettingsViewModel ViewModel { get; }

    private readonly IEngineClient _engine;
    private readonly IClipboardService _clipboard;
    private readonly IFileDialogService _fileDialog;
    private bool _syncingLanCombo;
    private bool _syncingUpdateMirrorCombo;
    private string _lastSavedMihomoPath = string.Empty;

    public AppAndUpdateSettingsView()
    {
        ViewModel = App.Current.Services.GetRequiredService<AppAndUpdateSettingsViewModel>();
        _engine = App.Current.Services.GetRequiredService<IEngineClient>();
        _clipboard = App.Current.Services.GetRequiredService<IClipboardService>();
        _fileDialog = App.Current.Services.GetRequiredService<IFileDialogService>();

        InitializeComponent();
        Loaded += (_, _) =>
        {
            ViewModel.LanInterfaces.CollectionChanged -= OnLanInterfacesChanged;
            ViewModel.LanInterfaces.CollectionChanged += OnLanInterfacesChanged;
            ViewModel.UpdateReadyForInstall -= OnUpdateReadyForInstall;
            ViewModel.UpdateReadyForInstall += OnUpdateReadyForInstall;
            ViewModel.Load();
            _lastSavedMihomoPath = ViewModel.MihomoBinaryPath;
            RebuildLanCombo();
            SyncUpdateMirrorCombo();
        };
        Unloaded += (_, _) =>
        {
            ViewModel.LanInterfaces.CollectionChanged -= OnLanInterfacesChanged;
            ViewModel.UpdateReadyForInstall -= OnUpdateReadyForInstall;
        };
    }

    private void ErrorBar_Closed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        ViewModel.ErrorMessage = null;
    }

    private void OnLanInterfacesChanged(object? sender, NotifyCollectionChangedEventArgs e) => RebuildLanCombo();

    private void RebuildLanCombo()
    {
        _syncingLanCombo = true;
        try
        {
            LanInterfaceCombo.Items.Clear();
            LanInterfaceCombo.Items.Add(new ComboBoxItem { Content = "自动选择最佳物理网卡", Tag = string.Empty });
            var selectedIdx = 0;

            for (int i = 0; i < ViewModel.LanInterfaces.Count; i++)
            {
                var iface = ViewModel.LanInterfaces[i];
                var suffix = iface.IsVirtual ? " [虚拟]" : string.Empty;
                LanInterfaceCombo.Items.Add(new ComboBoxItem
                {
                    Content = $"{iface.Name} — {iface.Ip}{suffix}",
                    Tag = iface.Ip,
                });
                if (string.Equals(ViewModel.SelectedLanHost, iface.Ip, StringComparison.Ordinal))
                {
                    selectedIdx = i + 1;
                }
            }

            LanInterfaceCombo.SelectedIndex = selectedIdx;
        }
        finally
        {
            _syncingLanCombo = false;
        }
    }

    private void CloseToTray_Toggled(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleSwitch toggle && ViewModel.CloseToTray != toggle.IsOn)
        {
            ViewModel.SetCloseToTray(toggle.IsOn);
        }
    }

    private void AutoStart_Toggled(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleSwitch toggle && ViewModel.AutoStart != toggle.IsOn)
        {
            ViewModel.SetAutoStart(toggle.IsOn);
        }
    }

    private void ThemeSystem_Click(object sender, RoutedEventArgs e)
    {
        ThemeHelper.KeepChecked(sender);
        ViewModel.SetTheme(ThemeMode.System);
    }

    private void ThemeLight_Click(object sender, RoutedEventArgs e)
    {
        ThemeHelper.KeepChecked(sender);
        ViewModel.SetTheme(ThemeMode.Light);
    }

    private void ThemeDark_Click(object sender, RoutedEventArgs e)
    {
        ThemeHelper.KeepChecked(sender);
        ViewModel.SetTheme(ThemeMode.Dark);
    }

    private void MihomoPathBox_LostFocus(object sender, RoutedEventArgs e) => CommitMihomoPathIfChanged();

    private void MihomoPathBox_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            CommitMihomoPathIfChanged();
        }
    }

    private void CommitMihomoPathIfChanged()
    {
        var current = (MihomoPathBox.Text ?? string.Empty).Trim();
        if (!string.Equals(current, _lastSavedMihomoPath, StringComparison.Ordinal))
        {
            ViewModel.SetMihomoBinaryPath(current);
            _lastSavedMihomoPath = ViewModel.MihomoBinaryPath;
        }
    }

    private void OpenDataDir_Click(object sender, RoutedEventArgs e)
    {
        if (!ThemeHelper.TryOpenDirectory(ViewModel.DataDir))
        {
            ViewModel.ErrorMessage = "无法打开数据目录，请确认路径存在。";
        }
    }

    private void FetchProxyUrlBox_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            ViewModel.SaveFetchProxy();
        }
    }

    private void FixedPortBox_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            ViewModel.ApplyFixedPort();
        }
    }

    private async void PickMihomo_Click(object sender, RoutedEventArgs e)
    {
        var path = await _fileDialog.PickOpenFileAsync([".exe"]);
        if (!string.IsNullOrWhiteSpace(path))
        {
            ViewModel.SetMihomoBinaryPath(path);
            _lastSavedMihomoPath = ViewModel.MihomoBinaryPath;
        }
    }

    private async void ExportBackup_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var passDialog = new ExportBackupDialog();
            if (await ThemeHelper.ShowDialogAsync(passDialog, this) != ContentDialogResult.Primary)
            {
                return;
            }

            var suggested = $"swiftsub-backup-{DateTime.Now:yyyyMMdd-HHmm}";
            var dest = await _fileDialog.PickSaveFileAsync(suggested, "SwiftSub 完整备份", [".ssbak"]);
            if (!string.IsNullOrWhiteSpace(dest))
            {
                ViewModel.ExportBackup(dest, passDialog.Passphrase);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            ViewModel.ErrorMessage = $"导出备份失败：{ex.Message}";
        }
    }

    private async void RestoreBackup_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var src = await _fileDialog.PickOpenFileAsync([".ssbak"]);
            if (string.IsNullOrWhiteSpace(src))
            {
                return;
            }

            var dialog = new BackupRestoreConfirmDialog(_engine, src);
            if (await ThemeHelper.ShowDialogAsync(dialog, this) == ContentDialogResult.Primary && dialog.StagedPreview is not null)
            {
                ViewModel.MarkBackupRestoreStaged();
            }
        }
        catch (Exception ex) when (ex is SwiftSubEngineException or IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            ViewModel.ErrorMessage = $"恢复备份失败：{ex.Message}";
        }
    }

    private void ProxySystem_Click(object sender, RoutedEventArgs e)
    {
        ThemeHelper.KeepChecked(sender);
        ViewModel.SetFetchProxyMode(FetchProxyMode.System);
    }

    private void ProxyDirect_Click(object sender, RoutedEventArgs e)
    {
        ThemeHelper.KeepChecked(sender);
        ViewModel.SetFetchProxyMode(FetchProxyMode.Direct);
    }

    private void ProxyCustom_Click(object sender, RoutedEventArgs e)
    {
        ThemeHelper.KeepChecked(sender);
        ViewModel.SetFetchProxyMode(FetchProxyMode.Custom);
    }

    private void BindLan_Toggled(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleSwitch toggle && ViewModel.BindLan != toggle.IsOn)
        {
            ViewModel.SetBindLan(toggle.IsOn);
        }
    }

    private void LanPrivateOnly_Toggled(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleSwitch toggle && ViewModel.LanPrivateOnly != toggle.IsOn)
        {
            ViewModel.SetLanPrivateOnly(toggle.IsOn);
        }
    }

    private void LanInterfaceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingLanCombo || LanInterfaceCombo.SelectedItem is not ComboBoxItem { Tag: string host })
        {
            return;
        }

        ViewModel.SetSelectedLanHost(string.IsNullOrEmpty(host) ? null : host);
    }

    private void CopyConfigLocal_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string id })
        {
            var card = ViewModel.SavedConfigs.FirstOrDefault(c => c.Id == id);
            if (!string.IsNullOrWhiteSpace(card?.LocalUrl))
            {
                ViewModel.CopyUrl(card.LocalUrl, "本机订阅地址");
            }
        }
    }

    private async void ShowConfigLanQr_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string id })
        {
            return;
        }

        var card = ViewModel.SavedConfigs.FirstOrDefault(c => c.Id == id);
        if (string.IsNullOrWhiteSpace(card?.LanUrl))
        {
            return;
        }

        try
        {
            var qr = ViewModel.EncodeQrSvg(card.LanUrl);
            await ThemeHelper.ShowDialogAsync(
                new QrCodeDialog(
                    title: $"局域网订阅 · {card.Name}",
                    content: card.LanUrl,
                    svg: qr.Svg,
                    showCredentialWarning: false,
                    suggestedFileName: $"{card.Name}-lan-qr",
                    _clipboard,
                    _fileDialog),
                this);
        }
        catch (SwiftSubEngineException ex)
        {
            ViewModel.ErrorMessage = ex.Message;
        }
    }

    private void RotateConfigToken_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string id })
        {
            ViewModel.RotateConfigToken(id);
        }
    }

    private void SyncUpdateMirrorCombo()
    {
        _syncingUpdateMirrorCombo = true;
        try
        {
            ThemeHelper.SelectComboByTag(UpdateMirrorCombo, ViewModel.SelectedUpdateMirrorKey, fallbackToFirst: true);
        }
        finally
        {
            _syncingUpdateMirrorCombo = false;
        }
    }

    private void UpdateMirrorCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_syncingUpdateMirrorCombo && UpdateMirrorCombo.SelectedItem is ComboBoxItem { Tag: string key })
        {
            ViewModel.SelectUpdateMirrorPreset(key);
        }
    }

    private void UpdateMirrorBox_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            ViewModel.SaveUpdateMirror();
        }
    }

    private void OpenRepoReleases_Click(object sender, RoutedEventArgs e)
    {
        if (!ThemeHelper.TryLaunchExternalUrl(ViewModel.RepoReleasesPageUrl))
        {
            ViewModel.ErrorMessage = "无法打开 GitHub Releases 页面。";
        }
    }

    private void OpenReleaseUrl_Click(object sender, RoutedEventArgs e)
    {
        var url = ViewModel.LatestRelease?.ReleaseUrl ?? ViewModel.RepoReleasesPageUrl;
        if (!ThemeHelper.TryLaunchExternalUrl(url))
        {
            ViewModel.ErrorMessage = "无法打开更新发布页面，请手动访问 GitHub Releases。";
        }
    }

    private void OpenUpdatesDir_Click(object sender, RoutedEventArgs e)
    {
        var dir = Path.Combine(ViewModel.DataDir, "updates");
        if (!ThemeHelper.TryOpenDirectory(dir))
        {
            ViewModel.ErrorMessage = "无法打开更新缓存目录，请确认安装包已下载。";
        }
    }

    private void InstallDownloadedUpdate_Click(object sender, RoutedEventArgs e)
    {
        LaunchDownloadedInstaller(ViewModel.DownloadedInstallerPath);
    }

    private async void OnUpdateReadyForInstall(object? sender, string installerPath)
    {
        if (!IsLoaded || XamlRoot is null)
        {
            return;
        }

        var ver = ViewModel.LatestRelease?.LatestVersion ?? string.Empty;
        var verifyNote = ViewModel.UpdateSha256Verified
            ? "安装包已通过 SHA-256 完整性校验。"
            : "安装包已下载完成。";
        var dialog = new ContentDialog
        {
            Title = string.IsNullOrEmpty(ver) ? "更新已就绪" : $"新版本 v{ver} 已就绪",
            Content = $"{verifyNote}\n点击「立即安装并重启」将安全关闭当前 SwiftSub 并启动安装程序完成原地升级。",
            PrimaryButtonText = "立即安装并重启",
            CloseButtonText = "稍后安装",
            DefaultButton = ContentDialogButton.Primary,
            Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"],
        };

        if (await ThemeHelper.ShowDialogAsync(dialog, this) == ContentDialogResult.Primary)
        {
            LaunchDownloadedInstaller(installerPath);
        }
    }

    private void LaunchDownloadedInstaller(string? installerPath)
    {
        if (string.IsNullOrWhiteSpace(installerPath))
        {
            ViewModel.ErrorMessage = "没有找到可安装的更新包，请先下载更新。";
            return;
        }

        if (!App.Current.TryInstallDownloadedUpdateAndExit(installerPath, out var error))
        {
            ViewModel.ErrorMessage = error;
        }
    }
}
