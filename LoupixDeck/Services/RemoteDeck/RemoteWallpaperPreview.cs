using LoupixDeck.Models;
using LoupixDeck.Utils;
using Newtonsoft.Json;
using SkiaSharp;

namespace LoupixDeck.Services.RemoteDeck;

/// <summary>
/// A small picture of what a remote deck shows for a slot, with all its settings. A clip is shown by its
/// first frame. Keeps the last picture, so asking again costs nothing while the slot stays the same.
/// For one thread.
/// </summary>
public sealed class RemoteWallpaperPreview : IDisposable
{
    private const int LongSide = 600;

    private string _key;
    private SKBitmap _shown;
    private (string Path, BitmapHelper.ScalingOption Scaling, int Width, int Height) _posterKey;
    private SKBitmap _poster;

    /// <summary>The picture, or null when the slot shows nothing. It belongs to this object and is gone with
    /// the next one.</summary>
    /// <param name="slot">The slot, as <see cref="RemoteWallpaperRenderer.SlotFor(TouchButtonPage, bool)"/> gives it.</param>
    /// <param name="display">The display of the deck.</param>
    /// <param name="landscape">Its orientation.</param>
    /// <param name="withClip">Whether to show the first frame of a clip. Reading it takes a while.</param>
    public SKBitmap Get(WallpaperSlot slot, RemoteDisplay display, bool landscape, bool withClip = true)
    {
        if (slot is not { HasStill: true } && !(withClip && slot is { HasVideo: true }))
        {
            Replace(null, null);
            return null;
        }

        (int width, int height) = display.Size(landscape);
        string key = $"{width}x{height} {JsonConvert.SerializeObject(slot)}";
        if (key == _key)
            return _shown;

        float scale = (float)LongSide / Math.Max(width, height);
        int previewWidth = (int)Math.Round(width * scale);
        int previewHeight = (int)Math.Round(height * scale);
        SKBitmap picture = withClip && slot.HasVideo ? RenderClip(slot, previewWidth, previewHeight) : null;

        picture ??= RenderStill(slot, width, height, previewWidth, previewHeight, scale);
        Replace(key, picture);
        return picture;
    }

    private static SKBitmap RenderStill(WallpaperSlot slot, int width, int height, int previewWidth, int previewHeight,
        float scale)
    {
        // Small at once where that looks the same, as this runs for every step of a slider.
        if (slot.HasFill || slot.ScalingOption is BitmapHelper.ScalingOption.Fit or BitmapHelper.ScalingOption.Fill
                or BitmapHelper.ScalingOption.Stretch)
        {
            WallpaperSlot small = slot.Clone();
            small.PositionX = (int)Math.Round(slot.PositionX * scale);
            small.PositionY = (int)Math.Round(slot.PositionY * scale);
            return RemoteWallpaperRenderer.Render(small, previewWidth, previewHeight);
        }

        // The others show the pixels of the picture, so it is made at the size of the display first.
        using SKBitmap full = RemoteWallpaperRenderer.Render(slot, width, height);
        return full == null ? null : Draw(full, previewWidth, previewHeight, 0);
    }

    private SKBitmap RenderClip(WallpaperSlot slot, int width, int height)
    {
        (string, BitmapHelper.ScalingOption, int, int) key = (slot.VideoPath, slot.ScalingOption, width, height);
        if (_posterKey != key)
        {
            _poster?.Dispose();
            _poster = VideoPosterFrame.Extract(slot.VideoPath, width, height, slot.ScalingOption);
            _posterKey = key;
        }

        return _poster == null ? null : Draw(_poster, width, height, slot.Opacity);
    }

    private static SKBitmap Draw(SKBitmap source, int width, int height, double opacity)
    {
        SKBitmap result = new(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque));
        lock (SkiaRenderGate.Sync)
        {
            using SKCanvas canvas = new(result);
            canvas.Clear(SKColors.Black);
            canvas.DrawBitmap(source, SKRect.Create(source.Width, source.Height), SKRect.Create(width, height),
                new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), paint: null);
            RemoteWallpaperRenderer.DrawDim(canvas, opacity, width, height);
        }

        return result;
    }

    private void Replace(string key, SKBitmap picture)
    {
        // Under the gate, because a copy of it may be in progress.
        lock (SkiaRenderGate.Sync)
            _shown?.Dispose();
        _key = key;
        _shown = picture;
    }

    public void Dispose()
    {
        Replace(null, null);
        _poster?.Dispose();
        _poster = null;
        _posterKey = default;
    }
}
