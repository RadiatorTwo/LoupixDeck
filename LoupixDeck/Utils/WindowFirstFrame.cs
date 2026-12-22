#if WINDOWS
using System.Runtime.InteropServices;
using Avalonia.Rendering.Composition;
using Avalonia.Rendering.Composition.Transport;
#endif
using Avalonia.Controls;

namespace LoupixDeck.Utils;

/// <summary>
/// Shows a window for the first time without its empty frame. Avalonia starts to draw only once the
/// window is on screen, and on Windows the content is transparent until then (issue #822). The window
/// is therefore cloaked: Windows treats it as shown, but it is not on screen yet. Elsewhere this is a
/// plain <see cref="Window.Show()"/>.
/// </summary>
internal static partial class WindowFirstFrame
{
    internal static void Show(Window window)
    {
#if WINDOWS
        IntPtr handle = window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        if (handle == IntPtr.Zero || !SetCloaked(handle, true))
        {
            window.Show();
            return;
        }

        try
        {
            window.Show();
        }
        catch
        {
            SetCloaked(handle, false);
            throw;
        }

        _ = UncloakWhenDrawnAsync(window, handle);
#else
        window.Show();
#endif
    }

#if WINDOWS
    // A window that cannot draw must still appear, or the app looks as if it did not react.
    private static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(2);

    private const int DwmwaCloak = 13;

    private static async Task UncloakWhenDrawnAsync(Window window, IntPtr handle)
    {
        try
        {
            CompositionBatch frame = ElementComposition.GetElementVisual(window)?.Compositor.RequestCompositionBatchCommitAsync();
            if (frame != null)
                await Task.WhenAny(frame.Rendered, Task.Delay(MaxWait)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Window] Could not wait for the first frame: {ex.Message}");
        }
        finally
        {
            SetCloaked(handle, false);
        }
    }

    private static bool SetCloaked(IntPtr handle, bool cloaked)
    {
        int value = cloaked ? 1 : 0;
        return DwmSetWindowAttribute(handle, DwmwaCloak, in value, sizeof(int)) >= 0;
    }

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(IntPtr window, int attribute, in int value, int size);
#endif
}