namespace LoupixDeck.Services.RemoteDeck;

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
}
