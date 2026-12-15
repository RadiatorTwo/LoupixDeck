namespace LoupixDeck.Services.RemoteDeck;

/// <summary>
/// Runs work in the background, never twice at a time. Requests during a run lead to exactly one more,
/// so the last run always starts after the last request.
/// </summary>
public sealed class LatestOnly(Func<Task> work)
{
    private readonly Lock _gate = new();
    private bool _running;
    private bool _again;

    public void Request()
    {
        lock (_gate)
        {
            if (_running)
            {
                _again = true;
                return;
            }

            _running = true;
        }

        _ = Task.Run(RunAsync);
    }

    private async Task RunAsync()
    {
        while (true)
        {
            try
            {
                await work();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[RemoteDeck] Background work failed: {ex.Message}");
            }

            lock (_gate)
            {
                if (!_again)
                {
                    _running = false;
                    return;
                }

                _again = false;
            }
        }
    }
}
