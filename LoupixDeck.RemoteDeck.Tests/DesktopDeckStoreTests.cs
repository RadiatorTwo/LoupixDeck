using LoupixDeck.Services.RemoteDeck;

namespace LoupixDeck.RemoteDeck.Tests;

/// <summary>Desktop decks in <c>remote-devices.json</c>.</summary>
public sealed class DesktopDeckStoreTests : IDisposable
{
    private readonly TempDir _dir = new();

    private string StorePath => _dir.File("remote-devices.json");

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void NewDeckHasNoFrameAndAnOldOneKeepsIts()
    {
        using TempDir dir = new();
        string path = dir.File("remote-devices.json");
        string id = new RemoteDeviceStore(path).AddDesktop("Desk").Id;
        Assert.True(new RemoteDeviceStore(path).Devices.Single().Window.Frameless);

        // As 1.78 wrote it for a deck that nobody had changed.
        string json = File.ReadAllText(path);
        Assert.Contains("\"frameless\": true", json);
        File.WriteAllText(path, json.Replace("\"frameless\": true", "\"frameless\": false"));
        RemoteDevice old = new RemoteDeviceStore(path).Devices.Single();
        Assert.Equal((id, false), (old.Id, old.Window.Frameless));
    }

    [Fact]
    public void AddDesktopPersistsKindAndDefaultWindow()
    {
        RemoteDevice added = new RemoteDeviceStore(StorePath).AddDesktop("Desktop deck");

        RemoteDevice reloaded = new RemoteDeviceStore(StorePath).Devices.Single();
        Assert.Equal(added.Id, reloaded.Id);
        Assert.Equal("Desktop deck", reloaded.Name);
        Assert.True(reloaded.IsDesktop);
        Assert.False(reloaded.IsRemoved);
        Assert.Equal(DesktopWindowState.Default, reloaded.Window);
        Assert.True(reloaded.Window.Topmost);
        // Older versions show a device without one as connected.
        Assert.NotNull(reloaded.LastSeen);
    }

    [Fact]
    public void DesktopDeckNeverAuthenticates()
    {
        RemoteDeviceStore store = new(StorePath);
        RemoteDevice desktop = store.AddDesktop("Desktop deck");

        Assert.Null(store.Authenticate(desktop.Id, "-"));
        Assert.Null(store.Authenticate(desktop.Id, ""));
        Assert.Null(store.Authenticate(desktop.Id, null));
    }

    [Fact]
    public void PairingCannotTakeOverDesktopDeck()
    {
        RemoteDeviceStore store = new(StorePath);
        RemoteDevice desktop = store.AddDesktop("Desktop deck");

        RemoteDevice phone = store.Pair("Phone", "android", desktop.Id, out string token);

        Assert.NotEqual(desktop.Id, phone.Id);
        Assert.True(store.Devices.Single(d => d.Id == desktop.Id).IsDesktop);
        Assert.NotNull(store.Authenticate(phone.Id, token));
    }

    [Fact]
    public void PairingNeverStoresDesktopKind()
    {
        RemoteDeviceStore store = new(StorePath);

        RemoteDevice phone = store.Pair("Phone", RemoteDeviceStore.DesktopKind, null, out string token);

        RemoteDevice reloaded = new RemoteDeviceStore(StorePath).Devices.Single();
        Assert.False(reloaded.IsDesktop);
        Assert.Null(reloaded.Window);
        Assert.NotNull(store.Authenticate(phone.Id, token));
    }

    [Fact]
    public void SetWindowRoundTrips()
    {
        RemoteDeviceStore store = new(StorePath);
        RemoteDevice desktop = store.AddDesktop("Desktop deck");
        DesktopWindowState window = new(10, 20, 400, 300, false, true, false);

        store.SetWindow(desktop.Id, window);

        Assert.Equal(window, new RemoteDeviceStore(StorePath).Devices.Single().Window);
    }

    [Fact]
    public void PhonesHaveNoWindow()
    {
        RemoteDeviceStore store = new(StorePath);
        RemoteDevice phone = store.Pair("Phone", "android", null, out _);

        store.SetWindow(phone.Id, DesktopWindowState.Default);

        RemoteDevice reloaded = new RemoteDeviceStore(StorePath).Devices.Single();
        Assert.False(reloaded.IsDesktop);
        Assert.Null(reloaded.Window);
    }

    [Fact]
    public void OldFileWithoutWindowLoads()
    {
        File.WriteAllText(StorePath, """
            {
              "hostId": "0123456789abcdef",
              "enabled": true,
              "port": 47815,
              "devices": [
                { "id": "aaaaaaaaaaaaaaaa", "name": "Pixel", "kind": "android", "tokenHash": "abc", "columns": 5, "rows": 3, "dials": 2 }
              ]
            }
            """);

        RemoteDeviceStore store = new(StorePath);

        RemoteDevice phone = store.Devices.Single();
        Assert.Equal(("aaaaaaaaaaaaaaaa", "Pixel", false, false), (phone.Id, phone.Name, phone.IsRemoved, phone.IsDesktop));
        Assert.Equal(new RemoteDeckShape(5, 3, 2), phone.Shape);
        Assert.Null(phone.Window);
        Assert.True(store.Enabled);
    }
}
