namespace SwiftSub.WinUI.Shell;

/// <summary>
/// Implemented by top-level pages that participate in <see cref="MainWindow"/> global shortcut routing
/// (<c>Ctrl+S</c>, <c>Ctrl+Z</c>, <c>Ctrl+Y</c>, <c>Ctrl+F</c>, <c>Esc</c>).
/// </summary>
public interface IShortcutHandlerPage
{
    bool HandleSaveShortcut() => false;
    bool HandleUndoShortcut() => false;
    bool HandleRedoShortcut() => false;
    bool HandleFindShortcut() => false;
    bool HandleEscapeShortcut() => false;
}
