using System.Diagnostics;
using LoupixDeck.PluginSdk;
using SkiaSharp;

namespace LoupixDeck.Services.Animation;

/// <summary>A still picture of a plugin's wallpaper, for previews. The counterpart of
/// <see cref="Utils.VideoPosterFrame"/>.</summary>
public static class PluginPosterFrame
{
    private const int Fps = 30;
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Runs the provider just long enough to get the first picture it draws, away from the calling thread.
    /// Null when it draws nothing in time, fails, or the token is cancelled. The caller owns the picture.
    /// </summary>
    public static Task<SKBitmap> RenderAsync(IWallpaperProvider provider, int width, int height, CancellationToken token) =>
        Task.Run(() => Render(provider, width, height, token), CancellationToken.None);

    private static async Task<SKBitmap> Render(IWallpaperProvider provider, int width, int height, CancellationToken token)
    {
        try
        {
            if (token.IsCancellationRequested || provider.CreateRenderer() is not { } renderer)
                return null;

            using PluginFrameStream stream = new(renderer, width, height, Fps, null);
            stream.Start();

            // The first read is the black frame the stream starts with.
            stream.Release(await stream.ReadFreshestAsync(token).ConfigureAwait(false));
            long start = Stopwatch.GetTimestamp();
            while (Stopwatch.GetElapsedTime(start) < Patience && !token.IsCancellationRequested)
            {
                VideoFrame frame = await stream.ReadFreshestAsync(token).ConfigureAwait(false);
                if (frame.Ended)
                    return null;
                if (frame.HasFrame && !frame.Repeat)
                    return FramePixels.ToBitmap(frame.Buffer, width, height);

                stream.Release(frame);
                await Task.Delay(10, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Nobody wants the picture any more.
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Wallpaper] no preview of '{provider.Id}': {ex.Message}");
        }

        return null;
    }
}
