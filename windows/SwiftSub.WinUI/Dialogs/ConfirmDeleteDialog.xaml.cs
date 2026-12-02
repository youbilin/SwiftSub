using Microsoft.UI.Xaml.Controls;

namespace SwiftSub.WinUI.Dialogs;

public sealed partial class ConfirmDeleteDialog : ContentDialog
{
    public ConfirmDeleteDialog(string configName)
    {
        InitializeComponent();
        MessageText.Text = $"确定要永久删除配置「{configName}」吗？";
    }
}
