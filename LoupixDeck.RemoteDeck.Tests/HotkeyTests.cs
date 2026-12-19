using LoupixDeck.Services.Hotkeys;
using LoupixDeck.Services.RemoteDeck;

namespace LoupixDeck.RemoteDeck.Tests;

/// <summary>The hotkeys that show and hide desktop decks (issue #805).</summary>
public sealed class HotkeyTests
{
    private static HotkeyMatcher Matcher(Func<string, bool> isHeld, params string[] hotkeys)
    {
        HotkeyMatcher matcher = new(isHeld);
        matcher.Set(hotkeys.ToDictionary(static h => h, static h => HotkeyCombination.Parse(h)));
        return matcher;
    }

    [Theory]
    [InlineData("Ctrl+Alt+D", true)]
    [InlineData("Win+PageUp", true)]
    [InlineData("F9", true)]
    [InlineData("Shift+F9", true)]
    [InlineData("Ctrl+Escape", true)]
    [InlineData("D", false)]
    [InlineData("Shift+D", false)]
    [InlineData("Ctrl+Alt", false)]
    [InlineData("Ctrl+NoSuchKey", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void ParsesOnlyUsableCombinations(string text, bool usable)
    {
        if (HotkeyCombination.IsSupported)
            Assert.Equal(usable, HotkeyCombination.Parse(text) != null);
    }

    [Fact]
    public void FiresOncePerPress()
    {
        HotkeyMatcher matcher = Matcher(static _ => true, "Ctrl+Alt+D");

        Assert.Empty(matcher.KeyDown("RCtrl"));
        Assert.Empty(matcher.KeyDown("Alt"));
        Assert.Equal(["Ctrl+Alt+D"], matcher.KeyDown("D"));
        Assert.Empty(matcher.KeyDown("D"));
        matcher.KeyUp("D");
        Assert.Equal(["Ctrl+Alt+D"], matcher.KeyDown("D"));
    }

    [Fact]
    public void AnotherModifierIsAnotherHotkey()
    {
        HotkeyMatcher matcher = Matcher(static _ => true, "Ctrl+1", "Ctrl+Shift+1");

        matcher.KeyDown("Ctrl");
        matcher.KeyDown("Shift");

        Assert.Equal(["Ctrl+Shift+1"], matcher.KeyDown("1"));
    }

    [Fact]
    public void KeyWhoseReleaseWasMissedDoesNotCount()
    {
        HashSet<string> held = ["win"];
        HotkeyMatcher matcher = Matcher(held.Contains, "F9", "Win+F9");
        matcher.KeyDown("Win");

        held.Clear();

        Assert.Equal(["F9"], matcher.KeyDown("F9"));
    }

    [Fact]
    public void HotkeyIsStoredForDesktopDecksOnly()
    {
        using TempDir dir = new();
        string path = dir.File("remote-devices.json");
        RemoteDeviceStore store = new(path);
        string deck = store.AddDesktop("Desk").Id;
        string phone = store.Pair("Phone", "android", null, out _).Id;

        store.SetHotkey(deck, "Ctrl+Alt+D");
        store.SetHotkey(phone, "Ctrl+Alt+P");
        // Moving the window must not lose it.
        store.SetWindow(deck, DesktopWindowState.Default with { X = 5 });

        RemoteDeviceStore reloaded = new(path);
        Assert.Equal("Ctrl+Alt+D", reloaded.Devices.Single(d => d.Id == deck).Hotkey);
        Assert.Null(reloaded.Devices.Single(d => d.Id == phone).Hotkey);

        reloaded.SetHotkey(deck, null);
        Assert.Null(new RemoteDeviceStore(path).Devices.Single(d => d.Id == deck).Hotkey);
        Assert.DoesNotContain("hotkey", File.ReadAllText(path));
    }
}
