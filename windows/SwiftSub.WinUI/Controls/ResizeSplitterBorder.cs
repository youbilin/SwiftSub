using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Controls;

namespace SwiftSub.WinUI.Controls;

/// <summary>
/// Interactive horizontal splitter container that exposes the native Windows EW resize cursor.
/// </summary>
public sealed partial class ResizeSplitterBorder : Grid
{
    public ResizeSplitterBorder()
    {
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);
    }
}
