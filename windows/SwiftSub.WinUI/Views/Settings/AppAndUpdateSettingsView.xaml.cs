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
            ViewModel.Load();
            _lastSavedMihomoPath = ViewModel.MihomoBinaryPath;
            RebuildLanCombo();
        };
        Unloaded += (_, _) => ViewModel.LanInterfaces.CollectionChanged -= OnLanInterfacesChanged;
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

    private void OpenReleaseUrl_Click(object sender, RoutedEventArgs e)
    {
        if (!ThemeHelper.TryLaunchExternalUrl(ViewModel.LatestRelease?.ReleaseUrl))
        {
            ViewModel.ErrorMessage = "无法打开更新发布页面，请手动访问 GitHub Releases。";
        }
    }
}
