namespace LoupixDeck.RemoteDeck.Tests;

/// <summary>A temporary directory that is removed with the test.</summary>
public sealed class TempDir : IDisposable
{
    private readonly string _path = Directory.CreateTempSubdirectory("remote-deck-").FullName;

    public string File(string name) => Path.Combine(_path, name);

    public void Dispose()
    {
        try { Directory.Delete(_path, true); }
        catch (IOException) { }
    }
}

/// <summary>A clock the test moves by hand.</summary>
public sealed class ManualTime : TimeProvider
{
    private DateTimeOffset _now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    public void Advance(TimeSpan by) => _now += by;

    public override DateTimeOffset GetUtcNow() => _now;
}
