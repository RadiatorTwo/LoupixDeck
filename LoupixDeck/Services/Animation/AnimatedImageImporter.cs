using System.Diagnostics;
using LoupixDeck.Utils;

namespace LoupixDeck.Services.Animation;

/// <summary>
/// Imports an animated source file for use on a button and returns the stored asset relative path.
/// The decode-once contract (issue #121): GIF / animated WebP are stored verbatim (SkiaSharp reads
/// them directly — no ffmpeg). A video (MP4/MOV/…) is transcoded ONCE here, at import time, into a
/// small button-size looping GIF; runtime playback then only blits the pre-decoded frames, so no
/// ffmpeg process is ever spawned per button while the deck is running.
/// </summary>
public interface IAnimatedImageImporter
{
    /// <summary>True when video import is possible (ffmpeg on PATH). GIF/WebP import never needs it.</summary>
    bool IsVideoImportAvailable { get; }

    /// <summary>File extensions accepted as already-animated images (no transcode).</summary>
    IReadOnlyCollection<string> AnimatedImageExtensions { get; }

    /// <summary>File extensions accepted as video (transcoded once on import).</summary>
    IReadOnlyCollection<string> VideoExtensions { get; }

    /// <summary>
    /// Imports <paramref name="sourcePath"/> and returns the stored asset relative path
    /// (e.g. <c>assets/animations/&lt;hash&gt;.gif</c>), or null on failure / unsupported type /
    /// missing ffmpeg for a video. Runs the transcode (if any) on a background thread.
    /// <paramref name="targetWidth"/>/<paramref name="targetHeight"/> are the edited surface size
    /// (default 90×90 for a touch button; pass the strip's 60×270 for a side display). Aspect ratio
    /// is always preserved, never squashed. With <paramref name="fill"/> false (square button) the
    /// clip is fitted WITHIN the box (letterboxed). With <paramref name="fill"/> true (a tall side
    /// strip) the clip is scaled to the target HEIGHT keeping its full width — so it is stored at the
    /// strip's native vertical resolution (never shrunk to the 60px width). The whole clip is kept in
    /// the asset; the layer then fills the strip height and the surplus width is centre-clipped on
    /// screen. GIF/animated WebP are stored verbatim (already the author's chosen aspect/resolution).
    /// </summary>
    Task<string> ImportAsync(string sourcePath, int targetWidth = 90, int targetHeight = 90, bool fill = false);
}

/// <inheritdoc cref="IAnimatedImageImporter"/>
public sealed class AnimatedImageImporter : IAnimatedImageImporter
{
    private const string AnimationsSubFolder = "animations";

    // Default transcode box (a 90×90 touch button). The video is fitted WITHIN the box preserving
    // aspect (never padded to it), so callers pass the real surface (e.g. 60×270 for a side strip).
    private const int DefaultTargetSize = 90;
    // Cap frame rate and length so the imported GIF stays small and decodes to a bounded frame count.
    private const int ImportFps = 15;
    // A surface larger than a key (the wheel screen) keeps the clip's own frame rate up to this cap.
    private const int LargeSurfaceMaxFps = 30;
    private const int MaxSeconds = 10;

    private static readonly string[] _animatedImageExt = { ".gif", ".webp" };
    private static readonly string[] _videoExt = { ".mp4", ".mov", ".webm", ".mkv", ".avi", ".m4v", ".gifv" };

    private readonly IAssetService _assetService;

    public AnimatedImageImporter(IAssetService assetService)
    {
        _assetService = assetService;
    }

    public bool IsVideoImportAvailable => FfmpegDetector.IsAvailable();
    public IReadOnlyCollection<string> AnimatedImageExtensions => _animatedImageExt;
    public IReadOnlyCollection<string> VideoExtensions => _videoExt;

    public async Task<string> ImportAsync(string sourcePath, int targetWidth = DefaultTargetSize, int targetHeight = DefaultTargetSize, bool fill = false)
    {
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
            return null;

        var ext = Path.GetExtension(sourcePath).ToLowerInvariant();

        // Already an animated image SkiaSharp can read — store as-is, no ffmpeg.
        if (_animatedImageExt.Contains(ext))
            return _assetService.Import(sourcePath, AnimationsSubFolder);

        if (_videoExt.Contains(ext))
            return await ImportVideoAsync(sourcePath, targetWidth, targetHeight, fill).ConfigureAwait(false);

        // Unknown extension: try as a still/animated image SkiaSharp might still read.
        return _assetService.Import(sourcePath, AnimationsSubFolder);
    }

    private async Task<string> ImportVideoAsync(string sourcePath, int targetWidth, int targetHeight, bool fill)
    {
        if (!FfmpegDetector.IsAvailable())
        {
            Console.WriteLine("[AnimatedImport] ffmpeg not found on PATH — video import unavailable.");
            return null;
        }

        var tempGif = Path.Combine(Path.GetTempPath(),
            "loupix_anim_" + Guid.NewGuid().ToString("N") + ".gif");

        var w = Math.Max(1, targetWidth);
        var h = Math.Max(1, targetHeight);

        try
        {
            // Single transcode to a looping GIF; palettegen/paletteuse give acceptable quality.
            // Aspect ratio is always preserved. Two modes:
            //  • fill (tall side strip): scale to the target HEIGHT, width follows the aspect (-2 =
            //    auto, even). The whole clip is kept at the strip's native vertical resolution — NOT
            //    shrunk to the 60px width — so filling the strip height later never upscales into
            //    blocks. The layer centres it and the strip clips the surplus width.
            //  • letterbox (square button): fit WITHIN the box (decrease), nothing cropped.
            var geometry = fill
                ? $"scale=-2:{h}:flags=lanczos"
                : $"scale={w}:{h}:flags=lanczos:force_original_aspect_ratio=decrease";
            // A large surface (the 240x240 wheel screen) shows the coarse 128-colour bayer pattern;
            // give it the full palette and error-diffusion dithering. Key-sized clips keep the
            // small palette, which also keeps their GIFs small.
            var large = Math.Min(w, h) > DefaultTargetSize;
            var maxColors = large ? 256 : 128;
            var dither = large ? "sierra2_4a" : "bayer";
            string Args(bool keepSourceRate)
            {
                var rate = keepSourceRate ? string.Empty : $"fps={ImportFps},";
                var vf =
                    $"{rate}{geometry},split[s0][s1];" +
                    $"[s0]palettegen=max_colors={maxColors}[p];[s1][p]paletteuse=dither={dither}";
                var cap = keepSourceRate ? $"-fpsmax {LargeSurfaceMaxFps} " : string.Empty;
                return $"-hide_banner -loglevel error -t {MaxSeconds} -i \"{sourcePath}\" " +
                       $"{cap}-vf \"{vf}\" -loop 0 -y \"{tempGif}\"";
            }

            // -fpsmax needs a recent ffmpeg; an older one rejects it, so fall back to the fixed rate.
            var ok = await RunFfmpegAsync(Args(large)).ConfigureAwait(false);
            if ((!ok || !File.Exists(tempGif)) && large)
                ok = await RunFfmpegAsync(Args(false)).ConfigureAwait(false);
            if (!ok || !File.Exists(tempGif))
            {
                Console.WriteLine("[AnimatedImport] ffmpeg transcode failed.");
                return null;
            }

            return _assetService.Import(tempGif, AnimationsSubFolder);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[AnimatedImport] video import failed: {ex.Message}");
            return null;
        }
        finally
        {
            try { if (File.Exists(tempGif)) File.Delete(tempGif); } catch { /* best effort */ }
        }
    }

    private static async Task<bool> RunFfmpegAsync(string args)
    {
        Process process;
        try
        {
            process = Process.Start(new ProcessStartInfo
            {
                FileName = FfmpegDetector.FfmpegPath,
                Arguments = args,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[AnimatedImport] ffmpeg start failed: {ex.Message}");
            return false;
        }

        if (process == null) return false;

        // Drain stderr so the pipe never stalls the process.
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().ConfigureAwait(false);
        var err = await stderr.ConfigureAwait(false);

        if (process.ExitCode != 0 && !string.IsNullOrWhiteSpace(err))
            Console.WriteLine($"[AnimatedImport] ffmpeg: {err.Trim()}");

        var code = process.ExitCode;
        process.Dispose();
        return code == 0;
    }
}
