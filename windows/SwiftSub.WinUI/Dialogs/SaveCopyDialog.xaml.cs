using Microsoft.UI.Xaml.Controls;

namespace SwiftSub.WinUI.Dialogs;

public sealed partial class SaveCopyDialog : ContentDialog
{
    public string CopyName => CopyNameBox.Text.Trim();

    public SaveCopyDialog(string originalName)
    {
        InitializeComponent();
        CopyNameBox.Text = $"{originalName} 副本";
        Loaded += (_, _) =>
        {
            CopyNameBox.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
            CopyNameBox.SelectAll();
        };
    }

    private void ContentDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        if (string.IsNullOrWhiteSpace(CopyNameBox.Text))
        {
            ErrorBar.Message = "请输入副本名称。";
            ErrorBar.IsOpen = true;
            args.Cancel = true;
        }
    }
}
