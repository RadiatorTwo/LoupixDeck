using LoupixDeck.WaylandFocus.Sources;

namespace LoupixDeck.WaylandFocus.Tests;

/// <summary>
/// Compositor detection is environment-driven; the runtime directory is the one
/// input that can be present but unreadable, and both entry points must degrade
/// to "no compositor" instead of letting the IO error escape — DI registration
/// would otherwise take the whole app down at startup.
/// </summary>
public class CompositorDetectorTests
{
    [Fact]
    public void TryDetect_WhenRuntimeDirectoryIsMissing_ReturnsFalse()
    {
        using EnvScope scope = ClearedSession(("XDG_RUNTIME_DIR", "/nonexistent-loupixdeck-test"));

        Assert.False(CompositorDetector.TryDetect(out string? name));
        Assert.Null(name);
    }

    [Fact]
    public void Detect_WhenRuntimeDirectoryIsMissing_ThrowsNotSupported()
    {
        using EnvScope scope = ClearedSession(("XDG_RUNTIME_DIR", "/nonexistent-loupixdeck-test"));

        // The legacy contract holds: a detection problem surfaces as
        // NotSupportedException (which the monitor's degradation contract
        // handles), never as the underlying DirectoryNotFoundException.
        Assert.Throws<NotSupportedException>(() => CompositorDetector.Detect());
    }

    [Fact]
    public void TryDetect_OnPlasmaWayland_ReturnsKde()
    {
        using EnvScope scope = ClearedSession(
            ("WAYLAND_DISPLAY", "wayland-1"),
            ("XDG_CURRENT_DESKTOP", "KDE"));

        Assert.True(CompositorDetector.TryDetect(out string? name));
        Assert.Equal("kde", name);
        Assert.IsType<KwinFocusSource>(CompositorDetector.Create());
    }

    [Fact]
    public void TryDetect_OnPlasmaX11_DoesNotClaimKde()
    {
        using EnvScope scope = ClearedSession(("XDG_CURRENT_DESKTOP", "KDE"));

        Assert.False(CompositorDetector.TryDetect(out string? name));
        Assert.Null(name);
    }

    [Fact]
    public void TryDetect_HyprlandWinsOverAKdeDesktopVariable()
    {
        using EnvScope scope = ClearedSession(
            ("WAYLAND_DISPLAY", "wayland-1"),
            ("XDG_CURRENT_DESKTOP", "KDE"),
            ("HYPRLAND_INSTANCE_SIGNATURE", "abc"));

        Assert.True(CompositorDetector.TryDetect(out string? name));
        Assert.Equal("hyprland", name);
    }

    /// <summary>
    /// Clears the signals every supported compositor reads, then applies
    /// <paramref name="changes"/>. The developer machine may itself be one of
    /// those sessions, and a test that forgot a variable would detect it.
    /// </summary>
    private static EnvScope ClearedSession(params (string Name, string? Value)[] changes)
    {
        (string Name, string? Value)[] cleared =
        [
            ("NIRI_SOCKET", null),
            ("HYPRLAND_INSTANCE_SIGNATURE", null),
            ("SWAYSOCK", null),
            ("WAYLAND_DISPLAY", null),
            ("XDG_CURRENT_DESKTOP", null),
            ("XDG_SESSION_DESKTOP", null),
            ("KDE_FULL_SESSION", null),
            .. changes,
        ];
        return new EnvScope(cleared);
    }

    /// <summary>Sets the given variables for the test and restores them afterwards.</summary>
    private sealed class EnvScope : IDisposable
    {
        private readonly Dictionary<string, string?> _saved = new();

        public EnvScope(params (string Name, string? Value)[] changes)
        {
            foreach ((string name, string? value) in changes)
            {
                _saved[name] = Environment.GetEnvironmentVariable(name);
                Environment.SetEnvironmentVariable(name, value);
            }
        }

        public void Dispose()
        {
            foreach ((string name, string? value) in _saved)
                Environment.SetEnvironmentVariable(name, value);
        }
    }
}