using System.Text.Json.Serialization;

namespace LoupixDeck.Services.RemoteDeck;

/// <summary>The edge of the screen a desktop deck is docked to.</summary>
public enum DeckDock
{
    None,
    Top,
    Bottom,
    Left,
    Right
}

/// <summary>Where the window of a desktop deck was and how it behaves.</summary>
/// <param name="X">Left edge in screen pixels; null before it was first placed.</param>
/// <param name="Y">Top edge in screen pixels; null before it was first placed.</param>
/// <param name="Width">Width in screen pixels; null for the default size.</param>
/// <param name="Height">Height in screen pixels; null for the default size.</param>
/// <param name="Topmost">The window stays above other windows.</param>
/// <param name="Frameless">The window has no title bar and border.</param>
/// <param name="Open">The window was open when the app last ended, so it opens again at the next start.</param>
public sealed record DesktopWindowState(double? X, double? Y, double? Width, double? Height, bool Topmost, bool Frameless, bool Open)
{
    /// <summary>A new deck: placed by the app, above other windows, without a frame, open.</summary>
    public static DesktopWindowState Default { get; } = new(null, null, null, null, true, true, true);

    /// <summary>The edge the window is docked to, by name; null when it is not docked. The place and size
    /// above stay those of the free window. A string, because an unknown value of an enum would make the
    /// whole file unreadable.</summary>
    public string Dock { get; init; }

    /// <summary>Height in screen pixels while docked to the top or bottom; null for the default.</summary>
    public double? DockHeight { get; init; }

    /// <summary>Width in screen pixels while docked to the left or right; null for the default.</summary>
    public double? DockWidth { get; init; }

    /// <summary>The docked window lies over other windows instead of making room for itself.</summary>
    public bool DockOverlay { get; init; }

    /// <summary>The docked window is out of sight until the pointer is at the edge of the screen. It makes
    /// no room for itself then.</summary>
    public bool DockAutoHide { get; init; }

    [JsonIgnore]
    public DeckDock DockEdge
    {
        get => Enum.TryParse(Dock, true, out DeckDock edge) && Enum.IsDefined(edge) ? edge : DeckDock.None;
        init => Dock = value == DeckDock.None ? null : value.ToString().ToLowerInvariant();
    }
}
