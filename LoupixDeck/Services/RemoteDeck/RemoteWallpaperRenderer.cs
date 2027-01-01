using System.IO.Hashing;
using LoupixDeck.Models;
using LoupixDeck.Utils;
using Newtonsoft.Json;
using SkiaSharp;

namespace LoupixDeck.Services.RemoteDeck;

/// <summary>
/// Makes the wallpapers of a remote deck that draws them behind its keys: the picture of a slot with all
/// its settings, at the size of the display and with the dim drawn in. Remembers the last ones, so going
/// back and forth between pages costs nothing.
/// </summary>
public sealed class RemoteWallpaperRenderer
{
    private const float WallpaperQuality = 92;
    private const float FrameQuality = 70;
    private const int RememberedWallpapers = 16;

    private readonly Lock _gate = new();

    // The newest one is last.
    private readonly List<(string Key, EncodedWallpaper Wallpaper)> _remembered = [];

    /// <summary>
    /// The slot whose background a page shows in an orientation. Landscape without one of its own takes
    /// the one of portrait and fills the screen with it.
    /// </summary>
    public static WallpaperSlot SlotFor(TouchButtonPage page, bool landscape) =>
        SlotFor(page?.MainWallpaper, page is { Geometry.HasOrientations: true } ? page.LandscapeWallpaper : null, landscape);

    /// <summary>
    /// The slot a deck shows. A deck without orientations, such as a desktop deck, has one wallpaper whose
    /// settings apply in any shape; the page decides nothing here, because it may belong to another deck.
    /// </summary>
    public static WallpaperSlot SlotFor(TouchButtonPage page, bool landscape, bool deckHasOrientations) =>
        deckHasOrientations ? SlotFor(page, landscape) : page?.MainWallpaper;

    /// <inheritdoc cref="SlotFor(TouchButtonPage, bool)"/>
    public static WallpaperSlot SlotFor(WallpaperSlot portrait, WallpaperSlot landscapeSlot, bool landscape)
    {
        if (!landscape)
            return portrait;
        if (landscapeSlot is { HasStill: true } or { HasMotion: true })
            return landscapeSlot;

        WallpaperSlot filling = portrait?.Clone();
        if (filling != null)
        {
            filling.ScalingOption = BitmapHelper.ScalingOption.Fill;
            filling.Scaling = 100;
            filling.PositionX = 0;
            filling.PositionY = 0;
        }

        return filling;
    }

    /// <summary>The finished picture of a slot, or null when it has none or its file is missing. The caller
    /// owns the result.</summary>
    public static SKBitmap Render(WallpaperSlot slot, int width, int height)
    {
        if (slot is not { HasStill: true })
            return null;

        // The slot keeps one baked size for good, which would be 10 MB per page at this size.
        WallpaperSlot copy = slot.Clone();
        try
        {
            if (BitmapHelper.GetOrBakeSlot(copy, width, height) is not { } baked)
                return null;

            SKBitmap result = new(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque));
            lock (SkiaRenderGate.Sync)
            {
                using SKCanvas canvas = new(result);
                canvas.Clear(SKColors.Black);
                canvas.DrawBitmap(baked, 0, 0, SKSamplingOptions.Default, paint: null);
                DrawDim(canvas, copy.Opacity, width, height);
            }

            return result;
        }
        finally
        {
            lock (SkiaRenderGate.Sync)
                copy.Baked?.Dispose();
        }
    }

    /// <summary>Draws the dim of a slot over the whole surface. Under the render gate.</summary>
    public static void DrawDim(SKCanvas canvas, double opacity, int width, int height)
    {
        if (opacity <= 0)
            return;

        using SKPaint dim = new() { Color = new SKColor(0, 0, 0, (byte)(255 * Math.Min(opacity, 1))) };
        canvas.DrawRect(SKRect.Create(width, height), dim);
    }

    /// <summary>A frame of moving content as WebP, or null when it cannot be encoded.</summary>
    public static byte[] EncodeFrame(SKBitmap frame) => Encode(frame, FrameQuality);

    /// <summary>The wallpaper of a slot, ready to be sent, or null when it has none.</summary>
    public EncodedWallpaper Get(WallpaperSlot slot, int width, int height)
    {
        if (slot is not { HasStill: true })
            return null;

        // The user may be dragging a slider: the key has to name exactly what is drawn.
        slot = slot.Clone();
        string key = $"{width}x{height} {JsonConvert.SerializeObject(slot)}";
        lock (_gate)
        {
            int known = _remembered.FindIndex(entry => entry.Key == key);
            if (known >= 0)
            {
                (string Key, EncodedWallpaper Wallpaper) entry = _remembered[known];
                _remembered.RemoveAt(known);
                _remembered.Add(entry);
                return entry.Wallpaper;
            }
        }

        using SKBitmap rendered = Render(slot, width, height);
        if (rendered == null || Encode(rendered, WallpaperQuality) is not { } webp)
            return null;

        EncodedWallpaper wallpaper = new(XxHash3.HashToUInt64(webp), webp);
        lock (_gate)
        {
            _remembered.Add((key, wallpaper));
            if (_remembered.Count > RememberedWallpapers)
                _remembered.RemoveAt(0);
        }

        return wallpaper;
    }

    private static byte[] Encode(SKBitmap bitmap, float quality)
    {
        using SKPixmap pixels = bitmap.PeekPixels();
        using SKData encoded = pixels?.Encode(new SKWebpEncoderOptions(SKWebpEncoderCompression.Lossy, quality));
        return encoded?.ToArray();
    }
}
