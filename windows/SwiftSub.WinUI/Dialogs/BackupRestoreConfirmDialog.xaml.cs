using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SwiftSub.Native;
using SwiftSub.Native.Models;
using SwiftSub.WinUI.Helpers;

namespace SwiftSub.WinUI.Dialogs;

public sealed partial class BackupRestoreConfirmDialog : ContentDialog
{
    private readonly IEngineClient _engine;
    private readonly string _srcPath;

    public BackupPreview? StagedPreview { get; private set; }

    public BackupRestoreConfirmDialog(IEngineClient engine, string srcPath)
    {
        ArgumentNullException.ThrowIfNull(engine);
        _engine = engine;
        _srcPath = srcPath;
        InitializeComponent();

        FilePathText.Text = srcPath;
        TryInspect(passphrase: null, silentError: true);
    }

    private void InspectButton_Click(object sender, RoutedEventArgs e)
    {
        var pass = string.IsNullOrEmpty(PassphraseBox.Password) ? null : PassphraseBox.Password;
        TryInspect(pass, silentError: false);
    }

    private bool TryInspect(string? passphrase, bool silentError)
    {
        try
        {
            ThemeHelper.SetInfoBar(ErrorBar, null);
            var preview = _engine.InspectBackup(_srcPath, passphrase);
            PreviewBorder.Visibility = Visibility.Visible;
            PreviewSummaryText.Text =
                $"加密状态：{(preview.Encrypted ? "已加密 (ChaCha20/Argon2)" : "明文备份")}\n" +
                $"包含：{preview.Subscriptions} 个订阅源 · {preview.SavedConfigs} 份保存配置 · {preview.Templates} 个自定义模板";
            return true;
        }
        catch (SwiftSubEngineException ex)
        {
            if (!silentError)
            {
                ThemeHelper.SetInfoBar(ErrorBar, ex.Message);
            }
            return false;
        }
    }

    private void ContentDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        try
        {
            ThemeHelper.SetInfoBar(ErrorBar, null);
            var pass = string.IsNullOrEmpty(PassphraseBox.Password) ? null : PassphraseBox.Password;
            StagedPreview = _engine.StageBackupRestore(_srcPath, pass);
        }
        catch (SwiftSubEngineException ex)
        {
            ThemeHelper.SetInfoBar(ErrorBar, ex.Message);
            args.Cancel = true;
        }
    }
}
