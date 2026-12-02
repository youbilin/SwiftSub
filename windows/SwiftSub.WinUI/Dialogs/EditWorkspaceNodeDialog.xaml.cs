using Microsoft.UI.Xaml.Controls;
using SwiftSub.Native.Models;
using SwiftSub.ViewModels.Generator;

namespace SwiftSub.WinUI.Dialogs;

public sealed partial class EditWorkspaceNodeDialog : ContentDialog
{
    private readonly GeneratorViewModel _viewModel;
    private readonly string _nodeKey;

    public EditWorkspaceNodeDialog(GeneratorViewModel viewModel, NodeEditDetail detail)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(detail);

        _viewModel = viewModel;
        _nodeKey = detail.Key;
        InitializeComponent();

        NameBox.Text = detail.Name;
        ProxyYamlBox.Text = detail.ProxyYaml;
    }

    private void ContentDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        try
        {
            ErrorBar.IsOpen = false;
            _viewModel.SaveNodeEdit(_nodeKey, NameBox.Text.Trim(), ProxyYamlBox.Text);
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorBar.Message = ex.Message;
            ErrorBar.IsOpen = true;
            args.Cancel = true;
        }
    }
}
