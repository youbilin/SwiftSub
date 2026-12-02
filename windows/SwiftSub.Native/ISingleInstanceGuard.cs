namespace SwiftSub.Native;

/// <summary>
/// Represents an acquired per-data-directory single-instance mutex handle.
/// Disposing releases the native Windows mutex and wakeup event.
/// </summary>
public interface ISingleInstanceGuard : IDisposable
{
    /// <summary>
    /// Non-blocking poll checking whether another instance requested window activation.
    /// Automatically resets the wakeup signal after returning <see langword="true"/>.
    /// </summary>
    bool PollWakeup();
}
