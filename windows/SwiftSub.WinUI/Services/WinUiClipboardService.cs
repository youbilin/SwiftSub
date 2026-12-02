using SwiftSub.ViewModels.Services;
using Windows.ApplicationModel.DataTransfer;

namespace SwiftSub.WinUI.Services;

public sealed class WinUiClipboardService : IClipboardService
{
    public void SetText(string text)
    {
        var package = new DataPackage();
        package.SetText(text ?? string.Empty);
        Clipboard.SetContent(package);
        Clipboard.Flush();
    }

    public async Task<string?> GetTextAsync()
    {
        try
        {
            var view = Clipboard.GetContent();
            if (view.Contains(StandardDataFormats.Text))
            {
                return await view.GetTextAsync();
            }
        }
        catch (System.Runtime.InteropServices.COMException)
        {
        }

        return null;
    }
}
