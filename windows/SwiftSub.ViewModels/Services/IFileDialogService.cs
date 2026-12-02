namespace SwiftSub.ViewModels.Services;

public interface IFileDialogService
{
    Task<string?> PickOpenFileAsync(IReadOnlyList<string> fileTypeFilters);
    Task<string?> PickSaveFileAsync(string suggestedFileName, string filterLabel, IReadOnlyList<string> extensions);
}

public sealed class NullFileDialogService : IFileDialogService
{
    public string? NextOpenPath { get; set; }
    public string? NextSavePath { get; set; }

    public Task<string?> PickOpenFileAsync(IReadOnlyList<string> fileTypeFilters) =>
        Task.FromResult(NextOpenPath);

    public Task<string?> PickSaveFileAsync(string suggestedFileName, string filterLabel, IReadOnlyList<string> extensions) =>
        Task.FromResult(NextSavePath);
}
