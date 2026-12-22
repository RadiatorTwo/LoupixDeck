using Avalonia.Controls;
using Avalonia.Rendering.Composition;
using Avalonia.Rendering.Composition.Transport;
#if WINDOWS
using System.Runtime.InteropServices;
#endif

namespace LoupixDeck.Utils;

/// <summary>
/// Waits until what a window shows now has really reached the screen.
/// </summary>
/// <remarks>
/// Counting animation frames is not enough: they follow the refresh rate, and on a fast display
/// several of them pass before the render thread has drawn even one.
/// </remarks>
internal static partial class WindowFrames
{
    // A frame that never comes must not leave the caller waiting.
    private static readonly TimeSpan MaxWait = TimeSpan.FromMilliseconds(300);

    /// <summary>
    /// Runs <paramref name="action"/> on the UI thread once <paramref name="level"/> has drawn
    /// <paramref name="frames"/> more frames and the last of them is on screen. A window that also
    /// changes its size needs two: the first may still have the old one.
    /// </summary>
    internal static async void After(TopLevel level, int frames, Action action)
    {
        try
        {
            for (int i = 0; i < frames; i++)
            {
                CompositionBatch frame = ElementComposition.GetElementVisual(level)?.Compositor.RequestCompositionBatchCommitAsync();
                if (frame == null) break;
                await Task.WhenAny(frame.Rendered, Task.Delay(MaxWait));
            }

#if WINDOWS
            // Drawn is not shown yet: the desktop takes the frame over with its next pass, and a
            // pass that had already begun may have missed it.
            await Task.Run(static () =>
            {
                _ = DwmFlush();
                _ = DwmFlush();
            });
#endif
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Window] Could not wait for a frame: {ex.Message}");
        }

        action();
    }

#if WINDOWS
    [LibraryImport("dwmapi.dll")]
    private static partial int DwmFlush();
#endif
}