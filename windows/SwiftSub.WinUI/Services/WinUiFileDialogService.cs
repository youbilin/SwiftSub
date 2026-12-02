using Microsoft.UI.Xaml;
using SwiftSub.ViewModels.Services;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace SwiftSub.WinUI.Services;

/// <summary>
/// Unpackaged WinUI 3 file picker wrapper strictly calling <see cref="InitializeWithWindow.Initialize(object, nint)"/>.
/// </summary>
public sealed class WinUiFileDialogService : IFileDialogService
{
    private Window? _window;

    public void AttachWindow(Window window)
    {
        _window = window ?? throw new ArgumentNullException(nameof(window));
    }

    public async Task<string?> PickOpenFileAsync(IReadOnlyList<string> fileTypeFilters)
    {
        ArgumentNullException.ThrowIfNull(fileTypeFilters);
        var hwnd = RequireWindowHandle();

        var picker = new FileOpenPicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            ViewMode = PickerViewMode.List,
        };
        InitializeWithWindow.Initialize(picker, hwnd);

        if (fileTypeFilters.Count == 0)
        {
            picker.FileTypeFilter.Add("*");
        }
        else
        {
            foreach (var ext in fileTypeFilters)
            {
                picker.FileTypeFilter.Add(ext);
            }
        }

        var file = await picker.PickSingleFileAsync();
        return file?.Path;
    }

    public async Task<string?> PickSaveFileAsync(
        string suggestedFileName,
        string filterLabel,
        IReadOnlyList<string> extensions)
    {
        ArgumentNullException.ThrowIfNull(extensions);
        var hwnd = RequireWindowHandle();

        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            SuggestedFileName = suggestedFileName,
        };
        InitializeWithWindow.Initialize(picker, hwnd);

        picker.FileTypeChoices.Add(filterLabel, [.. extensions]);

        var file = await picker.PickSaveFileAsync();
        return file?.Path;
    }

    private nint RequireWindowHandle()
    {
        if (_window is null)
        {
            throw new InvalidOperationException("MainWindow has not been attached to WinUiFileDialogService.");
        }

        return WindowNative.GetWindowHandle(_window);
    }
}
