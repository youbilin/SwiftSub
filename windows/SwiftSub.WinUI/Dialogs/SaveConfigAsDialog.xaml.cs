using Microsoft.UI.Xaml.Controls;
using SwiftSub.ViewModels.Generator;

namespace SwiftSub.WinUI.Dialogs;

public sealed partial class SaveConfigAsDialog : ContentDialog
{
    private readonly GeneratorViewModel _viewModel;

    public SaveConfigAsDialog(GeneratorViewModel viewModel, string suggestedName)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        _viewModel = viewModel;
        InitializeComponent();

        ConfigNameBox.Text = suggestedName;
        Loaded += (_, _) =>
        {
            ConfigNameBox.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
            ConfigNameBox.SelectAll();
        };
    }

    private void ContentDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var name = ConfigNameBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            ErrorBar.Message = "请输入配置名称。";
            ErrorBar.IsOpen = true;
            args.Cancel = true;
            return;
        }

        if (!_viewModel.SaveAsNew(name))
        {
            ErrorBar.Message = _viewModel.ErrorMessage ?? "保存失败";
            ErrorBar.IsOpen = true;
            args.Cancel = true;
        }
    }
}
