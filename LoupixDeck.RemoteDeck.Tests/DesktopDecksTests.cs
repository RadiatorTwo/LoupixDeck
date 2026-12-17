using System.Collections.Concurrent;
using LoupixDeck.Services.RemoteDeck;

namespace LoupixDeck.RemoteDeck.Tests;

/// <summary>Opening, closing and reconnecting desktop decks through the service, with its server off.</summary>
public sealed class DesktopDecksTests : IAsyncDisposable
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private readonly TempDir _dir = new();
    private readonly RemoteDeckService _service;

    public DesktopDecksTests() =>
        _service = new RemoteDeckService(_dir.File("remote-devices.json"), _dir.File("cert.pfx"),
            new RemoteDeckServerOptions { DetachDelay = TimeSpan.FromMinutes(5), Announce = false });

    public async ValueTask DisposeAsync()
    {
        await _service.DisposeAsync();
        _dir.Dispose();
    }

    private static async Task Eventually(Func<bool> condition)
    {
        using CancellationTokenSource timeout = new(Patience);
        while (!condition())
            await Task.Delay(10, timeout.Token);
    }

    /// <summary>The device as the file has it now.</summary>
    private RemoteDevice Stored(string id) =>
        new RemoteDeviceStore(_dir.File("remote-devices.json")).Devices.Single(d => d.Id == id);

    [Fact]
    public void WorksWithServerOff()
    {
        string id = _service.AddDesktopDeck("Desktop deck").Id;

        DesktopDeckClient client = _service.Desktop.Open(id);

        Assert.Equal(RemoteDeckState.Off, _service.State);
        Assert.Contains(id, _service.Links.AttachedIds);
        Assert.Same(_service.Links.Get(id), client.Link);
        Assert.Same(client, _service.Desktop.Open(id));
    }

    [Fact]
    public void OpenedDeckHasLayers()
    {
        string id = _service.AddDesktopDeck("Desktop deck").Id;

        Assert.True(_service.Desktop.Open(id).Link.Layered);
    }

    [Fact]
    public void ClosingDetachesAtOnce()
    {
        string id = _service.AddDesktopDeck("Desktop deck").Id;
        _service.Desktop.Open(id);

        _service.Desktop.Close(id);

        Assert.Empty(_service.Links.AttachedIds);
        Assert.False(Stored(id).Window.Open);
    }

    [Fact]
    public async Task ClosingReleasesHeldKey()
    {
        string id = _service.AddDesktopDeck("Desktop deck").Id;
        DesktopDeckClient client = _service.Desktop.Open(id);
        ConcurrentQueue<(int, bool)> keys = new();
        client.Link.Key += (index, down) => keys.Enqueue((index, down));

        client.Press(0, true);
        _service.Desktop.Close(id);

        await Eventually(() => keys.Count == 2);
        Assert.Equal([(0, true), (0, false)], keys);
    }

    [Fact]
    public void ShapeChangeReconnectsOpenDeck()
    {
        string id = _service.AddDesktopDeck("Desktop deck").Id;
        DesktopDeckClient first = _service.Desktop.Open(id);
        DesktopDeckClient replaced = null;
        _service.Desktop.ClientReplaced += (_, client) => replaced = client;

        _service.SetShape(id, new RemoteDeckShape(5, 2, 0));

        Assert.NotNull(replaced);
        Assert.NotSame(first, replaced);
        Assert.Same(_service.Links.Get(id), replaced.Link);
        Assert.Equal(new RemoteDeckShape(5, 2, 0), replaced.Link.Shape);
        Assert.Contains(id, _service.Links.AttachedIds);
    }

    [Fact]
    public void DesktopDeckHasOneOrientation()
    {
        string id = _service.AddDesktopDeck("Desktop deck").Id;

        Assert.False(_service.Links.Get(id).Geometry.HasOrientations);
        Assert.True(_service.Links.Get("phone").Geometry.HasOrientations);

        // Also with the link it gets for a new grid.
        _service.SetShape(id, new RemoteDeckShape(5, 2, 0));
        Assert.False(_service.Links.Get(id).Geometry.HasOrientations);
    }

    [Fact]
    public void ShapeChangeOfClosedDeckOpensNothing()
    {
        string id = _service.AddDesktopDeck("Desktop deck").Id;

        _service.SetShape(id, new RemoteDeckShape(5, 2, 0));

        Assert.Empty(_service.Links.AttachedIds);
    }

    [Fact]
    public void RemovingClosesOpenDeck()
    {
        string id = _service.AddDesktopDeck("Desktop deck").Id;
        _service.Desktop.Open(id);
        string removed = null;
        _service.Desktop.Removed += deviceId => removed = deviceId;

        _service.Remove(id);

        Assert.Equal(id, removed);
        Assert.Empty(_service.Links.AttachedIds);
        Assert.True(Stored(id).IsRemoved);
        Assert.Null(_service.Desktop.Open(id));
    }

    [Fact]
    public void RestoreOpensOnlyOpenOnes()
    {
        string open = _service.AddDesktopDeck("One").Id;
        string closed = _service.AddDesktopDeck("Two").Id;
        _service.SetDesktopWindow(closed, DesktopWindowState.Default with { Open = false });

        IReadOnlyList<string> restored = _service.Desktop.RestoreOpen();

        Assert.Equal([open], restored);
        Assert.Equal([open], _service.Links.AttachedIds);
    }

    [Fact]
    public async Task PhonesCannotBeOpened()
    {
        using TempDir dir = new();
        RemoteDevice phone = new RemoteDeviceStore(dir.File("remote-devices.json")).Pair("Phone", "android", null, out _);
        await using RemoteDeckService service = new(dir.File("remote-devices.json"), dir.File("cert.pfx"),
            new RemoteDeckServerOptions { Announce = false });
        Assert.Contains(service.Devices, d => d.Id == phone.Id);

        Assert.Null(service.Desktop.Open(phone.Id));
        Assert.Empty(service.Links.AttachedIds);
    }
}
