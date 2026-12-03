// New code for LoupixDeck (MIT).
// A package icon is a file the plugin already shipped. Rendering it here does not copy the GPL host.

using SkiaSharp;
using Svg.Skia;

namespace LoupixDeck.Services.LoupedeckPlugins;

/// <summary>The picture a Loupedeck package ships for one action, as PNG bytes.</summary>
public static class LoupedeckPluginIcon
{
    private const int Pixels = 240;
    private static readonly object Gate = new();
    private static readonly Dictionary<string, byte[]> Cache = new(StringComparer.Ordinal);

    public static bool HasPackageIcon(string pluginDirectory, string action) =>
        Source(pluginDirectory, action) != null;

    public static byte[] ForPackage(string pluginDirectory, string action)
    {
        var path = Source(pluginDirectory, action);
        if (path == null)
            return null;
        lock (Gate)
        {
            if (Cache.TryGetValue(path, out var cached))
                return cached;
        }
        var png = path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)
            ? FromSvgFile(path)
            : File.ReadAllBytes(path);
        if (png == null || png.Length == 0)
            return null;
        lock (Gate)
            Cache[path] = png;
        return png;
    }

    /// <summary>Package file for an action. A <c>Class|value</c> name looks for <c>Class___value</c>, then the class.</summary>
    public static string Source(string pluginDirectory, string action)
    {
        if (string.IsNullOrEmpty(pluginDirectory) || string.IsNullOrEmpty(action))
            return null;
        var bar = action.IndexOf('|');
        var names = bar < 0
            ? new[] { action }
            : new[] { action[..bar] + "___" + action[(bar + 1)..], action[..bar] };
        foreach (var name in names)
        {
            foreach (var folder in new[] { "actionicons", "actionsymbols" })
            {
                foreach (var ext in new[] { ".svg", ".png" })
                {
                    var path = Path.Combine(pluginDirectory, folder, name + ext);
                    if (File.Exists(path))
                        return path;
                }
            }
        }
        return null;
    }

    private static byte[] FromSvgFile(string path)
    {
        var svg = SKSvg.CreateFromFile(path);
        var picture = svg?.Picture;
        if (picture == null || picture.CullRect.Width <= 0 || picture.CullRect.Height <= 0)
            return null;
        using var bitmap = new SKBitmap(Pixels, Pixels);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Transparent);
        var fit = Math.Min(Pixels / picture.CullRect.Width, Pixels / picture.CullRect.Height);
        canvas.Scale(fit);
        canvas.DrawPicture(picture);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data?.ToArray();
    }
}
