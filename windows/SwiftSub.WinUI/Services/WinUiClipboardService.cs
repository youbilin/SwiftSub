using System.Runtime.InteropServices;
using SwiftSub.ViewModels.Services;
using Windows.ApplicationModel.DataTransfer;

namespace SwiftSub.WinUI.Services;

public sealed class WinUiClipboardService : IClipboardService
{
    public void SetText(string text)
    {
        var value = text ?? string.Empty;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                var package = new DataPackage();
                package.SetText(value);
                Clipboard.SetContent(package);
                Clipboard.Flush();
                return;
            }
            catch (COMException) when (attempt < 2)
            {
                // Transient CLIPBRD_E_CANT_OPEN when another process briefly holds the clipboard.
                Thread.SpinWait(500);
            }
            catch (COMException)
            {
                return;
            }
        }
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
        catch (COMException)
        {
        }

        return null;
    }
}
