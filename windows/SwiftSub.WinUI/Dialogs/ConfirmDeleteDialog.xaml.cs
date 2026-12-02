using Microsoft.UI.Xaml.Controls;

namespace SwiftSub.WinUI.Dialogs;

public sealed partial class ConfirmDeleteDialog : ContentDialog
{
    public ConfirmDeleteDialog(
        string itemName,
        string? title = null,
        string? message = null,
        string? warning = null)
    {
        InitializeComponent();
        if (!string.IsNullOrWhiteSpace(title))
        {
            Title = title;
        }

        MessageText.Text = string.IsNullOrWhiteSpace(message)
            ? $"确定要永久删除配置「{itemName}」吗？"
            : message;

        if (!string.IsNullOrWhiteSpace(warning))
        {
            WarningBar.Message = warning;
        }
    }
}
