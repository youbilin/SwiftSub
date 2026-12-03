using Microsoft.UI.Xaml.Controls;
using SwiftSub.WinUI.Helpers;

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
        ThemeHelper.SetInfoBar(ErrorBar, null);
        if (string.IsNullOrWhiteSpace(CopyNameBox.Text))
        {
            ThemeHelper.SetInfoBar(ErrorBar, "请输入副本名称。");
            args.Cancel = true;
        }
    }
}
