using Microsoft.UI.Dispatching;
using SwiftSub.ViewModels.Services;

namespace SwiftSub.WinUI.Services;

/// <summary>
/// WinUI 3 <see cref="IDispatcherService"/> backed by <see cref="DispatcherQueue.TryEnqueue(DispatcherQueueHandler)"/>.
/// Safe to invoke from Rust native background threads without blocking.
/// </summary>
public sealed class WinUiDispatcherService : IDispatcherService
{
    private DispatcherQueue? _queue;

    public void Attach(DispatcherQueue queue)
    {
        _queue = queue ?? throw new ArgumentNullException(nameof(queue));
    }

    public bool TryEnqueue(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var queue = _queue;
        if (queue is null)
        {
            return false;
        }

        if (queue.HasThreadAccess)
        {
            action();
            return true;
        }

        return queue.TryEnqueue(() => action());
    }
}
