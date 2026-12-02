namespace SwiftSub.ViewModels.Services;

public interface IClipboardService
{
    void SetText(string text);
    Task<string?> GetTextAsync();
}

public sealed class NullClipboardService : IClipboardService
{
    public string? LastCopiedText { get; private set; }
    public string? ClipboardContent { get; set; }

    public void SetText(string text) => LastCopiedText = text;
    public Task<string?> GetTextAsync() => Task.FromResult(ClipboardContent);
}
