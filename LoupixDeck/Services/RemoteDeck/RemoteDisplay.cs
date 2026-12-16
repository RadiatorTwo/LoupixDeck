namespace LoupixDeck.Services.RemoteDeck;

/// <summary>The pixels of a remote deck's display. Landscape is the same display turned by 90 degrees.</summary>
public readonly record struct RemoteDisplay(int ShortSide, int LongSide)
{
    public const int MinSide = 240;
    public const int MaxSide = 8192;

    /// <summary>Moving content is sent at most this large and scaled up by the client.</summary>
    private const int MaxFrameShortSide = 540;

    /// <summary>The display of a deck that has not reported one yet.</summary>
    public static RemoteDisplay Default { get; } = new(1080, 2400);

    /// <summary>The display with these sides in any order, or null when a side is missing or odd.</summary>
    public static RemoteDisplay? From(int? width, int? height) =>
        width is >= MinSide and <= MaxSide && height is >= MinSide and <= MaxSide
            ? new RemoteDisplay(Math.Min(width.Value, height.Value), Math.Max(width.Value, height.Value))
            : null;

    public (int Width, int Height) Size(bool landscape) => landscape ? (LongSide, ShortSide) : (ShortSide, LongSide);

    /// <summary>The size of a frame of moving content. Both sides are even, as video scalers want it.</summary>
    public (int Width, int Height) FrameSize(bool landscape)
    {
        int shortSide = Math.Min(ShortSide, MaxFrameShortSide) & ~1;
        int longSide = (int)Math.Round((double)LongSide * shortSide / ShortSide) & ~1;
        return landscape ? (longSide, shortSide) : (shortSide, longSide);
    }
}

/// <summary>A finished wallpaper. The id is made from the file, so equal ids mean equal pictures.</summary>
public sealed record EncodedWallpaper(ulong Id, byte[] Webp);

/// <summary>The wallpapers for both orientations of a display; null where there is none.</summary>
public sealed record RemoteWallpapers(RemoteDisplay Display, EncodedWallpaper Portrait, EncodedWallpaper Landscape);
