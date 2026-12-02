using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SwiftSub.Native.Models;
using SwiftSub.ViewModels.Services;

namespace SwiftSub.WinUI.Dialogs;

public sealed partial class GenerationPreviewDialog : ContentDialog
{
    private readonly GenerationPreview _preview;
    private readonly IClipboardService _clipboard;

    public GenerationPreviewDialog(GenerationPreview preview, IClipboardService clipboard)
    {
        ArgumentNullException.ThrowIfNull(preview);
        ArgumentNullException.ThrowIfNull(clipboard);

        _preview = preview;
        _clipboard = clipboard;
        InitializeComponent();

        StatsText.Text = $"{preview.ProxyCount} 个节点 · {preview.GroupCount} 个策略组 · {preview.RuleCount} 条规则 · {preview.Warnings.Count} 条提醒";
        if (preview.Warnings.Count > 0)
        {
            WarningsBar.Message = string.Join("；", preview.Warnings);
            WarningsBar.Visibility = Visibility.Visible;
            WarningsBar.IsOpen = true;
        }
        ContentBox.Text = preview.Yaml;
    }

    private void YamlTab_Click(object sender, RoutedEventArgs e)
    {
        YamlTabBtn.IsChecked = true;
        TraceTabBtn.IsChecked = false;
        ContentBox.Text = _preview.Yaml;
    }

    private void TraceTab_Click(object sender, RoutedEventArgs e)
    {
        YamlTabBtn.IsChecked = false;
        TraceTabBtn.IsChecked = true;
        ContentBox.Text = _preview.TraceJson;
    }

    private void ContentDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        _clipboard.SetText(_preview.Yaml);
    }
}
