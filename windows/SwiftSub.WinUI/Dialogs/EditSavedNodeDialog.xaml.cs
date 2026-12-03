using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SwiftSub.Native.Models;
using SwiftSub.ViewModels.Configs;
using SwiftSub.WinUI.Helpers;

namespace SwiftSub.WinUI.Dialogs;

public sealed partial class EditSavedNodeDialog : ContentDialog
{
    private readonly SavedConfigEditorViewModel _viewModel;
    private readonly SavedDocNode _node;

    public EditSavedNodeDialog(SavedConfigEditorViewModel viewModel, SavedDocNode node)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(node);

        _viewModel = viewModel;
        _node = node;
        InitializeComponent();

        Title = $"编辑节点 · {node.Name} ({node.Protocol})";
        NameBox.Text = node.Name;
        ServerBox.Text = node.Server;
        PortBox.Text = node.Port?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;

        // Protocols without explicit server/port (e.g. wireguard with peers) hide empty server/port fields
        if (string.IsNullOrWhiteSpace(node.Server) && node.Port is null)
        {
            ServerBox.Visibility = Visibility.Collapsed;
            PortBox.Visibility = Visibility.Collapsed;
        }
    }

    private void ContentDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        ThemeHelper.SetInfoBar(ErrorBar, null);
        var newName = NameBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(newName))
        {
            ThemeHelper.SetInfoBar(ErrorBar, "节点名称不能为空。");
            args.Cancel = true;
            return;
        }

        ushort? port = null;
        var portText = PortBox.Text.Trim();
        if (!string.IsNullOrEmpty(portText))
        {
            if (!ushort.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) || parsed == 0)
            {
                ThemeHelper.SetInfoBar(ErrorBar, "端口必须是 1–65535 之间的整数。");
                args.Cancel = true;
                return;
            }

            port = parsed;
        }

        if (!_viewModel.Mutate(new SavedEditorAction.EditNode(_node.Name, newName, ServerBox.Text.Trim(), port)))
        {
            var err = _viewModel.ErrorMessage ?? "更新节点失败";
            _viewModel.ErrorMessage = null;
            ThemeHelper.SetInfoBar(ErrorBar, err);
            args.Cancel = true;
        }
    }
}
