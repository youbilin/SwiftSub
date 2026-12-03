using Microsoft.UI.Xaml.Controls;
using SwiftSub.WinUI.Helpers;

namespace SwiftSub.WinUI.Dialogs;

public sealed partial class ExportBackupDialog : ContentDialog
{
    public string? Passphrase => string.IsNullOrEmpty(PassphraseBox.Password) ? null : PassphraseBox.Password;

    public ExportBackupDialog()
    {
        InitializeComponent();
    }

    private void ContentDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        ThemeHelper.SetInfoBar(ErrorBar, null);
        if (!string.Equals(PassphraseBox.Password, ConfirmPassphraseBox.Password, StringComparison.Ordinal))
        {
            ThemeHelper.SetInfoBar(ErrorBar, "两次输入的加密口令不一致。");
            args.Cancel = true;
        }
    }
}
