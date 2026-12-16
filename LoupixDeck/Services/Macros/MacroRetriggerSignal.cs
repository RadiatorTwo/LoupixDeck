namespace LoupixDeck.Services.Macros;

/// <summary>
/// Counts how often a running macro was triggered again (#794). Presses are counted from the start
/// of the run, so one that arrives just before the macro reaches its wait is not lost, and each
/// press satisfies one test only.
/// </summary>
public sealed class MacroRetriggerSignal
{
    private readonly Lock _lock = new();
    private int _pending;
    private TaskCompletionSource _pressed = NewSource();

    /// <summary>Completed while at least one press has not been consumed.</summary>
    public Task Pressed
    {
        get
        {
            lock (_lock)
                return _pressed.Task;
        }
    }

    /// <summary>Records one press.</summary>
    public void Notify()
    {
        lock (_lock)
        {
            _pending++;
            _pressed.TrySetResult();
        }
    }

    /// <summary>Takes one press. Returns false when there is none.</summary>
    public bool TryConsume()
    {
        lock (_lock)
        {
            if (_pending == 0)
                return false;

            if (--_pending == 0)
                _pressed = NewSource();
            return true;
        }
    }

    // Asynchronous continuations: Notify() runs on the thread of the device event that triggered
    // the macro again, and the waiting macro must not continue on it.
    private static TaskCompletionSource NewSource() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
