using LoupixDeck.PluginSdk;

namespace LoupixDeck.Services.RemoteDeck;

/// <summary>What a dial shows and where its value comes from.</summary>
/// <param name="Dial">Tells one dial from another that takes its place, by equality.</param>
/// <param name="Label">The label, known without asking a plugin.</param>
/// <param name="Owner">Whoever reports the value. Null without one.</param>
/// <param name="Read">Asks for the value, which may take long. Null for a dial that has none.</param>
public sealed record DialSource(object Dial, string Label, string Owner, Func<AdjustmentValue?> Read);

/// <summary>
/// Shows labels at once and values as they come in. Each owner is asked in the background and for one
/// value at a time, so a slow plugin holds back its own values only.
/// </summary>
/// <param name="send">Takes the dials that may have changed. Must not block.</param>
public sealed class DialValueReader(Action<IReadOnlyList<DialValue>> send)
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, LatestOnly> _owners = [];
    private DialSource[] _sources = [];
    private DialValue[] _shown = [];

    /// <summary>Shows these dials and reads their values anew. A dial that was there before keeps its
    /// value until the new one is known.</summary>
    public void Show(IReadOnlyList<DialSource> sources)
    {
        lock (_gate)
        {
            _shown =
            [
                .. sources.Select((source, i) => source.Read != null && IsShown(i, source)
                    ? _shown[i] with { Label = source.Label }
                    : new DialValue(i, source.Label, null, null))
            ];
            _sources = [.. sources];
            send(_shown);

            foreach (string owner in sources.Where(static source => source.Read != null).Select(static source => source.Owner).Distinct())
            {
                if (!_owners.TryGetValue(owner, out LatestOnly reads))
                    _owners[owner] = reads = new LatestOnly(() => ReadValues(owner));
                reads.Request();
            }
        }
    }

    private Task ReadValues(string owner)
    {
        for (int i = 0; SourceAt(i) is { } source; i++)
        {
            if (source.Read == null || source.Owner != owner)
                continue;

            AdjustmentValue? value = null;
            try
            {
                value = source.Read();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Reading the value of dial {i} failed: {ex.Message}");
            }

            lock (_gate)
            {
                // Another dial may have taken the place meanwhile.
                if (!IsShown(i, source))
                    continue;

                _shown[i] = _shown[i] with { Value = value?.Normalized, Text = value?.Text };
                send([_shown[i]]);
            }
        }

        return Task.CompletedTask;
    }

    private DialSource SourceAt(int index)
    {
        lock (_gate)
            return index < _sources.Length ? _sources[index] : null;
    }

    private bool IsShown(int index, DialSource source) =>
        index < _sources.Length && Equals(_sources[index].Dial, source.Dial) && _sources[index].Owner == source.Owner;
}
