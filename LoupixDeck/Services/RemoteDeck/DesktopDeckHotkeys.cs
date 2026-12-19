using System.Runtime.InteropServices;
using LoupixDeck.Services.Hotkeys;
using LoupixDeck.Services.Macros;
using LoupixDeck.Utils;

namespace LoupixDeck.Services.RemoteDeck;

/// <summary>
/// Shows and hides the desktop decks by their hotkeys, whichever window has the focus. Listens to the
/// keyboard only while a deck has a hotkey.
/// </summary>
public sealed partial class DesktopDeckHotkeys(IRemoteDeckService service, IDesktopDeckSwitch decks) : IDisposable
{
    private readonly HotkeyMatcher _matcher = new(IsHeld);

    // Never taken by the listener thread: stopping the listener waits for that thread.
    private readonly Lock _switching = new();
    private Dictionary<string, string> _applied = [];
    private IInputRecorder _listener;
    private bool _started;

    /// <summary>Begins listening and follows later changes of the hotkeys.</summary>
    public void Start()
    {
        lock (_switching)
        {
            if (_started || !HotkeyCombination.IsSupported)
                return;
            _started = true;
        }

        service.Changed += Apply;
        Apply();
    }

    public void Dispose()
    {
        service.Changed -= Apply;
        lock (_switching)
            StopListener();
    }

    /// <summary>Runs on every change of the devices, so it does nothing while the hotkeys are the same.</summary>
    private void Apply()
    {
        lock (_switching)
        {
            Dictionary<string, string> hotkeys = service.Devices
                .Where(static d => d is { IsDesktop: true, IsRemoved: false } && !string.IsNullOrEmpty(d.Hotkey))
                .ToDictionary(static d => d.Id, static d => d.Hotkey);
            if (hotkeys.Count == _applied.Count && !hotkeys.Except(_applied).Any())
                return;

            _applied = hotkeys;
            Dictionary<string, HotkeyCombination> parsed = [];
            foreach ((string id, string text) in hotkeys)
            {
                if (HotkeyCombination.Parse(text) is { } hotkey)
                    parsed[id] = hotkey;
                else
                    Console.WriteLine($"[DesktopDeck] The hotkey '{text}' cannot be used here.");
            }

            _matcher.Set(parsed);
            if (parsed.Count == 0)
                StopListener();
            else
                StartListener();
        }
    }

    /// <summary>Inside the lock.</summary>
    private void StartListener()
    {
        if (_listener == null)
        {
            _listener = OperatingSystem.IsWindows() ? new WindowsInputRecorder() : new LinuxInputRecorder();
            _listener.KeyRecorded += OnKey;
        }

        // Does nothing while it runs. On Linux it tries again when no keyboard could be read before.
        _listener.Start();
    }

    /// <summary>Inside the lock.</summary>
    private void StopListener()
    {
        if (_listener == null)
            return;

        _listener.KeyRecorded -= OnKey;
        _listener.Stop();
        _listener = null;
    }

    private void OnKey(object sender, RecordedKeyEventArgs e)
    {
        if (!e.IsDown)
        {
            _matcher.KeyUp(e.KeyName);
            return;
        }

        foreach (string id in _matcher.KeyDown(e.KeyName))
            decks.Toggle(id);
    }

    /// <summary>On Linux the listener reads the keyboard itself and misses nothing.</summary>
    private static bool IsHeld(string key)
    {
        if (!OperatingSystem.IsWindows() || !KeyNames.TryGetWindows(key, out int virtualKey, out _))
            return true;

        // Win has no code for both sides, unlike Ctrl, Shift and Alt.
        return GetAsyncKeyState(virtualKey) < 0 || (key == "win" && GetAsyncKeyState(VkRWin) < 0);
    }

    private const int VkRWin = 0x5C;

    [LibraryImport("user32.dll")]
    private static partial short GetAsyncKeyState(int vKey);
}
