using Microsoft.UI.Xaml.Controls;
using SwiftSub.ViewModels.Generator;
using SwiftSub.WinUI.Helpers;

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
        ThemeHelper.SetInfoBar(ErrorBar, null);
        var name = ConfigNameBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            ThemeHelper.SetInfoBar(ErrorBar, "请输入配置名称。");
            args.Cancel = true;
            return;
        }

        if (!_viewModel.SaveAsNew(name))
        {
            var err = _viewModel.ErrorMessage ?? "保存失败";
            _viewModel.ErrorMessage = null;
            ThemeHelper.SetInfoBar(ErrorBar, err);
            args.Cancel = true;
        }
    }
}
