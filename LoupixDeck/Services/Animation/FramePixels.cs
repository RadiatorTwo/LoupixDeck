using System.Runtime.InteropServices;
using LoupixDeck.Utils;
using SkiaSharp;

namespace LoupixDeck.Services.Animation;

/// <summary>Turns pictures into raw BGRA frames and back.</summary>
internal static class FramePixels
{
    /// <summary>The picture as one opaque frame of its own size, or null without a picture.</summary>
    public static byte[] From(SKBitmap picture)
    {
        if (picture == null)
            return null;

        lock (SkiaRenderGate.Sync)
        {
            using SKBitmap frame = new(Info(picture.Width, picture.Height));
            using (SKCanvas canvas = new(frame))
            {
                canvas.Clear(SKColors.Black);
                canvas.DrawBitmap(picture, 0, 0, SKSamplingOptions.Default, paint: null);
            }

            byte[] pixels = new byte[picture.Width * picture.Height * 4];
            Marshal.Copy(frame.GetPixels(), pixels, 0, pixels.Length);
            return pixels;
        }
    }

    /// <summary>A picture of the frame. The caller owns it.</summary>
    public static SKBitmap ToBitmap(byte[] bgra, int width, int height)
    {
        lock (SkiaRenderGate.Sync)
        {
            SKBitmap picture = new(Info(width, height));
            Marshal.Copy(bgra, 0, picture.GetPixels(), width * height * 4);
            return picture;
        }
    }

    private static SKImageInfo Info(int width, int height) => new(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
}
