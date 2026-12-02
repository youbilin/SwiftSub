using System.Text;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;

namespace SwiftSub.WinUI.Services;

/// <summary>
/// Loads vector SVG strings (such as Rust-generated QR codes) into WinUI 3 <see cref="SvgImageSource"/>
/// for crisp rendering at any DPI scaling.
/// </summary>
public static class SvgRendererHelper
{
    public static async Task<SvgImageSource> FromSvgStringAsync(string svgContent)
    {
        ArgumentNullException.ThrowIfNull(svgContent);
        var source = new SvgImageSource();
        var bytes = Encoding.UTF8.GetBytes(svgContent);

        using var stream = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
        {
            writer.WriteBytes(bytes);
            await writer.StoreAsync();
            await writer.FlushAsync();
            writer.DetachStream();
        }

        stream.Seek(0);
        await source.SetSourceAsync(stream);
        return source;
    }
}
