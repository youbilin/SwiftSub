using Microsoft.UI.Xaml.Controls;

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
        if (!string.Equals(PassphraseBox.Password, ConfirmPassphraseBox.Password, StringComparison.Ordinal))
        {
            ErrorBar.Message = "两次输入的加密口令不一致。";
            ErrorBar.IsOpen = true;
            args.Cancel = true;
        }
    }
}
