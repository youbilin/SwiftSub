namespace SwiftSub.ViewModels.Services;

/// <summary>
/// Marshals actions from Rust background callback threads onto the UI thread without blocking.
/// </summary>
public interface IDispatcherService
{
    bool TryEnqueue(Action action);
}

/// <summary>
/// Synchronous inline dispatcher for unit tests where no UI thread exists.
/// </summary>
public sealed class ImmediateDispatcherService : IDispatcherService
{
    public bool TryEnqueue(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        action();
        return true;
    }
}
