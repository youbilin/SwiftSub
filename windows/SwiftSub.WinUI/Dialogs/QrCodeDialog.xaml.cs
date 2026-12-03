using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SwiftSub.ViewModels.Services;
using SwiftSub.WinUI.Services;

namespace SwiftSub.WinUI.Dialogs;

public sealed partial class QrCodeDialog : ContentDialog
{
    private readonly string _content;
    private readonly string _svg;
    private readonly string _suggestedName;
    private readonly IClipboardService _clipboard;
    private readonly IFileDialogService _fileDialog;

    public QrCodeDialog(
        string title,
        string content,
        string svg,
        bool showCredentialWarning,
        string suggestedFileName,
        IClipboardService clipboard,
        IFileDialogService fileDialog)
    {
        _content = content;
        _svg = svg;
        _suggestedName = suggestedFileName;
        _clipboard = clipboard;
        _fileDialog = fileDialog;

        InitializeComponent();
        Title = title;
        ContentBox.Text = content;
        SecurityWarningBar.Visibility = showCredentialWarning ? Visibility.Visible : Visibility.Collapsed;
        SecurityWarningBar.IsOpen = showCredentialWarning;
        Loaded += QrCodeDialog_Loaded;
    }

    private async void QrCodeDialog_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            QrImage.Source = await SvgRendererHelper.FromSvgStringAsync(_svg);
        }
        catch (Exception ex) when (ex is IOException or System.Runtime.InteropServices.COMException)
        {
            SecurityWarningBar.Severity = InfoBarSeverity.Error;
            SecurityWarningBar.Message = $"二维码渲染失败：{ex.Message}";
            SecurityWarningBar.Visibility = Visibility.Visible;
            SecurityWarningBar.IsOpen = true;
        }
    }

    private void ContentDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        _clipboard.SetText(_content);
    }

    private async void ContentDialog_SecondaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var deferral = args.GetDeferral();
        args.Cancel = true;
        try
        {
            var dest = await _fileDialog.PickSaveFileAsync(_suggestedName, "SVG 矢量图像", [".svg"]);
            if (!string.IsNullOrWhiteSpace(dest))
            {
                await File.WriteAllTextAsync(dest, _svg);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            SecurityWarningBar.Severity = InfoBarSeverity.Error;
            SecurityWarningBar.Message = $"导出 SVG 失败：{ex.Message}";
            SecurityWarningBar.Visibility = Visibility.Visible;
            SecurityWarningBar.IsOpen = true;
        }
        finally
        {
            deferral.Complete();
        }
    }
}
