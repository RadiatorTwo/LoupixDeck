using System.Text;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using LoupixDeck.LoupedeckDevice;
using LoupixDeck.Models;
using LoupixDeck.Models.Layers;
using SkiaSharp;

namespace LoupixDeck.Utils;

public static class BitmapHelper
{
    /// <summary>
    /// Resolver used by the renderer to fetch an <see cref="SKBitmap"/> for a
    /// given relative asset path. Wired up at app startup so the static helper
    /// does not need to know about DI. Returns null if unresolved.
    /// </summary>
    public static Func<string, SKBitmap> AssetResolver { get; set; }

    /// <summary>
    /// Resolver for the pixel size of an asset without decoding it, wired up next to
    /// <see cref="AssetResolver"/>. Returns null if unresolved.
    /// </summary>
    public static Func<string, SKSizeI?> AssetSizeResolver { get; set; }

    /// <summary>Share of the key edge a pressed key's content keeps (issue #627).</summary>
    private const float PressedKeyScale = 0.85f;

    /// <summary>
    /// Draws a key like <see cref="RenderTouchButtonContent"/>, but shrunk towards the centre on
    /// black, the look of a physical button pushed down (issue #627). The content is drawn at
    /// the smaller size rather than scaled down from the finished key, so text, symbols and
    /// pictures stay sharp; the shrunk area sits on whole pixels so no edge is resampled.
    /// Nothing is published to the button. The caller owns the result.
    /// </summary>
    public static SKBitmap RenderPressedTouchButton(
        TouchButton touchButton,
        LoupedeckConfig config,
        int width,
        int height,
        SKRectI? wallpaperSource)
    {
        ArgumentNullException.ThrowIfNull(touchButton);

        var (wallpaperToUse, opacityToUse) = ResolveWallpaper(config);

        int innerWidth = (int)Math.Round(width * PressedKeyScale);
        int innerHeight = (int)Math.Round(height * PressedKeyScale);
        int left = (width - innerWidth) / 2;
        int top = (height - innerHeight) / 2;

        SKBitmap pressed = new(width, height);

        lock (SkiaRenderGate.Sync)
        {
            using SKCanvas canvas = new(pressed);
            canvas.Clear(SKColors.Black);

            // The background is painted with Clear, which ignores the matrix but keeps to the
            // clip, so the clip is what confines it to the shrunk area.
            canvas.ClipRect(SKRect.Create(left, top, innerWidth, innerHeight));
            canvas.Translate(left, top);
            canvas.Scale((float)innerWidth / width, (float)innerHeight / height);

            DrawTouchButtonContent(canvas, touchButton, wallpaperToUse, opacityToUse, wallpaperSource, width, height,
                ShowsFolderBadges(config), touchButton.ValueContext,
                DialLabelGeometry.KeyInsetFor(config, touchButton, width));
            DrawUnavailableOverlay(canvas, touchButton, width, height);
            DrawRunningIndicator(canvas, touchButton, width, height);
        }

        return pressed;
    }

    /// <summary>Family a text layer renders in when it names none.</summary>
    private const string DefaultTextFontFamily = "Liberation Sans";

    /// <summary>
    /// Cache of text typefaces keyed by (family, weight, slant). Previously a
    /// fresh <see cref="SKTypeface"/> was allocated on every text render, piling up
    /// native objects that the GC finalizer thread later freed concurrently with
    /// active Skia rendering — see <c>docs/CRASH_ANALYSIS_ACCESS_VIOLATION.md</c>
    /// (point 5). Typefaces are long-lived and intentionally never disposed.
    /// </summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<
        (string Family, SKFontStyleWeight Weight, SKFontStyleSlant Slant), SKTypeface> TypefaceCache = new();

    /// <summary>
    /// Typeface for <paramref name="fontFamily"/>; an empty family means
    /// <see cref="DefaultTextFontFamily"/>. A family that is not installed falls back to Skia's
    /// system default, as the default family already does where it is missing (Windows ships
    /// no Liberation Sans). Bold and italic survive that fallback, see <see cref="ResolveTypeface"/>.
    /// </summary>
    private static SKTypeface GetTextTypeface(bool bold, bool italic, string fontFamily = null)
    {
        var family = string.IsNullOrEmpty(fontFamily) ? DefaultTextFontFamily : fontFamily;
        var weight = bold ? SKFontStyleWeight.Bold : SKFontStyleWeight.Normal;
        var slant = italic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright;
        return TypefaceCache.GetOrAdd((family, weight, slant), key =>
            ResolveTypeface(key.Family, key.Weight, key.Slant));
    }

    /// <summary>
    /// Typeface for <paramref name="family"/> in the requested style. When the family is not
    /// installed, Skia's DirectWrite backend returns the system default face in its regular
    /// style only, dropping bold and italic. The style is then requested again from the
    /// family Skia fell back to, so the fallback face still honours it.
    /// </summary>
    internal static SKTypeface ResolveTypeface(string family, SKFontStyleWeight weight, SKFontStyleSlant slant)
    {
        SKTypeface typeface = SKTypeface.FromFamilyName(family, weight, SKFontStyleWidth.Normal, slant);
        if (typeface == null || string.Equals(typeface.FamilyName, family, StringComparison.OrdinalIgnoreCase))
            return typeface;

        return SKTypeface.FromFamilyName(typeface.FamilyName, weight, SKFontStyleWidth.Normal, slant) ?? typeface;
    }

    public enum ScalingOption
    {
        None, // Image shown as is in full resolution
        Fill, // The image fills the screen, the aspect ratio may be lost
        Fit, // The image is scaled to be completely visible, the aspect ratio is retained
        Stretch, // The image is distorted to fill the screen completely
        Tile, // The image is displayed several times next to each other/repeatedly
        Center, // The image is displayed centered without scaling
        //CropToFill // Like “Fill”, but with cropping instead of distortion
    }

    /// <summary>
    /// Renders an RGB device button as a realistic physical push-button: a dark,
    /// top-lit plastic body with a bevelled rim, and an inner LED ring (with a gap
    /// at the top-right) that glows softly in the assigned colour. The ring keeps a
    /// faint base glow even when the button colour is (near-)black so it stays
    /// visible in the "off" state. Drawn with SkiaSharp (for blur-based glow and
    /// gradient shading) and returned as an Avalonia <see cref="Bitmap"/> so the
    /// existing image bindings stay unchanged. <paramref name="legend"/> replaces the
    /// gapped ring with the marking printed on the device's button: 0 = ring with a
    /// centre dot, 1 and up = that digit; null keeps the generic ring.
    /// </summary>
    public static Bitmap RenderSimpleButtonImage(SimpleButton simpleButton, int width, int height,
        int? legend = null, float supersample = 2f, bool? lightTheme = null)
    {
        ArgumentNullException.ThrowIfNull(simpleButton);

        // Light/Dark plastic palette so the button body follows the app theme. Resolved here, on the
        // caller's thread: the preview recipe below runs off the UI thread, where the theme cannot be read.
        var light = lightTheme ?? IsLightTheme;

        // Supersample so the downscaled on-screen image has smooth edges. Every size below is a
        // multiple of ss, so a larger factor draws the same button at a higher resolution.
        var ss = supersample;
        var w = (int)Math.Round(width * ss);
        var h = (int)Math.Round(height * ss);

        // Unpremultiplied Bgra8888 matches the Avalonia Bitmap construction below
        // (AlphaFormat.Unpremul), avoiding dark fringes on the glow's soft edges.
        var info = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Unpremul);

        Bitmap result;

        // All Skia drawing happens under the shared render gate so it can never
        // overlap another render/convert on a different thread (see SkiaRenderGate /
        // docs/CRASH_ANALYSIS_ACCESS_VIOLATION.md, measure 1).
        lock (SkiaRenderGate.Sync)
        {
            using var surface = new SKBitmap(info);
            using (var canvas = new SKCanvas(surface))
            {
                canvas.Clear(SKColors.Transparent);

                var cx = w / 2f;
                var cy = h / 2f;

                // Leave room around the body for the seating shadow so its blurred,
                // downward-biased edge stays inside the bitmap instead of being clipped
                // at the canvas edge (obvious on a light background). The margin (9·ss)
                // matches the rotary knob so both seat with the same depth.
                var bodyRadius = (Math.Min(w, h) / 2f) - (9f * ss);

                // The bevel rim and glowing LED ring stay the same in both themes — the ring
                // colour is device state, not chrome.

                // 1. Seating shadow: soft dark blob slightly below the body so the
                //    button appears to sit in the panel.
                using (SKMaskFilter shadowBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 4f * ss))
                using (var shadow = new SKPaint
                       {
                           IsAntialias = true,
                           Color = new SKColor(0, 0, 0, (byte)(light ? 110 : 185)),
                           MaskFilter = shadowBlur
                       })
                {
                    canvas.DrawCircle(cx, cy + (3f * ss), bodyRadius, shadow);
                }

                // 2. Button body: a near-flat face. Only a slight vertical gradient so
                //    it reads as a flat disc rather than a domed bulge.
                SKColor[] bodyColors = light
                    ? [new SKColor(0xE2, 0xE2, 0xE2), new SKColor(0xD0, 0xD0, 0xD0)]
                    : [new SKColor(0x33, 0x33, 0x33), new SKColor(0x29, 0x29, 0x29)];
                using (var bodyShader = SKShader.CreateLinearGradient(
                           new SKPoint(cx, cy - bodyRadius),
                           new SKPoint(cx, cy + bodyRadius),
                           bodyColors,
                           [0f, 1f],
                           SKShaderTileMode.Clamp))
                using (var body = new SKPaint { IsAntialias = true, Shader = bodyShader })
                {
                    canvas.DrawCircle(cx, cy, bodyRadius, body);
                }

                // 3. Bevel rim: a thin bright top edge fading to a dark bottom edge.
                //    This alone gives the flat face just enough edge definition.
                var rimWidth = 1.5f * ss;
                using (var rimShader = SKShader.CreateLinearGradient(
                           new SKPoint(cx, cy - bodyRadius),
                           new SKPoint(cx, cy + bodyRadius),
                           [new SKColor(0xFF, 0xFF, 0xFF, 55), new SKColor(0x00, 0x00, 0x00, 110)],
                           [0f, 1f],
                           SKShaderTileMode.Clamp))
                using (var rim = new SKPaint
                       {
                           IsAntialias = true,
                           Style = SKPaintStyle.Stroke,
                           StrokeWidth = rimWidth,
                           Shader = rimShader
                       })
                {
                    canvas.DrawCircle(cx, cy, bodyRadius - (rimWidth / 2f), rim);
                }

                // 4. Glowing LED ring with a gap at the top-right, or the device's legend.
                SKColor ledColor = simpleButton.ButtonColor.ToSKColor();
                var glowColor = ResolveGlowColor(ledColor);
                // Lightened toward white the core reads as lit on a dark face but washes out on a
                // light one, so a lit button keeps its own colour there.
                var coreColor = light && IsLit(ledColor) ? glowColor : MixToWhite(glowColor, 0.45f);

                // The body face spans the 11 mm button; size the ring to a 5 mm diameter.
                var ringRadius = bodyRadius * (5f / 11f);
                var oval = new SKRect(cx - ringRadius, cy - ringRadius, cx + ringRadius, cy + ringRadius);

                // Skia angles: 0° = +x, positive = clockwise (y-down). Centre the
                // gap at the top-right (~ -45°) and sweep the remainder.
                const float gapAngle = 50f;
                const float startAngle = -45f + (gapAngle / 2f);
                const float sweepAngle = 360f - gapAngle;
                var coreWidth = 2.4f * ss;

                // A printed legend is a crisp marking on a dark face, so it glows far
                // less than the generic ring.
                var printed = legend != null;
                var dotRadius = 0f;

                using var ringBuilder = new SKPathBuilder();
                if (legend == 0)
                {
                    // Closed ring, smaller than the generic one, with a solid dot in the
                    // middle (filled separately below).
                    var printedRadius = bodyRadius * 0.36f;
                    ringBuilder.AddCircle(cx, cy, printedRadius);
                    dotRadius = printedRadius * 0.24f;
                }
                else if (legend is >= 1 and <= 8)
                {
                    AddLegendDigit(ringBuilder, legend.Value, cx, cy, bodyRadius * 0.44f);
                }
                else
                {
                    ringBuilder.AddArc(oval, startAngle, sweepAngle);
                }

                using var ringPath = ringBuilder.Detach();

                void DrawLegend(SKPaint paint)
                {
                    canvas.DrawPath(ringPath, paint);
                    if (dotRadius <= 0f) return;

                    // Same outer edge the stroke would give a dot of this radius.
                    var grow = (paint.StrokeWidth - coreWidth) / 2f;
                    paint.Style = SKPaintStyle.Fill;
                    canvas.DrawCircle(cx, cy, dotRadius + grow, paint);
                }

                // Wide soft halo.
                using (SKMaskFilter haloBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, (printed ? 2.5f : 4.5f) * ss))
                using (var halo = new SKPaint
                       {
                           IsAntialias = true,
                           Style = SKPaintStyle.Stroke,
                           StrokeWidth = coreWidth * (printed ? 2f : 3.2f),
                           StrokeCap = SKStrokeCap.Round,
                           StrokeJoin = SKStrokeJoin.Round,
                           Color = glowColor.WithAlpha((byte)(printed ? 45 : 110)),
                           MaskFilter = haloBlur
                       })
                {
                    DrawLegend(halo);
                }

                // Tighter inner glow.
                using (SKMaskFilter innerGlowBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, (printed ? 1f : 2f) * ss))
                using (var innerGlow = new SKPaint
                       {
                           IsAntialias = true,
                           Style = SKPaintStyle.Stroke,
                           StrokeWidth = coreWidth * (printed ? 1.3f : 1.8f),
                           StrokeCap = SKStrokeCap.Round,
                           StrokeJoin = SKStrokeJoin.Round,
                           Color = glowColor.WithAlpha((byte)(printed ? 90 : 180)),
                           MaskFilter = innerGlowBlur
                       })
                {
                    DrawLegend(innerGlow);
                }

                // Crisp bright core (the lit filament).
                using (var core = new SKPaint
                       {
                           IsAntialias = true,
                           Style = SKPaintStyle.Stroke,
                           StrokeWidth = coreWidth,
                           StrokeCap = SKStrokeCap.Round,
                           StrokeJoin = SKStrokeJoin.Round,
                           Color = coreColor
                       })
                {
                    DrawLegend(core);
                }
            }

            // Copy the pixels into an independent Avalonia bitmap (the constructor
            // copies, so the SKBitmap can be disposed) — same technique as
            // SKBitmapToAvaloniaBitmapConverter.
            var pixels = surface.GetPixels();
            result = new Bitmap(
                PixelFormat.Bgra8888,
                AlphaFormat.Unpremul,
                pixels,
                new PixelSize(w, h),
                new Vector(96, 96),
                surface.RowBytes);
            GC.KeepAlive(surface);
        }

        // The on-screen device view can draw it again at the size it is shown at (issue #251).
        PreviewRecipes.Register(result,
            scale => RenderSimpleButtonImage(simpleButton, width, height, legend, (float)(supersample * scale), light));

        return result;
    }

    /// <summary>
    /// Renders one of the Loupedeck CT's square named keys (Home, Undo, Keyboard, Enter, Save,
    /// Fn, A–E): a flat key cap with the legend printed on the real device, drawn in the lower
    /// half of the cap as on the hardware. An unlit key shows the legend as plain print; a key
    /// with a colour lights its legend in that colour, like the round buttons' printed legends.
    /// <paramref name="text"/> is the word printed on the Undo and Save keys, passed in so the
    /// caller can translate it; the other legends are icons or letters and ignore it.
    /// </summary>
    public static Bitmap RenderNamedButtonImage(SimpleButton simpleButton, int width, int height,
        string text = null, float supersample = 2f, bool? lightTheme = null)
    {
        ArgumentNullException.ThrowIfNull(simpleButton);

        // Resolved on the caller's thread: the preview recipe below runs off the UI thread.
        var light = lightTheme ?? IsLightTheme;

        var ss = supersample;
        var w = (int)Math.Round(width * ss);
        var h = (int)Math.Round(height * ss);
        var info = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Unpremul);

        Bitmap result;

        lock (SkiaRenderGate.Sync)
        {
            using var surface = new SKBitmap(info);
            using (var canvas = new SKCanvas(surface))
            {
                canvas.Clear(SKColors.Transparent);

                // Room around the cap for its seating shadow, so its blurred edge is not clipped
                // at the bitmap edge (a hard line on a light background).
                var inset = 7f * ss;
                var face = new SKRect(inset, inset, w - inset, h - inset);
                var size = Math.Min(face.Width, face.Height);
                var corner = size * 0.08f;

                // 1. Seating shadow.
                using (SKMaskFilter shadowBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 2.5f * ss))
                using (var shadow = new SKPaint
                       {
                           IsAntialias = true,
                           Color = new SKColor(0, 0, 0, (byte)(light ? 100 : 175)),
                           MaskFilter = shadowBlur
                       })
                {
                    SKRect shadowRect = face;
                    shadowRect.Offset(0, 2f * ss);
                    canvas.DrawRoundRect(shadowRect, corner, corner, shadow);
                }

                // 2. Cap face: the same near-flat plastic as the round buttons.
                SKColor[] bodyColors = light
                    ? [new SKColor(0xE2, 0xE2, 0xE2), new SKColor(0xD0, 0xD0, 0xD0)]
                    : [new SKColor(0x33, 0x33, 0x33), new SKColor(0x29, 0x29, 0x29)];
                using (var bodyShader = SKShader.CreateLinearGradient(
                           new SKPoint(0, face.Top), new SKPoint(0, face.Bottom),
                           bodyColors, [0f, 1f], SKShaderTileMode.Clamp))
                using (var body = new SKPaint { IsAntialias = true, Shader = bodyShader })
                {
                    canvas.DrawRoundRect(face, corner, corner, body);
                }

                // 3. Bevel rim: bright top edge fading to a dark bottom edge.
                var rimWidth = 1.5f * ss;
                using (var rimShader = SKShader.CreateLinearGradient(
                           new SKPoint(0, face.Top), new SKPoint(0, face.Bottom),
                           [new SKColor(0xFF, 0xFF, 0xFF, 55), new SKColor(0x00, 0x00, 0x00, 110)],
                           [0f, 1f], SKShaderTileMode.Clamp))
                using (var rim = new SKPaint
                       {
                           IsAntialias = true,
                           Style = SKPaintStyle.Stroke,
                           StrokeWidth = rimWidth,
                           Shader = rimShader
                       })
                {
                    SKRect rimRect = face;
                    rimRect.Inflate(-rimWidth / 2f, -rimWidth / 2f);
                    canvas.DrawRoundRect(rimRect, corner, corner, rim);
                }

                // 4. Legend. Line icons go in strokes, letters and solid shapes in fills.
                using var strokes = new SKPathBuilder();
                using var fills = new SKPathBuilder();
                AddNamedKeyLegend(strokes, fills, simpleButton.Id, text, face);
                using SKPath strokePath = strokes.Detach();
                using SKPath fillPath = fills.Detach();

                var lineWidth = size * 0.028f;

                void DrawLegend(SKPaint paint, float width)
                {
                    paint.Style = SKPaintStyle.Stroke;
                    paint.StrokeWidth = width;
                    canvas.DrawPath(strokePath, paint);
                    // A glow pass grows the fills by the extra stroke width; the core fills exactly.
                    paint.Style = width > lineWidth ? SKPaintStyle.StrokeAndFill : SKPaintStyle.Fill;
                    paint.StrokeWidth = width - lineWidth;
                    canvas.DrawPath(fillPath, paint);
                }

                SKColor ledColor = simpleButton.ButtonColor.ToSKColor();
                var lit = IsLit(ledColor);

                if (lit)
                {
                    using (SKMaskFilter haloBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 2.5f * ss))
                    using (var halo = new SKPaint
                           {
                               IsAntialias = true,
                               StrokeCap = SKStrokeCap.Round,
                               StrokeJoin = SKStrokeJoin.Round,
                               Color = ledColor.WithAlpha(60),
                               MaskFilter = haloBlur
                           })
                    {
                        DrawLegend(halo, lineWidth * 2.4f);
                    }

                    using (SKMaskFilter innerGlowBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 1f * ss))
                    using (var innerGlow = new SKPaint
                           {
                               IsAntialias = true,
                               StrokeCap = SKStrokeCap.Round,
                               StrokeJoin = SKStrokeJoin.Round,
                               Color = ledColor.WithAlpha(110),
                               MaskFilter = innerGlowBlur
                           })
                    {
                        DrawLegend(innerGlow, lineWidth * 1.5f);
                    }
                }

                using (var core = new SKPaint
                       {
                           IsAntialias = true,
                           StrokeCap = SKStrokeCap.Round,
                           StrokeJoin = SKStrokeJoin.Round,
                           // Lightened toward white it reads as lit on a dark cap but washes out on a light one.
                           Color = lit
                               ? light ? ledColor.WithAlpha(255) : MixToWhite(ledColor.WithAlpha(255), 0.45f)
                               : light ? new SKColor(0x4A, 0x4A, 0x4A) : new SKColor(0xD2, 0xD2, 0xD2)
                       })
                {
                    DrawLegend(core, lineWidth);
                }
            }

            var pixels = surface.GetPixels();
            result = new Bitmap(
                PixelFormat.Bgra8888,
                AlphaFormat.Unpremul,
                pixels,
                new PixelSize(w, h),
                new Vector(96, 96),
                surface.RowBytes);
            GC.KeepAlive(surface);
        }

        PreviewRecipes.Register(result,
            scale => RenderNamedButtonImage(simpleButton, width, height, text, (float)(supersample * scale), light));

        return result;
    }

    /// <summary>
    /// Renders a flat key cap with a plain arrow, for the two buttons below the keys of the
    /// MX Creative Keypad. They have no light, so nothing here depends on a colour: the cap
    /// and its arrow only follow the theme.
    /// </summary>
    /// <param name="pointsRight">The arrow points right; otherwise left.</param>
    public static Bitmap RenderArrowButtonImage(bool pointsRight, int width, int height,
        float supersample = 2f, bool? lightTheme = null)
    {
        // Resolved on the caller's thread: the preview recipe below runs off the UI thread.
        bool light = lightTheme ?? IsLightTheme;

        float ss = supersample;
        int w = (int)Math.Round(width * ss);
        int h = (int)Math.Round(height * ss);
        SKImageInfo info = new(w, h, SKColorType.Bgra8888, SKAlphaType.Unpremul);

        Bitmap result;

        lock (SkiaRenderGate.Sync)
        {
            using SKBitmap surface = new(info);
            using (SKCanvas canvas = new(surface))
            {
                canvas.Clear(SKColors.Transparent);

                // Room around the cap for its seating shadow.
                float inset = 4f * ss;
                SKRect face = new(inset, inset, w - inset, h - inset);
                float size = Math.Min(face.Width, face.Height);
                float corner = size * 0.2f;

                using (SKMaskFilter shadowBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 2f * ss))
                using (SKPaint shadow = new()
                       {
                           IsAntialias = true,
                           Color = new SKColor(0, 0, 0, (byte)(light ? 90 : 170)),
                           MaskFilter = shadowBlur
                       })
                {
                    SKRect shadowRect = face;
                    shadowRect.Offset(0, 1.5f * ss);
                    canvas.DrawRoundRect(shadowRect, corner, corner, shadow);
                }

                // The same near-flat plastic as the other key caps.
                SKColor[] bodyColors = light
                    ? [new SKColor(0xE2, 0xE2, 0xE2), new SKColor(0xD0, 0xD0, 0xD0)]
                    : [new SKColor(0x33, 0x33, 0x33), new SKColor(0x29, 0x29, 0x29)];
                using (SKShader bodyShader = SKShader.CreateLinearGradient(
                           new SKPoint(0, face.Top), new SKPoint(0, face.Bottom),
                           bodyColors, [0f, 1f], SKShaderTileMode.Clamp))
                using (SKPaint body = new() { IsAntialias = true, Shader = bodyShader })
                {
                    canvas.DrawRoundRect(face, corner, corner, body);
                }

                float rimWidth = 1.5f * ss;
                using (SKShader rimShader = SKShader.CreateLinearGradient(
                           new SKPoint(0, face.Top), new SKPoint(0, face.Bottom),
                           [new SKColor(0xFF, 0xFF, 0xFF, 55), new SKColor(0x00, 0x00, 0x00, 110)],
                           [0f, 1f], SKShaderTileMode.Clamp))
                using (SKPaint rim = new()
                       {
                           IsAntialias = true,
                           Style = SKPaintStyle.Stroke,
                           StrokeWidth = rimWidth,
                           Shader = rimShader
                       })
                {
                    SKRect rimRect = face;
                    rimRect.Inflate(-rimWidth / 2f, -rimWidth / 2f);
                    canvas.DrawRoundRect(rimRect, corner, corner, rim);
                }

                // The arrow: an open angle, as plain as a legend gets.
                float reach = size * 0.17f;
                float direction = pointsRight ? 1f : -1f;
                float tipX = face.MidX + (direction * reach * 0.5f);
                float backX = face.MidX - (direction * reach * 0.5f);
                using SKPathBuilder arrow = new();
                arrow.MoveTo(backX, face.MidY - reach);
                arrow.LineTo(tipX, face.MidY);
                arrow.LineTo(backX, face.MidY + reach);
                using SKPath arrowPath = arrow.Detach();
                using SKPaint legend = new()
                {
                    IsAntialias = true,
                    Style = SKPaintStyle.Stroke,
                    StrokeWidth = size * 0.06f,
                    StrokeCap = SKStrokeCap.Round,
                    StrokeJoin = SKStrokeJoin.Round,
                    Color = light ? new SKColor(0x4A, 0x4A, 0x4A) : new SKColor(0xD2, 0xD2, 0xD2)
                };
                canvas.DrawPath(arrowPath, legend);
            }

            IntPtr pixels = surface.GetPixels();
            result = new Bitmap(
                PixelFormat.Bgra8888,
                AlphaFormat.Unpremul,
                pixels,
                new PixelSize(w, h),
                new Vector(96, 96),
                surface.RowBytes);
            GC.KeepAlive(surface);
        }

        // The on-screen device view can draw it again at the size it is shown at (issue #251).
        PreviewRecipes.Register(result,
            scale => RenderArrowButtonImage(pointsRight, width, height, (float)(supersample * scale), light));

        return result;
    }

    /// <summary>
    /// Adds the legend printed on a CT named key to <paramref name="strokes"/> (line icons) and
    /// <paramref name="fills"/> (letters, arrows, the lock body), laid out on the key's
    /// <paramref name="face"/> as on the device: one line of legend in the lower half, with the
    /// arrow keys' triangle and the Fn keys' word on the left and their letter or lock on the right.
    /// </summary>
    private static void AddNamedKeyLegend(SKPathBuilder strokes, SKPathBuilder fills,
        Constants.ButtonType id, string text, SKRect face)
    {
        var u = Math.Min(face.Width, face.Height);
        SKPoint P(float x, float y) => new(face.Left + (x * face.Width), face.Top + (y * face.Height));

        // Centre line of the legend row and the cap height of its letters.
        const float row = 0.68f;
        var capHeight = u * 0.15f;

        void Text(string value, float x, SKTextAlign align)
        {
            if (string.IsNullOrEmpty(value)) return;

            SKTypeface typeface = GetTextTypeface(false, false);
            using var font = new SKFont(typeface, capHeight / 0.72f) { Subpixel = true };
            var cap = font.Metrics.CapHeight;
            if (cap > 0f)
                font.Size *= capHeight / cap;

            // A long translated word shrinks to stay on the cap.
            var maxWidth = u * 0.84f;
            var textWidth = font.MeasureText(value);
            if (textWidth > maxWidth)
            {
                font.Size *= maxWidth / textWidth;
                textWidth = maxWidth;
            }

            var left = align switch
            {
                SKTextAlign.Center => P(x, 0).X - (textWidth / 2f),
                SKTextAlign.Right => P(x, 0).X - textWidth,
                _ => P(x, 0).X
            };
            var baseline = P(0, row).Y + (font.Metrics.CapHeight / 2f);
            using SKPath path = font.GetTextPath(value, new SKPoint(left, baseline));
            fills.AddPath(path, SKPathAddMode.Append);
        }

        void Triangle(SKPoint a, SKPoint b, SKPoint c) => fills.AddPoly([a, b, c], true);

        // Arrow triangle centred at x on the legend row, pointing the given way.
        void Arrow(float x, int dx, int dy)
        {
            var c = P(x, row);
            var r = u * 0.075f;
            if (dy != 0)
                Triangle(new SKPoint(c.X, c.Y + (dy * r)),
                    new SKPoint(c.X - (r * 1.15f), c.Y - (dy * r * 0.8f)),
                    new SKPoint(c.X + (r * 1.15f), c.Y - (dy * r * 0.8f)));
            else
                Triangle(new SKPoint(c.X + (dx * r), c.Y),
                    new SKPoint(c.X - (dx * r * 0.8f), c.Y - (r * 1.15f)),
                    new SKPoint(c.X - (dx * r * 0.8f), c.Y + (r * 1.15f)));
        }

        // Padlock centred at x: a solid body under an open-bottomed shackle.
        void Lock(float x)
        {
            var c = P(x, row);
            var bw = u * 0.11f;
            var bh = u * 0.085f;
            var bodyTop = c.Y - (bh * 0.25f);
            fills.AddRoundRect(new SKRect(c.X - (bw / 2f), bodyTop, c.X + (bw / 2f), bodyTop + bh),
                u * 0.012f, u * 0.012f, SKPathDirection.Clockwise);
            var sr = bw * 0.3f;
            var shackleTop = bodyTop - (u * 0.075f);
            strokes.MoveTo(c.X - sr, bodyTop);
            strokes.LineTo(c.X - sr, shackleTop + sr);
            strokes.ArcTo(new SKRect(c.X - sr, shackleTop, c.X + sr, shackleTop + (2f * sr)), 180f, 180f, false);
            strokes.LineTo(c.X + sr, bodyTop);
        }

        switch (id)
        {
            case Constants.ButtonType.CT_HOME:
                strokes.AddCircle(P(0.5f, row).X, P(0.5f, row).Y, u * 0.08f);
                break;
            case Constants.ButtonType.CT_ENTER:
            {
                // Return arrow: down from the top right, then left into an arrow head.
                SKPoint top = P(0.62f, row - 0.075f);
                SKPoint corner = P(0.62f, row + 0.035f);
                SKPoint tip = P(0.37f, row + 0.035f);
                var head = u * 0.06f;
                strokes.MoveTo(top);
                strokes.LineTo(corner);
                strokes.LineTo(tip);
                strokes.MoveTo(tip.X + head, tip.Y - head);
                strokes.LineTo(tip);
                strokes.LineTo(tip.X + head, tip.Y + head);
                break;
            }
            case Constants.ButtonType.CT_UNDO:
            case Constants.ButtonType.CT_SAVE:
                Text(text, 0.5f, SKTextAlign.Center);
                break;
            case Constants.ButtonType.CT_KEYBOARD:
            {
                // Keyboard outline with two rows of keys and a space bar.
                SKPoint c = P(0.5f, row);
                var kw = u * 0.32f;
                var kh = u * 0.15f;
                var outline = new SKRect(c.X - (kw / 2f), c.Y - (kh / 2f), c.X + (kw / 2f), c.Y + (kh / 2f));
                strokes.AddRoundRect(outline, u * 0.015f, u * 0.015f, SKPathDirection.Clockwise);
                var key = u * 0.024f;
                var pitch = (kw - (u * 0.07f)) / 6f;
                for (var r = 0; r < 2; r++)
                {
                    var y = outline.Top + (u * 0.03f) + (r * u * 0.035f);
                    for (var i = 0; i < 7; i++)
                    {
                        var x = outline.Left + (u * 0.035f) + (i * pitch) - (key / 2f);
                        fills.AddRect(new SKRect(x, y, x + key, y + key), SKPathDirection.Clockwise);
                    }
                }
                var barY = outline.Top + (u * 0.1f);
                fills.AddRect(new SKRect(c.X - (u * 0.08f), barY, c.X + (u * 0.08f), barY + key),
                    SKPathDirection.Clockwise);
                break;
            }
            case Constants.ButtonType.CT_FN_L:
            case Constants.ButtonType.CT_FN_R:
                Text("Fn", 0.17f, SKTextAlign.Left);
                Lock(0.74f);
                break;
            case Constants.ButtonType.CT_A:
                Arrow(0.3f, 0, -1);
                Text("A", 0.74f, SKTextAlign.Center);
                break;
            case Constants.ButtonType.CT_B:
                Arrow(0.3f, 0, 1);
                Text("B", 0.74f, SKTextAlign.Center);
                break;
            case Constants.ButtonType.CT_C:
                Arrow(0.3f, -1, 0);
                Text("C", 0.74f, SKTextAlign.Center);
                break;
            case Constants.ButtonType.CT_D:
                Arrow(0.3f, 1, 0);
                Text("D", 0.74f, SKTextAlign.Center);
                break;
            case Constants.ButtonType.CT_E:
                Text("E", 0.5f, SKTextAlign.Center);
                break;
        }
    }

    /// <summary>
    /// Adds one of the digits 1–8 printed on the device's LED buttons as a
    /// single-stroke outline, <paramref name="height"/> tall and centred on
    /// (<paramref name="cx"/>, <paramref name="cy"/>). Drawn as lines rather than font
    /// glyphs so the shapes match the device (flat-topped 3, open 4) on every platform.
    /// </summary>
    private static void AddLegendDigit(SKPathBuilder builder, int digit, float cx, float cy, float height)
    {
        // Unit box: x -0.3..0.3, y -0.5 (top)..0.5 (bottom).
        SKPoint P(float x, float y) => new(cx + (x * height), cy + (y * height));
        SKRect Circle(float x, float y, float r) =>
            new(cx + ((x - r) * height), cy + ((y - r) * height), cx + ((x + r) * height), cy + ((y + r) * height));

        switch (digit)
        {
            case 1:
                builder.MoveTo(P(-0.12f, -0.32f));
                builder.LineTo(P(0.08f, -0.5f));
                builder.LineTo(P(0.08f, 0.5f));
                break;
            case 2:
                builder.AddArc(Circle(0f, -0.22f, 0.28f), 180f, 220f);
                builder.LineTo(P(-0.28f, 0.5f));
                builder.LineTo(P(0.3f, 0.5f));
                break;
            case 3:
                builder.MoveTo(P(-0.26f, -0.5f));
                builder.LineTo(P(0.24f, -0.5f));
                builder.LineTo(P(-0.02f, -0.1f));
                builder.ArcTo(Circle(-0.02f, 0.2f, 0.3f), 270f, 240f, false);
                break;
            case 4:
                builder.MoveTo(P(-0.02f, -0.5f));
                builder.LineTo(P(-0.3f, 0.2f));
                builder.LineTo(P(0.3f, 0.2f));
                builder.MoveTo(P(0.16f, -0.15f));
                builder.LineTo(P(0.16f, 0.5f));
                break;
            case 5:
                builder.MoveTo(P(0.24f, -0.5f));
                builder.LineTo(P(-0.2f, -0.5f));
                builder.ArcTo(Circle(-0.02f, 0.19f, 0.31f), 225f, 285f, false);
                break;
            case 6:
                builder.MoveTo(P(0.1f, -0.5f));
                builder.LineTo(P(-0.26f, 0.05f));
                builder.AddCircle(cx, cy + (0.2f * height), 0.3f * height);
                break;
            case 7:
                builder.MoveTo(P(-0.28f, -0.5f));
                builder.LineTo(P(0.28f, -0.5f));
                builder.LineTo(P(-0.08f, 0.5f));
                break;
            case 8:
                builder.AddCircle(cx, cy - (0.26f * height), 0.24f * height);
                builder.AddCircle(cx, cy + (0.23f * height), 0.27f * height);
                break;
        }
    }

    /// <summary>
    /// Resolves the glow colour for the LED ring. Returns the assigned colour as-is
    /// whenever it carries any visible hue; only a fully transparent or (near-)black
    /// "off" colour falls back to a faint neutral grey so the ring stays softly
    /// visible. Uses the brightest channel (not perceived luminance) so saturated but
    /// perceptually dark colours like pure blue keep their own colour.
    /// </summary>
    private static SKColor ResolveGlowColor(SKColor c) => IsLit(c) ? c : new SKColor(0x3A, 0x3A, 0x3A);

    /// <summary>
    /// True when an LED colour carries a visible hue; a fully transparent or (near-)black colour is
    /// the "off" state.
    /// </summary>
    private static bool IsLit(SKColor c)
    {
        var maxChannel = Math.Max(c.Red, Math.Max(c.Green, c.Blue));
        return c.Alpha >= 8 && maxChannel >= 24;
    }

    /// <summary>Blends <paramref name="c"/> toward white by factor <paramref name="t"/> (0..1).</summary>
    private static SKColor MixToWhite(SKColor c, float t)
    {
        byte Mix(byte v) => (byte)(v + ((255 - v) * t));
        return new SKColor(Mix(c.Red), Mix(c.Green), Mix(c.Blue), c.Alpha);
    }

    private static Bitmap _rotaryKnobImage;
    private static bool _rotaryKnobImageLight;

    /// <summary>
    /// True when the application is currently showing the Light theme variant. The
    /// simulated-device plastic is rendered lighter in Light mode so the knob and LED
    /// buttons follow the theme like the rest of the chrome.
    /// </summary>
    private static bool IsLightTheme =>
        Avalonia.Application.Current?.ActualThemeVariant == Avalonia.Styling.ThemeVariant.Light;

    /// <summary>
    /// A shared, lazily-rendered image of the rotary dial. The knob has no per-button
    /// state, so every dial in every layout binds to this single cached bitmap (via a
    /// VM property). Re-rendered when the theme variant changes. Rendered at 90 px to
    /// match the 15 mm base at 6 px/mm.
    /// </summary>
    public static Bitmap RotaryKnobImage
    {
        get
        {
            var light = IsLightTheme;
            if (_rotaryKnobImage == null || _rotaryKnobImageLight != light)
            {
                Bitmap old = _rotaryKnobImage;
                _rotaryKnobImage = RenderRotaryKnobImage(90, 90);
                _rotaryKnobImageLight = light;

                // Every dial is still bound to the old image while the first binding reads the new
                // one, so it is freed once they have all re-read it rather than right here.
                if (old != null)
                    Avalonia.Threading.Dispatcher.UIThread.Post(old.Dispose, Avalonia.Threading.DispatcherPriority.Background);
            }

            return _rotaryKnobImage;
        }
    }

    /// <summary>
    /// Renders a rotary dial as a realistic stepped knob built from three concentric
    /// tiers matching the real device — a 15 mm base, a 12 mm mid-step and an 11 mm
    /// top cap. Each tier is top-lit with its own bevelled rim, and the steps between
    /// tiers carry a soft contact shadow so the knob reads as a physical stacked
    /// cylinder. Drawn with SkiaSharp (for blur-based shadows and gradient shading)
    /// and returned as an Avalonia <see cref="Bitmap"/> so the existing image
    /// bindings stay unchanged.
    /// </summary>
    public static Bitmap RenderRotaryKnobImage(int width, int height, float supersample = 2f, bool? lightTheme = null)
    {
        // Light/Dark plastic palette so the knob follows the app theme. Resolved here, on the
        // caller's thread: the preview recipe below runs off the UI thread, where the theme cannot be read.
        var light = lightTheme ?? IsLightTheme;

        // Supersample so the downscaled on-screen image has smooth edges. Every size below is a
        // multiple of ss, so a larger factor draws the same knob at a higher resolution.
        var ss = supersample;
        var w = (int)Math.Round(width * ss);
        var h = (int)Math.Round(height * ss);

        var info = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Unpremul);

        Bitmap result;

        // All Skia drawing happens under the shared render gate so it can never
        // overlap another render/convert on a different thread (see SkiaRenderGate /
        // docs/CRASH_ANALYSIS_ACCESS_VIOLATION.md, measure 1).
        lock (SkiaRenderGate.Sync)
        {
            using var surface = new SKBitmap(info);
            using (var canvas = new SKCanvas(surface))
            {
                canvas.Clear(SKColors.Transparent);

                var cx = w / 2f;
                var cy = h / 2f;

                // Leave room around the base for the seating shadow so its blurred,
                // downward-biased edge stays inside the bitmap — otherwise it gets
                // clipped at the canvas edge, which is glaringly obvious on a light
                // background. The margin (9·ss) is sized so the full dense shadow
                // (offset + radius + blur) fits within the canvas. The two upper tiers
                // are sized from the real diameters (12/15 and 11/15 of base).
                var baseRadius = (Math.Min(w, h) / 2f) - (9f * ss);
                var midRadius = baseRadius * (12f / 15f);
                var topRadius = baseRadius * (11f / 15f);

                // The top-lit shading, rims and contact shadows stay the same in both themes;
                // only the base plastic tone flips.

                // 1. Seating shadow: soft dark blob slightly below the base so the
                //    knob appears to sit in the panel.
                using (SKMaskFilter shadowBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 4f * ss))
                using (var shadow = new SKPaint
                       {
                           IsAntialias = true,
                           Color = new SKColor(0, 0, 0, (byte)(light ? 110 : 185)),
                           MaskFilter = shadowBlur
                       })
                {
                    canvas.DrawCircle(cx, cy + (3f * ss), baseRadius, shadow);
                }

                // 2. Base tier (15 mm).
                DrawKnobTier(canvas, cx, cy, baseRadius,
                    light ? new SKColor(0xE6, 0xE6, 0xE6) : new SKColor(0x2B, 0x2B, 0x2B),
                    light ? new SKColor(0xCC, 0xCC, 0xCC) : new SKColor(0x14, 0x14, 0x14), ss);

                // 3. Contact shadow cast by the mid tier onto the exposed base ring.
                DrawStepShadow(canvas, cx, cy, midRadius, ss);

                // 4. Mid tier (12 mm) — a touch lighter so the step reads.
                DrawKnobTier(canvas, cx, cy, midRadius,
                    light ? new SKColor(0xF0, 0xF0, 0xF0) : new SKColor(0x36, 0x36, 0x36),
                    light ? new SKColor(0xD6, 0xD6, 0xD6) : new SKColor(0x1B, 0x1B, 0x1B), ss);

                // 5. Grip ridges: 12 radial tactile grooves only on the rotating
                //    mid-tier side band (between the top cap and the mid edge). The
                //    base flange stays smooth.
                DrawGripRidges(canvas, cx, cy, topRadius, midRadius, 12, ss);

                // 6. Contact shadow cast by the top cap onto the exposed mid ring.
                DrawStepShadow(canvas, cx, cy, topRadius, ss);

                // 7. Top cap (11 mm) — the smooth surface the user touches.
                DrawKnobTop(canvas, cx, cy, topRadius, ss, light);
            }

            // Copy the pixels into an independent Avalonia bitmap (the constructor
            // copies, so the SKBitmap can be disposed) — same technique as
            // RenderSimpleButtonImage.
            var pixels = surface.GetPixels();
            result = new Bitmap(
                PixelFormat.Bgra8888,
                AlphaFormat.Unpremul,
                pixels,
                new PixelSize(w, h),
                new Vector(96, 96),
                surface.RowBytes);
            GC.KeepAlive(surface);
        }

        PreviewRecipes.Register(result,
            scale => RenderRotaryKnobImage(width, height, (float)(supersample * scale), light));

        return result;
    }

    private static Bitmap _ctWheelImage;
    private static bool _ctWheelImageLight;

    /// <summary>
    /// A shared, lazily-rendered image of the Loupedeck CT's centre wheel, at the size the
    /// CT layout draws it. Re-rendered when the theme variant changes, like
    /// <see cref="RotaryKnobImage"/>.
    /// </summary>
    public static Bitmap CtWheelImage
    {
        get
        {
            var light = IsLightTheme;
            if (_ctWheelImage == null || _ctWheelImageLight != light)
            {
                Bitmap old = _ctWheelImage;
                _ctWheelImage = RenderCtWheelImage(284);
                _ctWheelImageLight = light;

                if (old != null)
                    Avalonia.Threading.Dispatcher.UIThread.Post(old.Dispose, Avalonia.Threading.DispatcherPriority.Background);
            }

            return _ctWheelImage;
        }
    }

    /// <summary>
    /// Renders the CT's centre wheel: a raised black metal ring with a small bevel on each
    /// edge, around the round screen's black glass. The screen's active area (which the
    /// layout overlays) is smaller than the glass, so a plain black margin shows between
    /// the image and the ring, as on the device. Unlike the side dials it has no tiers or
    /// grip ridges. In the Light theme the ring is light metal and the glass margin takes
    /// the light screen bezel's grey, like the rest of the light hardware.
    /// </summary>
    public static Bitmap RenderCtWheelImage(int size, float supersample = 2f, bool? lightTheme = null)
    {
        var light = lightTheme ?? IsLightTheme;
        var ss = supersample;
        var px = (int)Math.Round(size * ss);
        var info = new SKImageInfo(px, px, SKColorType.Bgra8888, SKAlphaType.Unpremul);

        Bitmap result;

        lock (SkiaRenderGate.Sync)
        {
            using var surface = new SKBitmap(info);
            using (var canvas = new SKCanvas(surface))
            {
                canvas.Clear(SKColors.Transparent);

                // Proportions measured from a top-down shot of the device: the metal ring is
                // about an eighth of the wheel's radius, the rest is screen glass.
                var c = px / 2f;
                var outerR = c - (7f * ss);
                var glassR = outerR * (118f / 135f);

                // 1. Seating shadow under the raised ring.
                using (SKMaskFilter shadowBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 5f * ss))
                using (var shadow = new SKPaint
                       {
                           IsAntialias = true,
                           Color = new SKColor(0, 0, 0, (byte)(light ? 110 : 190)),
                           MaskFilter = shadowBlur
                       })
                {
                    canvas.DrawCircle(c, c + (3.5f * ss), outerR, shadow);
                }

                // 2. The metal ring: anodised (black, or light grey in the Light theme) with a
                //    faint sweep sheen.
                SKColor[] metalColors = light
                    ?
                    [
                        new SKColor(0xD8, 0xD8, 0xD9), new SKColor(0xEE, 0xEE, 0xEF),
                        new SKColor(0xDA, 0xDA, 0xDB), new SKColor(0xC6, 0xC6, 0xC7),
                        new SKColor(0xE8, 0xE8, 0xE9), new SKColor(0xD2, 0xD2, 0xD3),
                        new SKColor(0xEC, 0xEC, 0xED), new SKColor(0xD8, 0xD8, 0xD9)
                    ]
                    :
                    [
                        new SKColor(0x14, 0x14, 0x15), new SKColor(0x2A, 0x2A, 0x2C),
                        new SKColor(0x16, 0x16, 0x17), new SKColor(0x0C, 0x0C, 0x0D),
                        new SKColor(0x24, 0x24, 0x26), new SKColor(0x12, 0x12, 0x13),
                        new SKColor(0x28, 0x28, 0x2A), new SKColor(0x14, 0x14, 0x15)
                    ];
                using (var metalShader = SKShader.CreateSweepGradient(
                           new SKPoint(c, c),
                           metalColors,
                           [0f, 0.12f, 0.25f, 0.4f, 0.55f, 0.7f, 0.85f, 1f]))
                using (var metal = new SKPaint { IsAntialias = true, Shader = metalShader })
                {
                    canvas.DrawCircle(c, c, outerR, metal);
                }

                // 3. Bevels, lit from the top like the other controls: the outer bevel faces
                //    outward, so it catches the light at the top and falls into shadow at the
                //    bottom; the inner bevel faces the centre, so its top half faces away from
                //    the light and only its bottom half picks up a faint glint.
                var bevelWidth = 3.4f * ss;
                (float R, SKColor Top, SKColor Bottom)[] bevels = light
                    ?
                    [
                        (outerR - (bevelWidth / 2f), new SKColor(0xFF, 0xFF, 0xFF, 200), new SKColor(0x00, 0x00, 0x00, 70)),
                        (glassR + (bevelWidth / 2f), new SKColor(0x00, 0x00, 0x00, 75), new SKColor(0xFF, 0xFF, 0xFF, 150))
                    ]
                    :
                    [
                        (outerR - (bevelWidth / 2f), new SKColor(0xFF, 0xFF, 0xFF, 85), new SKColor(0x00, 0x00, 0x00, 100)),
                        (glassR + (bevelWidth / 2f), new SKColor(0x00, 0x00, 0x00, 110), new SKColor(0xFF, 0xFF, 0xFF, 28))
                    ];
                foreach (var (bevelR, bevelTop, bevelBottom) in bevels)
                {
                    using var bevelShader = SKShader.CreateLinearGradient(
                        new SKPoint(c, c - bevelR),
                        new SKPoint(c, c + bevelR),
                        [bevelTop, bevelBottom],
                        [0f, 1f],
                        SKShaderTileMode.Clamp);
                    using var bevel = new SKPaint
                    {
                        IsAntialias = true,
                        Style = SKPaintStyle.Stroke,
                        StrokeWidth = bevelWidth,
                        Shader = bevelShader
                    };
                    canvas.DrawCircle(c, c, bevelR, bevel);
                }

                // 4. Screen glass: flat black, unlit. Only a soft shadow from the ring above
                //    it darkens its top edge. In the Light theme it takes the light screen
                //    bezel's grey (DeviceBezelBrush), so it matches the main screen's frame.
                SKColor[] glassColors = light
                    ? [new SKColor(0xC2, 0xC2, 0xC2), new SKColor(0xB0, 0xB0, 0xB0)]
                    : [new SKColor(0x04, 0x04, 0x04), new SKColor(0x04, 0x04, 0x04)];
                using (var glassShader = SKShader.CreateLinearGradient(
                           new SKPoint(c, c - glassR),
                           new SKPoint(c, c + glassR),
                           glassColors,
                           [0f, 1f],
                           SKShaderTileMode.Clamp))
                using (var glass = new SKPaint { IsAntialias = true, Shader = glassShader })
                {
                    canvas.DrawCircle(c, c, glassR, glass);
                }

                canvas.Save();
                using (var clipBuilder = new SKPathBuilder())
                {
                    clipBuilder.AddCircle(c, c, glassR);
                    using SKPath clip = clipBuilder.Detach();
                    canvas.ClipPath(clip, SKClipOperation.Intersect, true);
                }
                using (SKMaskFilter glassBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 3f * ss))
                using (var glassShadow = new SKPaint
                       {
                           IsAntialias = true,
                           Style = SKPaintStyle.Stroke,
                           StrokeWidth = 6f * ss,
                           Color = new SKColor(0, 0, 0, (byte)(light ? 90 : 220)),
                           MaskFilter = glassBlur
                       })
                {
                    canvas.DrawCircle(c, c + (2f * ss), glassR + (2f * ss), glassShadow);
                }
                canvas.Restore();
            }

            var pixels = surface.GetPixels();
            result = new Bitmap(
                PixelFormat.Bgra8888,
                AlphaFormat.Unpremul,
                pixels,
                new PixelSize(px, px),
                new Vector(96, 96),
                surface.RowBytes);
            GC.KeepAlive(surface);
        }

        PreviewRecipes.Register(result,
            scale => RenderCtWheelImage(size, (float)(supersample * scale), light));

        return result;
    }

    /// <summary>
    /// Draws one knob tier: a top-lit dark disc with a bevelled rim (a bright top
    /// edge fading to a dark bottom edge) that gives the flat face edge definition.
    /// </summary>
    private static void DrawKnobTier(SKCanvas canvas, float cx, float cy, float radius,
        SKColor top, SKColor bottom, float scale)
    {
        using (var faceShader = SKShader.CreateLinearGradient(
                   new SKPoint(cx, cy - radius),
                   new SKPoint(cx, cy + radius),
                   [top, bottom],
                   [0f, 1f],
                   SKShaderTileMode.Clamp))
        using (var face = new SKPaint { IsAntialias = true, Shader = faceShader })
        {
            canvas.DrawCircle(cx, cy, radius, face);
        }

        var rimWidth = 1.6f * scale;
        using (var rimShader = SKShader.CreateLinearGradient(
                   new SKPoint(cx, cy - radius),
                   new SKPoint(cx, cy + radius),
                   [new SKColor(0xFF, 0xFF, 0xFF, 70), new SKColor(0x00, 0x00, 0x00, 130)],
                   [0f, 1f],
                   SKShaderTileMode.Clamp))
        using (var rim = new SKPaint
               {
                   IsAntialias = true,
                   Style = SKPaintStyle.Stroke,
                   StrokeWidth = rimWidth,
                   Shader = rimShader
               })
        {
            canvas.DrawCircle(cx, cy, radius - (rimWidth / 2f), rim);
        }
    }

    /// <summary>
    /// Draws the soft contact shadow an upper tier casts onto the tier below, as a
    /// blurred dark ring hugging the upper tier's edge (biased slightly downward to
    /// match the top lighting).
    /// </summary>
    private static void DrawStepShadow(SKCanvas canvas, float cx, float cy, float radius, float scale)
    {
        using SKMaskFilter blur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 2f * scale);
        using var p = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 3f * scale,
            Color = new SKColor(0, 0, 0, 150),
            MaskFilter = blur
        };
        canvas.DrawCircle(cx, cy + (0.5f * scale), radius + (1.5f * scale), p);
    }

    /// <summary>
    /// Draws the smooth top cap: a top-lit radial face, a bevelled rim and a soft
    /// specular highlight near the top.
    /// </summary>
    private static void DrawKnobTop(SKCanvas canvas, float cx, float cy, float radius, float scale,
        bool light = false)
    {
        // Radial face whose light centre is offset upward so it reads as top-lit.
        SKColor[] faceColors = light
            ? [new SKColor(0xF4, 0xF4, 0xF4), new SKColor(0xD2, 0xD2, 0xD2)]
            : [new SKColor(0x4A, 0x4A, 0x4A), new SKColor(0x1E, 0x1E, 0x1E)];
        using (var faceShader = SKShader.CreateRadialGradient(
                   new SKPoint(cx, cy - (radius * 0.35f)),
                   radius * 1.3f,
                   faceColors,
                   [0f, 1f],
                   SKShaderTileMode.Clamp))
        using (var face = new SKPaint { IsAntialias = true, Shader = faceShader })
        {
            canvas.DrawCircle(cx, cy, radius, face);
        }

        var rimWidth = 1.6f * scale;
        using (var rimShader = SKShader.CreateLinearGradient(
                   new SKPoint(cx, cy - radius),
                   new SKPoint(cx, cy + radius),
                   [new SKColor(0xFF, 0xFF, 0xFF, 95), new SKColor(0x00, 0x00, 0x00, 140)],
                   [0f, 1f],
                   SKShaderTileMode.Clamp))
        using (var rim = new SKPaint
               {
                   IsAntialias = true,
                   Style = SKPaintStyle.Stroke,
                   StrokeWidth = rimWidth,
                   Shader = rimShader
               })
        {
            canvas.DrawCircle(cx, cy, radius - (rimWidth / 2f), rim);
        }

        // Soft specular highlight near the top edge.
        using (SKMaskFilter highlightBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 5f * scale))
        using (var highlight = new SKPaint
               {
                   IsAntialias = true,
                   Color = new SKColor(0xFF, 0xFF, 0xFF, 55),
                   MaskFilter = highlightBlur
               })
        {
            canvas.DrawOval(
                new SKRect(cx - (radius * 0.5f), cy - (radius * 0.72f),
                    cx + (radius * 0.5f), cy - (radius * 0.18f)),
                highlight);
        }
    }

    /// <summary>
    /// Draws <paramref name="count"/> evenly spaced radial grip grooves across the
    /// side band (the <paramref name="innerR"/>..<paramref name="outerR"/> annulus).
    /// Each groove is a dark radial line paired with a thin highlight on its
    /// clockwise side so the raised ridges between grooves read as tactile bumps.
    /// </summary>
    private static void DrawGripRidges(SKCanvas canvas, float cx, float cy,
        float innerR, float outerR, int count, float scale)
    {
        // Angular offset (radians) of the catch-light relative to its groove.
        const float highlightOffset = 0.05f;

        using var groove = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1.3f * scale,
            StrokeCap = SKStrokeCap.Round,
            Color = new SKColor(0x00, 0x00, 0x00, 140)
        };
        using var highlight = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 0.9f * scale,
            StrokeCap = SKStrokeCap.Round,
            Color = new SKColor(0xFF, 0xFF, 0xFF, 60)
        };

        for (var i = 0; i < count; i++)
        {
            var angle = (float)(i * 2 * Math.PI / count);
            DrawRadialLine(canvas, cx, cy, innerR, outerR, angle + highlightOffset, highlight);
            DrawRadialLine(canvas, cx, cy, innerR, outerR, angle, groove);
        }
    }

    /// <summary>Strokes a radial line from <paramref name="innerR"/> to <paramref name="outerR"/> at the given angle.</summary>
    private static void DrawRadialLine(SKCanvas canvas, float cx, float cy,
        float innerR, float outerR, float angle, SKPaint paint)
    {
        var dx = (float)Math.Cos(angle);
        var dy = (float)Math.Sin(angle);
        canvas.DrawLine(
            cx + (dx * innerR), cy + (dy * innerR),
            cx + (dx * outerR), cy + (dy * outerR),
            paint);
    }

    /// <summary>
    /// Returns the slot's baked bitmap at <paramref name="width"/>×<paramref name="height"/>
    /// (the device's panel for the main slot, a side strip for the others), computing and
    /// caching it on first use. The cache is keyed on the requested size, so a slot baked
    /// for one device's panel is re-baked rather than reused on a differently sized one. The original image is resolved from the asset folder via
    /// <see cref="AssetResolver"/>, scaled/positioned with the slot's parameters and
    /// optionally horizontally mirrored. Without an image, the slot's enabled generated
    /// background is painted instead. Returns null when the slot has neither or the asset is missing.
    /// </summary>
    public static SKBitmap GetOrBakeSlot(WallpaperSlot slot, int width, int height)
    {
        if (slot == null || !slot.HasStill) return null;
        if (slot.Baked != null && slot.BakedSize == (width, height)) return slot.Baked;

        // Retires the previous bake rather than disposing it: it may still be read by the
        // settings preview or by an in-flight render (see WallpaperSlot.Baked).
        slot.Baked = null;

        SKBitmap original = null;
        if (slot.HasImage)
        {
            original = AssetResolver?.Invoke(slot.AssetPath);
            if (original == null) return null;
        }

        SKBitmap baked;
        lock (SkiaRenderGate.Sync)
        {
            // An image wins over the slot's generated background (HasStill covers either).
            baked = original != null
                ? ScaleAndPositionBitmap(
                    original, width, height,
                    slot.Scaling, slot.PositionX, slot.PositionY, slot.ScalingOption)
                : WallpaperFillRenderer.Bake(slot.Fill, width, height);
            if (baked == null) return null;

            if (slot.Mirror)
            {
                var flipped = FlipHorizontal(baked);
                baked.Dispose();
                baked = flipped;
            }
        }

        // Every key render cuts its slice out of this bitmap; a mutable source would be copied
        // whole for each cutout.
        baked.SetImmutable();
        slot.Baked = baked;
        slot.BakedSize = (width, height);
        return baked;
    }

    /// <summary>Returns a horizontally mirrored copy of <paramref name="source"/>.</summary>
    private static SKBitmap FlipHorizontal(SKBitmap source)
    {
        var dst = new SKBitmap(source.Width, source.Height, source.ColorType, source.AlphaType);
        using var canvas = new SKCanvas(dst);
        canvas.Translate(source.Width, 0);
        canvas.Scale(-1, 1);
        canvas.DrawBitmap(source, 0, 0, SKSamplingOptions.Default, paint: null);
        canvas.Flush();
        return dst;
    }

    /// <summary>
    /// Picks the page whose wallpapers should be drawn for the current view: the current
    /// page when it has <b>any</b> of its three wallpapers set, otherwise the nearest page
    /// before it that has one. An open folder has no background of its own: it only replaces the
    /// keys, so the page it was opened from resolves as if no folder were open (issue #706).
    /// Once a page defines a wallpaper it is self-contained — its empty slots stay
    /// empty rather than borrowing from an earlier page (so a page that only sets a main
    /// wallpaper does not inherit another page's side wallpapers). With
    /// <see cref="LoupedeckConfig.InheritWallpaperFromPreviousPage"/> off, the current page
    /// is always its own source.
    /// A companion following its master's backgrounds (<see cref="LoupedeckConfig.WallpaperMaster"/>)
    /// resolves the page the master draws its wallpaper from instead.
    /// </summary>
    public static TouchButtonPage ResolveWallpaperSourcePage(LoupedeckConfig config)
    {
        if (config?.WallpaperMaster is { } master && !ReferenceEquals(master, config))
            return ResolveOwnWallpaperSourcePage(master);

        return ResolveOwnWallpaperSourcePage(config);
    }

    private static TouchButtonPage ResolveOwnWallpaperSourcePage(LoupedeckConfig config)
    {
        // The page the folder was opened from, never a folder page (issue #706).
        var current = config?.ActiveWorkspace?.CurrentPageLayout;
        // A page playing a clip has a wallpaper of its own even without a still image: while the
        // clip is paused its keys draw on the clip's last frame, never on an earlier page's image.
        if ((current?.HasOwnBackground() ?? false) ||
            !(config?.InheritWallpaperFromPreviousPage ?? false)) return current;

        return TouchButtonPage.FindWallpaperSource(config.TouchButtonPages, config.CurrentTouchPageIndex) ?? current;
    }

    /// <summary>
    /// The page whose still wallpaper the current page would show without its plugin or clip: itself or the
    /// nearest page before it that has one. Null when there is none or pages do not inherit.
    /// </summary>
    public static TouchButtonPage FindStillBelow(LoupedeckConfig config)
    {
        config = config?.WallpaperMaster ?? config;
        return config is { InheritWallpaperFromPreviousPage: true }
            ? TouchButtonPage.FindWallpaperSource(config.TouchButtonPages, config.CurrentTouchPageIndex)
            : null;
    }

    /// <summary>
    /// Stands for a wallpaper the device draws by itself (<see cref="LoupedeckConfig.WallpaperIsLayer"/>):
    /// a key is transparent where a cutout of it would be drawn. Never drawn.
    /// </summary>
    private static readonly SKBitmap WallpaperBehindKeys = new(1, 1);

    /// <summary>
    /// Resolves the baked main wallpaper (and its opacity dim) to draw for the current
    /// view. Returns (null, 0) when the source page has no main wallpaper. Shared by the
    /// centre grid and the Razer side strips so they stay in sync.
    /// </summary>
    private static (SKBitmap wallpaper, double opacity) ResolveWallpaper(LoupedeckConfig config)
    {
        var page = ResolveWallpaperSourcePage(config);
        if (page == null) return (null, 0);
        if (config.WallpaperIsLayer) return (page.HasOwnBackground() ? WallpaperBehindKeys : null, 0);

        int width = config.Geometry.PanelWidth;
        int height = config.Geometry.PanelHeight;

        // The last frame of a clip or plugin wins over the slot's still image, the same way the clip itself does.
        // Falls through to the still image when the clip has not played on this panel yet.
        WallpaperSlot slot = page.MainWallpaper;
        if (slot is { HasMotion: true, VideoStill: { } still } && still.Width == width && still.Height == height)
            return (still, slot.Opacity);

        // A plugin that has not drawn yet leaves the keys on the picture the panel shows until then.
        if (slot is { HasPlugin: true, HasStill: false })
            slot = FindStillBelow(config)?.MainWallpaper;

        var baked = GetOrBakeSlot(slot, width, height);
        return baked != null ? (baked, slot.Opacity) : (null, 0);
    }

    /// <summary>
    /// Resolves the optional side-display wallpaper for <paramref name="side"/> on the
    /// source page, baked to the strip size. Returns (null, 0) when that side has no
    /// dedicated wallpaper — callers then fall back to the main wallpaper's panel region.
    /// </summary>
    private static (SKBitmap wallpaper, double opacity) ResolveSideWallpaper(
        LoupedeckConfig config, RotarySide side, int width, int height)
    {
        var page = ResolveWallpaperSourcePage(config);
        if (page == null) return (null, 0);

        var slot = side == RotarySide.Left ? page.LeftWallpaper : page.RightWallpaper;
        var baked = GetOrBakeSlot(slot, width, height);
        return baked != null ? (baked, slot.Opacity) : (null, 0);
    }

    /// <summary>
    /// Renders the content of a TouchButton (background, image, text) into an Avalonia bitmap.
    /// </summary>
    public static SKBitmap RenderTouchButtonContent(
        TouchButton touchButton,
        LoupedeckConfig config,
        int width,
        int height,
        SKRectI? wallpaperSource = null)
    {
        ArgumentNullException.ThrowIfNull(touchButton);

        // Determine which wallpaper to use: current page's or fallback to first page's.
        // ResolveWallpaper bakes the 480×270 bitmap from the page's asset on demand.
        var (wallpaperToUse, opacityToUse) = ResolveWallpaper(config);

        // All SkiaSharp drawing happens under the shared render gate so it can never
        // overlap another render/convert running on a different thread (see
        // SkiaRenderGate / docs/CRASH_ANALYSIS_ACCESS_VIOLATION.md, measure 1). Only
        // the finished-bitmap publish + return is left outside the lock.
        // Read once: the value is set on the UI thread while this may run elsewhere, and the
        // stamp below must name the value that was actually drawn.
        LoupixDeck.PluginSdk.AdjustmentValue? value = touchButton.DisplayValue;

        SKBitmap bitmap;
        lock (SkiaRenderGate.Sync)
        {
            // Create SKBitmap for rendering
            bitmap = new SKBitmap(width, height);
            using var canvas = new SKCanvas(bitmap);

            DrawTouchButtonContent(canvas, touchButton, wallpaperToUse, opacityToUse, wallpaperSource, width, height,
                ShowsFolderBadges(config), value is { } v ? new DialRenderContext(null, v) : null,
                DialLabelGeometry.KeyInsetFor(config, touchButton, width));
            DrawUnavailableOverlay(canvas, touchButton, width, height);
            DrawRunningIndicator(canvas, touchButton, width, height);
        }

        touchButton.RenderedDisplayValue = value;

        // Finished: from here on the key is only drawn from (the page-slide grid, the key fit).
        bitmap.SetImmutable();

        // The on-screen device view can draw the key again at the size it is shown at (#251).
        PreviewRecipes.Register(bitmap, scale => RenderTouchButtonPreview(touchButton, config, width, height,
            wallpaperSource, scale));

        // Publish the finished bitmap (fires OnPropertyChanged for the UI binding);
        // kept outside the gate so UI-marshalled work never runs while the lock is held.
        touchButton.RenderedImage = bitmap;

        return bitmap;
    }

    /// <summary>
    /// Renders a key like <see cref="RenderTouchButtonContent"/>, but takes its layers from a
    /// pre-rendered foreground (as <see cref="RenderTouchButtonForeground"/> draws it) instead of
    /// drawing them again: the background goes down first, then the foreground is blitted over it.
    /// <paramref name="foreground"/> is called under the render gate, so it may hand out a bitmap
    /// that is only valid while the gate is held; it may return null for a key without layers.
    /// A folder back slot is rendered in full, since its chevron is not part of a foreground.
    /// </summary>
    public static SKBitmap RenderTouchButtonOverForeground(
        TouchButton touchButton,
        LoupedeckConfig config,
        int width,
        int height,
        SKRectI? wallpaperSource,
        Func<SKBitmap> foreground)
    {
        ArgumentNullException.ThrowIfNull(touchButton);
        if (touchButton.IsFolderNavTile)
            return RenderTouchButtonContent(touchButton, config, width, height, wallpaperSource);

        var (wallpaperToUse, opacityToUse) = ResolveWallpaper(config);

        // Read before the foreground is fetched, which renders the layers with the value current
        // then: a value landing in between leaves the stamp stale, and a stale stamp only costs
        // a repaint, never a missed one.
        LoupixDeck.PluginSdk.AdjustmentValue? value = touchButton.DisplayValue;

        SKBitmap bitmap;
        lock (SkiaRenderGate.Sync)
        {
            bitmap = new SKBitmap(width, height);
            using var canvas = new SKCanvas(bitmap);

            DrawTouchButtonBackground(canvas, touchButton, wallpaperToUse, opacityToUse,
                wallpaperSource, width, height);

            var layers = foreground();
            if (layers != null)
                canvas.DrawBitmap(layers, new SKRect(0, 0, layers.Width, layers.Height),
                    new SKRect(0, 0, width, height), SKSamplingOptions.Default, paint: null);
            DrawUnavailableOverlay(canvas, touchButton, width, height);
            DrawRunningIndicator(canvas, touchButton, width, height);
        }

        touchButton.RenderedDisplayValue = value;
        bitmap.SetImmutable();

        PreviewRecipes.Register(bitmap, scale => RenderTouchButtonPreview(touchButton, config, width, height,
            wallpaperSource, scale));

        touchButton.RenderedImage = bitmap;
        return bitmap;
    }

    /// <summary>
    /// Renders a key like <see cref="RenderTouchButtonContent"/> for a new frame of its one animated
    /// layer <paramref name="animated"/>: the parts below and above that layer come from
    /// <paramref name="cache"/>, built on first use and again whenever the key, its wallpaper, its
    /// value or the folder badge setting changed, so a frame draws only the animated layer anew.
    /// A key that does not hold the layer (any more), or a folder back slot, is rendered in full.
    /// </summary>
    public static SKBitmap RenderTouchButtonAroundLayer(
        TouchButton touchButton,
        LoupedeckConfig config,
        int width,
        int height,
        SKRectI? wallpaperSource,
        LayerBase animated,
        AnimatedKeyCache cache)
    {
        ArgumentNullException.ThrowIfNull(touchButton);
        ArgumentNullException.ThrowIfNull(cache);

        var layers = touchButton.Layers;
        int split = layers?.IndexOf(animated) ?? -1;
        if (touchButton.IsFolderNavTile || split < 0)
            return RenderTouchButtonContent(touchButton, config, width, height, wallpaperSource);

        var (wallpaperToUse, opacityToUse) = ResolveWallpaper(config);
        bool folderBadge = ShowsFolderBadges(config);
        KeyInset inset = DialLabelGeometry.KeyInsetFor(config, touchButton, width);
        LoupixDeck.PluginSdk.AdjustmentValue? value = touchButton.DisplayValue;
        DialRenderContext? dial = value is { } v ? new DialRenderContext(null, v) : null;

        SKBitmap bitmap;
        lock (SkiaRenderGate.Sync)
        {
            if (cache.Disposed)
                return RenderTouchButtonContent(touchButton, config, width, height, wallpaperSource);

            // Read before building: an invalidation landing during the build rebuilds next frame.
            int generation = cache.Generation;
            if (cache.Under == null || cache.BuiltGeneration != generation ||
                !ReferenceEquals(cache.Split, animated) ||
                !ReferenceEquals(cache.Wallpaper, wallpaperToUse) || cache.WallpaperOpacity != opacityToUse ||
                cache.WallpaperSource != wallpaperSource || cache.FolderBadge != folderBadge || cache.Inset != inset ||
                !Equals(cache.Value, value) || cache.Width != width || cache.Height != height)
            {
                cache.Under?.Dispose();
                cache.Over?.Dispose();

                cache.Under = new SKBitmap(width, height);
                using (var under = new SKCanvas(cache.Under))
                {
                    DrawTouchButtonBackground(under, touchButton, wallpaperToUse, opacityToUse,
                        wallpaperSource, width, height);
                    DrawLayers(under, layers.Take(split), width, height, dial, inset);
                }

                cache.Over = new SKBitmap(width, height);
                using (var over = new SKCanvas(cache.Over))
                {
                    over.Clear(SKColors.Transparent);
                    DrawLayers(over, layers.Skip(split + 1), width, height, dial, inset);
                    if (folderBadge) DrawFolderBadgeIfLinked(over, touchButton, width, height);
                }

                cache.BuiltGeneration = generation;
                cache.Split = animated;
                cache.Wallpaper = wallpaperToUse;
                cache.WallpaperOpacity = opacityToUse;
                cache.WallpaperSource = wallpaperSource;
                cache.FolderBadge = folderBadge;
                cache.Inset = inset;
                cache.Value = value;
                cache.Width = width;
                cache.Height = height;
            }

            var keyRect = new SKRect(0, 0, width, height);
            bitmap = new SKBitmap(width, height);
            using var canvas = new SKCanvas(bitmap);
            canvas.DrawBitmap(cache.Under, keyRect, SKSamplingOptions.Default);
            DrawLayers(canvas, [animated], width, height, dial, inset);
            canvas.DrawBitmap(cache.Over, keyRect, SKSamplingOptions.Default);
            DrawUnavailableOverlay(canvas, touchButton, width, height);
            DrawRunningIndicator(canvas, touchButton, width, height);
        }

        touchButton.RenderedDisplayValue = value;
        bitmap.SetImmutable();

        PreviewRecipes.Register(bitmap, scale => RenderTouchButtonPreview(touchButton, config, width, height,
            wallpaperSource, scale));

        touchButton.RenderedImage = bitmap;
        return bitmap;
    }

    /// <summary>
    /// Lets the on-screen device view draw <paramref name="bitmap"/> again from its recording at
    /// any resolution (issue #251).
    /// </summary>
    internal static void RememberRecording(RecordedBitmap bitmap)
    {
        int width = bitmap.Width;
        int height = bitmap.Height;
        PreviewRecipes.Register(bitmap, scale =>
        {
            lock (SkiaRenderGate.Sync)
            {
                // The recipe runs after a delay, by which time the bitmap may have been replaced
                // and disposed along with its recording; the device image is then shown as is.
                if (bitmap.Picture is not { } picture) return null;

                return RenderPreviewBitmap(width, height, scale, canvas =>
                {
                    canvas.ClipRect(new SKRect(0, 0, width, height));
                    canvas.DrawPicture(picture);
                });
            }
        });
    }

    /// <summary>
    /// Draws an on-screen preview <paramref name="scale"/> times the size of a
    /// <paramref name="width"/>×<paramref name="height"/> device image straight into the Avalonia
    /// bitmap the view shows, sparing a Skia bitmap and the copy out of it. <paramref name="draw"/>
    /// draws in device pixels. Must be called under <see cref="SkiaRenderGate"/>.Sync.
    /// </summary>
    private static Bitmap RenderPreviewBitmap(int width, int height, double scale, Action<SKCanvas> draw)
    {
        var size = new PixelSize(
            Math.Max(1, (int)Math.Ceiling(width * scale)),
            Math.Max(1, (int)Math.Ceiling(height * scale)));
        var preview = new WriteableBitmap(size, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);

        using (ILockedFramebuffer frame = preview.Lock())
        {
            var info = new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var surface = SKSurface.Create(info, frame.Address, frame.RowBytes);
            if (surface == null)
            {
                preview.Dispose();
                return null;
            }

            surface.Canvas.Clear(SKColors.Transparent);
            surface.Canvas.Scale((float)scale);
            draw(surface.Canvas);
        }

        return preview;
    }

    /// <summary>
    /// Draws a key like <see cref="RenderTouchButtonContent"/>, but <paramref name="scale"/> times
    /// as large, for the on-screen device view only: the layout is the device's (layers are placed
    /// in device pixels), the text, symbols and pictures are drawn at the higher resolution.
    /// Nothing is published to the button; the result is not the image sent to the hardware.
    /// </summary>
    private static Bitmap RenderTouchButtonPreview(
        TouchButton touchButton,
        LoupedeckConfig config,
        int width,
        int height,
        SKRectI? wallpaperSource,
        double scale)
    {
        var (wallpaperToUse, opacityToUse) = ResolveWallpaper(config);

        lock (SkiaRenderGate.Sync)
        {
            return RenderPreviewBitmap(width, height, scale, canvas =>
            {
                DrawTouchButtonContent(canvas, touchButton, wallpaperToUse, opacityToUse, wallpaperSource, width, height,
                    ShowsFolderBadges(config), touchButton.ValueContext,
                    DialLabelGeometry.KeyInsetFor(config, touchButton, width));
                DrawUnavailableOverlay(canvas, touchButton, width, height);
                DrawRunningIndicator(canvas, touchButton, width, height);
            });
        }
    }

    /// <summary>Everything a key shows, in device pixels. Must be called under <see cref="SkiaRenderGate"/>.Sync.</summary>
    private static void DrawTouchButtonContent(
        SKCanvas canvas,
        TouchButton touchButton,
        SKBitmap wallpaper,
        double wallpaperOpacity,
        SKRectI? wallpaperSource,
        int width,
        int height,
        bool showFolderBadge,
        DialRenderContext? valueContext,
        KeyInset inset = default)
    {
        if (touchButton.IsFolderNavTile)
        {
            DrawFolderBackTileBackground(canvas, wallpaper, wallpaperSource, width, height);
            DrawFolderNavChevron(canvas, touchButton.FolderNavTile, width, height);
        }
        else
        {
            DrawTouchButtonBackground(canvas, touchButton, wallpaper, wallpaperOpacity,
                wallpaperSource, width, height);

            DrawLayers(canvas, touchButton.Layers, width, height, valueContext, inset);
            if (showFolderBadge) DrawFolderBadgeIfLinked(canvas, touchButton, width, height);
        }
    }

    /// <summary>Whether the active workspace shows the folder badge on keys that open a custom folder.</summary>
    public static bool ShowsFolderBadges(LoupedeckConfig config) => config?.ActiveWorkspace?.ShowFolderBadges ?? true;

    /// <summary>
    /// Sampling for a wallpaper cutout: the device draws it 1:1, where the default is exact; a
    /// preview drawn larger (<see cref="RenderTouchButtonPreview"/>) smooths it instead of
    /// showing blocky pixels.
    /// </summary>
    private static SKSamplingOptions WallpaperSampling(SKCanvas canvas)
    {
        return canvas.TotalMatrix.ScaleX > 1.01f ? new SKSamplingOptions(SKCubicResampler.Mitchell) : SKSamplingOptions.Default;
    }

    /// <summary>
    /// Paints what sits BEHIND a key's layers: the explicit background colour, or the key's cutout
    /// of the page wallpaper plus its dim, or nothing. Split out of
    /// <see cref="RenderTouchButtonContent"/> so a caller that already has a background on screen —
    /// an animated wallpaper pushing whole panel frames — can draw the layers over it without
    /// re-deciding this, and without a second write to the display.
    ///
    /// Must be called under <see cref="SkiaRenderGate"/>.Sync, like everything else that draws.
    /// </summary>
    private static void DrawTouchButtonBackground(
        SKCanvas canvas,
        TouchButton touchButton,
        SKBitmap wallpaper,
        double opacity,
        SKRectI? wallpaperSource,
        int width,
        int height)
    {
        // An explicitly enabled background is drawn over the page wallpaper. Opaque, it covers the
        // wallpaper completely; with a reduced alpha the wallpaper shows through (issue #692), the
        // same way the animated-wallpaper path blends it. Off (the default) leaves the wallpaper visible.
        var backColor = touchButton.BackColor.ToSKColor();
        if (touchButton.BackgroundEnabled && backColor.Alpha == 255)
        {
            canvas.Clear(backColor);
            return;
        }

        if (ReferenceEquals(wallpaper, WallpaperBehindKeys))
        {
            canvas.Clear(SKColors.Transparent);
        }
        else if (wallpaper != null && wallpaperSource is { } source)
        {
            // The caller says which part of the panel-wide wallpaper this key covers
            // (device.GetWallpaperKeyRect). It has to come from there rather than from
            // index * width: the grid is not always gapless, and it does not always
            // start at the wallpaper's origin — the Razer and CT grids sit 60px in, so
            // the wallpaper stays continuous with the side strips across the bezel.
            var srcRect = new SKRect(source.Left, source.Top, source.Right, source.Bottom);
            var destRect = new SKRect(0, 0, width, height);

            // Draw Wallpaper Cutout
            canvas.DrawBitmap(wallpaper, srcRect, destRect, WallpaperSampling(canvas), paint: null);

            // Semi-transparent background
            using var paint = new SKPaint();

            paint.Color = new SKColor(0, 0, 0, (byte)(255 * opacity));

            canvas.DrawRect(destRect, paint);
        }
        else
        {
            // No background and no wallpaper: a bare black key. Black rather than transparent
            // because this bitmap is also the UI mirror — DrawTouchButton hands it to the device
            // and keeps it on TouchButton.RenderedImage, which the on-screen device layouts bind.
            // The panel renders transparent as black, so the two agreed on hardware and disagreed
            // on screen, where a bare key vanished into the window instead of looking like a key.
            canvas.Clear(SKColors.Black);
        }

        if (touchButton.BackgroundEnabled)
        {
            using var background = new SKPaint { Color = backColor };
            canvas.DrawRect(new SKRect(0, 0, width, height), background);
        }
    }

    /// <summary>
    /// Background of a custom folder's Back tile (issue #249): the key's wallpaper cutout darkened
    /// like the plugin menu Back tile, or black without a wallpaper. Under the render gate.
    /// </summary>
    private static void DrawFolderBackTileBackground(SKCanvas canvas, SKBitmap wallpaper, SKRectI? wallpaperSource,
        int width, int height)
    {
        if (ReferenceEquals(wallpaper, WallpaperBehindKeys))
        {
            canvas.Clear(new SKColor(0, 0, 0, FolderBackTileDim));
            return;
        }

        canvas.Clear(SKColors.Black);
        if (wallpaper == null || wallpaperSource is not { } source) return;

        var destRect = new SKRect(0, 0, width, height);
        canvas.DrawBitmap(wallpaper, new SKRect(source.Left, source.Top, source.Right, source.Bottom), destRect,
            WallpaperSampling(canvas), paint: null);

        using var paint = new SKPaint();
        paint.Color = new SKColor(0, 0, 0, FolderBackTileDim);
        canvas.DrawRect(destRect, paint);
    }

    private const byte FolderBackTileDim = 160;

    /// <summary>
    /// Dims a key bound to a command of a plugin that reported itself unavailable (see
    /// <see cref="Services.Plugins.PluginAvailability"/>) and marks it with a "link-off" symbol in
    /// the bottom-right corner. Drawn over the finished key, so cached parts never hold it.
    /// Must be called under <see cref="SkiaRenderGate"/>.Sync.
    /// </summary>
    private static void DrawUnavailableOverlay(SKCanvas canvas, TouchButton touchButton, int width, int height)
    {
        if (touchButton.IsFolderNavTile || !Services.Plugins.PluginAvailability.IsUnavailable(touchButton.Command))
            return;

        using var dim = new SKPaint();
        dim.Color = new SKColor(0, 0, 0, 150);
        canvas.DrawRect(0, 0, width, height, dim);

        float unit = Math.Min(width, height) / 90f;
        float size = 24 * unit;
        float margin = 5 * unit;
        DrawSymbolGlyph(canvas, "link-off", SKRect.Create(width - size - margin, height - size - margin, size, size),
            SKColors.White);
    }

    /// <summary>
    /// Draws the running dot of an application key (issue #568) in the bottom-left corner: green
    /// while the launched program runs, orange while it has focus. Drawn over the finished key like
    /// <see cref="DrawUnavailableOverlay"/>, so no cached part holds a stale dot.
    /// Must be called under <see cref="SkiaRenderGate"/>.Sync.
    /// </summary>
    private static void DrawRunningIndicator(SKCanvas canvas, TouchButton touchButton, int width, int height)
    {
        SKColor color;
        switch (touchButton.RunningIndicator)
        {
            // Vivid colours far apart in hue: a small dot on a key LCD loses subtle differences.
            case RunningIndicatorState.Running:
                color = new SKColor(0x00, 0xFF, 0x3C);
                break;
            case RunningIndicatorState.Active:
                color = new SKColor(0xFF, 0x91, 0x00);
                break;
            default:
                return;
        }

        if (touchButton.IsFolderNavTile) return;

        float unit = Math.Min(width, height) / 90f;
        float radius = 6 * unit;
        float ring = Math.Max(1.5f, 2f * unit);
        float edge = Math.Max(1f, unit);
        float outer = radius + ring + edge;

        // Inset from the corner so the dot sits on the key rather than in its very edge. The
        // centre is snapped to a pixel centre, so the rim is antialiased the same on every side.
        float margin = 12 * unit;
        float centerX = MathF.Floor(margin + outer) + 0.5f;
        float centerY = MathF.Floor(height - margin - outer) + 0.5f;

        // Filled discs stacked from the outside in, rather than strokes: each edge is antialiased
        // once against a solid colour, where overlapping thin strokes blend into a frayed rim.
        // The white ring sets the colour apart from the key; the dark edge keeps the ring
        // visible on a light key.
        using var paint = new SKPaint();
        paint.IsAntialias = true;
        paint.Style = SKPaintStyle.Fill;

        paint.Color = new SKColor(0, 0, 0, 200);
        canvas.DrawCircle(centerX, centerY, outer, paint);
        paint.Color = SKColors.White;
        canvas.DrawCircle(centerX, centerY, radius + ring, paint);
        paint.Color = color;
        canvas.DrawCircle(centerX, centerY, radius, paint);
    }

    /// <summary>
    /// Draws a small folder glyph in the top-right corner of a key whose command opens a custom
    /// folder (issue #249), so a folder button stays recognisable however the user styles it.
    /// </summary>
    private static void DrawFolderBadgeIfLinked(SKCanvas canvas, TouchButton touchButton, int width, int height)
    {
        if (!Services.Folders.FolderCommand.OpensFolder(touchButton.Command)) return;

        float unit = Math.Min(width, height) / 90f;
        float right = width - (6 * unit);
        float top = 6 * unit;
        float bodyWidth = 20 * unit;
        float bodyHeight = 14 * unit;
        float left = right - bodyWidth;

        using var builder = new SKPathBuilder();
        builder.MoveTo(left, top + (2 * unit));
        builder.LineTo(left + (8 * unit), top + (2 * unit));
        builder.LineTo(left + (10 * unit), top + (4 * unit));
        builder.LineTo(right, top + (4 * unit));
        builder.LineTo(right, top + bodyHeight + (2 * unit));
        builder.LineTo(left, top + bodyHeight + (2 * unit));
        builder.Close();
        using var path = builder.Detach();

        using var fill = new SKPaint();
        fill.Color = new SKColor(0xFF, 0xC1, 0x07);
        fill.IsAntialias = true;
        fill.Style = SKPaintStyle.Fill;

        using var outline = new SKPaint();
        outline.Color = new SKColor(0, 0, 0, 180);
        outline.IsAntialias = true;
        outline.Style = SKPaintStyle.Stroke;
        outline.StrokeWidth = Math.Max(1f, 1.5f * unit);

        canvas.DrawPath(path, fill);
        canvas.DrawPath(path, outline);
    }

    /// <summary>
    /// Renders only a key's layers, on a fully transparent background, so the result can be
    /// composited over a background that already exists — a video wallpaper frame, in practice.
    ///
    /// Compositing this over that background matches drawing the layers straight onto it, because
    /// every layer draws with plain source-over and nothing in the layer path clears, blends or
    /// saves a layer. Keep it that way: introduce a blend mode below and the equivalence quietly
    /// stops holding.
    ///
    /// It is equal, not bit-equal. Going through a premultiplied intermediate rounds twice, which
    /// was measured to differ by at most 1/255 on a handful of antialiased edge pixels — only where
    /// antialiased strokes overlap, e.g. outlined text (17 of 32400 bytes on a 90×90 key, all
    /// delta 1; flat and semi-transparent content came out bit-identical).
    ///
    /// The bitmap is premultiplied (the default), which the image layer depends on — an opaque
    /// alpha type would turn the untouched area into solid black instead of transparency.
    /// Callers own the returned bitmap; unlike <see cref="RenderTouchButtonContent"/> this does
    /// not publish to <see cref="TouchButton.RenderedImage"/>, since it is not what the key looks
    /// like on its own.
    /// </summary>
    public static SKBitmap RenderTouchButtonForeground(TouchButton touchButton, int width, int height,
        bool showFolderBadge = true, KeyInset inset = default)
    {
        ArgumentNullException.ThrowIfNull(touchButton);

        lock (SkiaRenderGate.Sync)
        {
            var bitmap = new SKBitmap(width, height);
            using var canvas = new SKCanvas(bitmap);
            canvas.Clear(SKColors.Transparent);
            if (touchButton.IsFolderNavTile)
            {
                DrawFolderNavChevron(canvas, touchButton.FolderNavTile, width, height);
            }
            else
            {
                DrawLayers(canvas, touchButton.Layers, width, height, touchButton.ValueContext, inset);
                if (showFolderBadge) DrawFolderBadgeIfLinked(canvas, touchButton, width, height);
            }
            return bitmap;
        }
    }

    /// <summary>
    /// Renders the panel of a touch page of the active workspace, shown or not: its wallpaper and its
    /// keys, without the content of the side strips. The caller owns the bitmap. Unlike
    /// <see cref="RenderTouchButtonContent"/> this leaves <see cref="TouchButton.RenderedImage"/> alone.
    /// </summary>
    /// <param name="background">The page whose wallpaper to draw, for a folder page, which has none; null for its own.</param>
    public static SKBitmap RenderTouchPage(TouchButtonPage page, LoupedeckConfig config,
        LoupedeckDevice.Device.LoupedeckDevice device, TouchButtonPage background = null)
    {
        ArgumentNullException.ThrowIfNull(page);

        int width = config.Geometry.PanelWidth;
        int height = config.Geometry.PanelHeight;
        background ??= page;
        TouchButtonPage source = background.HasOwnBackground() || !config.InheritWallpaperFromPreviousPage
            ? background
            : TouchButtonPage.FindWallpaperSource(config.TouchButtonPages, config.TouchButtonPages.IndexOf(background)) ?? background;
        SKBitmap wallpaper = GetOrBakeSlot(source.MainWallpaper, width, height);
        double opacity = source.MainWallpaper?.Opacity ?? 0;

        lock (SkiaRenderGate.Sync)
        {
            SKBitmap bitmap = new(width, height);
            using SKCanvas canvas = new(bitmap);
            canvas.Clear(SKColors.Black);

            foreach (TouchButton key in page.TouchButtons.Where(k => k.Index < config.Geometry.GridSlots))
            {
                using SKBitmap keyBitmap = new(device.KeySize, device.KeySize);
                using (SKCanvas keyCanvas = new(keyBitmap))
                {
                    DrawTouchButtonContent(keyCanvas, key, wallpaper, opacity, device.GetWallpaperKeyRect(key.Index),
                        device.KeySize, device.KeySize, ShowsFolderBadges(config), key.ValueContext,
                        DialLabelGeometry.KeyInsetFor(config, key, device.KeySize));
                }

                SKRectI place = device.GetWallpaperKeyRect(key.Index);
                canvas.DrawBitmap(keyBitmap, place.Left, place.Top);
            }

            return bitmap;
        }
    }

    /// <summary>
    /// Renders a Live S dial label (<see cref="RotaryButton.DialLabel"/>) on a transparent
    /// <paramref name="width"/>×<paramref name="height"/> bitmap: its background colour when enabled,
    /// whose alpha lets the key below show through, then its layers. Publishes the result to the
    /// label's <see cref="TouchButton.RenderedImage"/>, which the device view binds and the key
    /// overlay draws.
    /// </summary>
    public static SKBitmap RenderDialLabel(TouchButton label, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(label);

        SKBitmap bitmap;
        lock (SkiaRenderGate.Sync)
        {
            bitmap = new SKBitmap(width, height);
            using var canvas = new SKCanvas(bitmap);
            canvas.Clear(label.BackgroundEnabled ? label.BackColor.ToSKColor() : SKColors.Transparent);
            DrawLayers(canvas, label.Layers, width, height, label.ValueContext);
        }

        bitmap.SetImmutable();
        label.RenderedImage = bitmap;
        return bitmap;
    }

    /// <summary>
    /// Draws a dial label over the left edge of a key whose top-left corner is at
    /// (<paramref name="x"/>, <paramref name="y"/>), with a soft shadow that lifts it off the key.
    /// Must be called under <see cref="SkiaRenderGate"/>.Sync.
    /// </summary>
    public static void DrawDialLabelOverlay(SKCanvas canvas, SKBitmap label, int x, int y)
    {
        using var paint = new SKPaint();
        paint.ImageFilter = DialLabelShadow;
        canvas.DrawBitmap(label, x, y, SKSamplingOptions.Default, paint);
    }

    // One filter for every label draw: the video wallpaper draws the labels on every frame.
    private static readonly SKImageFilter DialLabelShadow =
        SKImageFilter.CreateDropShadow(2, 0, 2, 2, new SKColor(0, 0, 0, 170));

    /// <summary>Largest editor-frame extent (canvas px). The frame's longer side maps
    /// to this; the shorter side scales proportionally. A square 90×90 button yields a
    /// 300×300 frame (scale 3.333), matching the original fixed layout.</summary>
    public const int EditorFrameExtent = 300;

    /// <summary>
    /// Computes the editor frame geometry for a device surface of
    /// <paramref name="deviceWidth"/>×<paramref name="deviceHeight"/>: a uniform
    /// canvas-px-per-device-px scale (so aspect is preserved) and the resulting
    /// frame width/height. Used by both the renderer and the View's overlay math.
    /// </summary>
    public static (float Scale, float FrameWidth, float FrameHeight) ComputeEditorFrame(int deviceWidth, int deviceHeight)
    {
        var scale = EditorFrameExtent / (float)Math.Max(deviceWidth, deviceHeight);
        return (scale, deviceWidth * scale, deviceHeight * scale);
    }

    /// <summary>
    /// Renders the touch-button settings dialog preview: a
    /// <paramref name="canvasWidth"/>×<paramref name="canvasHeight"/> bitmap with the
    /// centered device frame in the middle and a bleed margin around it. Layers may
    /// extend into that bleed so the user can drag images past the button edge — frame
    /// clipping happens only on the device-side render produced by
    /// <see cref="RenderTouchButtonContent"/>.
    /// </summary>
    public static SKBitmap RenderEditorCanvas(
        TouchButton touchButton,
        LoupedeckConfig config,
        int canvasWidth = 450,
        int canvasHeight = 450,
        int deviceWidth = 90,
        int deviceHeight = 90,
        bool drawGrid = false,
        int gridStepDevice = 10,
        int segmentCount = 0,
        DialRenderContext? dial = null,
        bool roundMask = false,
        WheelSplitMode wheelSplit = WheelSplitMode.None,
        int wheelSegment = -1,
        IReadOnlyList<TouchButton> wheelSegments = null,
        TouchButton wheelShared = null,
        int wheelHover = -1,
        bool wheelDividers = true)
    {
        ArgumentNullException.ThrowIfNull(touchButton);

        var bmp = new SKBitmap(canvasWidth, canvasHeight);
        using var canvas = new SKCanvas(bmp);
        DrawEditorCanvas(canvas, touchButton, canvasWidth, canvasHeight, deviceWidth, deviceHeight,
            drawGrid, gridStepDevice, segmentCount, dial, roundMask, wheelSplit, wheelSegment, wheelSegments,
            wheelShared, wheelHover, wheelDividers);
        return bmp;
    }

    /// <summary>
    /// Draws what <see cref="RenderEditorCanvas"/> renders onto a caller-owned canvas of
    /// <paramref name="canvasWidth"/>×<paramref name="canvasHeight"/>, so a caller that redraws
    /// often can reuse its pixel buffer instead of allocating one per frame.
    /// <para>For a split wheel (<paramref name="wheelSplit"/>) the preview is the whole wheel as the
    /// device shows it: the all-segments surface (<paramref name="wheelShared"/>) behind and in
    /// front, the segments (<paramref name="wheelSegments"/>, all canvases in segment order) clipped
    /// to their areas. <paramref name="touchButton"/> is the edited surface: segment
    /// <paramref name="wheelSegment"/>, outlined, with the rest of the wheel shaded, or with -1 the
    /// all-segments surface. The composition itself is the device's, so what covers what is the
    /// same.</para>
    /// <para><paramref name="fitWidth"/> is the width icons and pictures are sized against, for a
    /// key beside a dial label (see <see cref="ShrinkToSurface"/>); 0 sizes them against the surface.</para>
    /// </summary>
    public static void DrawEditorCanvas(
        SKCanvas canvas,
        TouchButton touchButton,
        int canvasWidth,
        int canvasHeight,
        int deviceWidth,
        int deviceHeight,
        bool drawGrid = false,
        int gridStepDevice = 10,
        int segmentCount = 0,
        DialRenderContext? dial = null,
        bool roundMask = false,
        WheelSplitMode wheelSplit = WheelSplitMode.None,
        int wheelSegment = -1,
        IReadOnlyList<TouchButton> wheelSegments = null,
        TouchButton wheelShared = null,
        int wheelHover = -1,
        bool wheelDividers = true,
        Func<int, DialRenderContext> stripZoneDial = null,
        Func<SKBitmap> underlay = null,
        int fitWidth = 0)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(touchButton);

        var (scale, frameW, frameH) = ComputeEditorFrame(deviceWidth, deviceHeight);

        // Transparent outside the button frame — the editor window paints the
        // theme-aware canvas background (and plate shadow) behind this bitmap.
        canvas.Clear(SKColors.Transparent);

        var frameOffsetX = (canvasWidth - frameW) / 2f;
        var frameOffsetY = (canvasHeight - frameH) / 2f;
        var frameRect = new SKRect(frameOffsetX, frameOffsetY,
            frameOffsetX + frameW, frameOffsetY + frameH);

        var frame = new EditorFrame(frameOffsetX, frameOffsetY, scale, frameRect, deviceWidth, deviceHeight,
            fitWidth);
        bool split = wheelSplit != WheelSplitMode.None && wheelSegments != null;

        if (split)
        {
            // Exactly what the device draws (RenderWheelSegments), back to front: the all-segments
            // surface's background and the layers behind the segments, the segments, the dividers,
            // the layers in front. Nothing is see-through that is not see-through on the wheel, so
            // a segment's background or an opaque layer in front covers here as it does there.
            bool editingShared = wheelSegment < 0;
            TouchButton shared = editingShared ? touchButton : wheelShared;

            using (var bgPaint = new SKPaint
                   {
                       Color = shared is { BackgroundEnabled: true } ? shared.BackColor.ToSKColor() : SKColors.Black
                   })
            {
                canvas.DrawRect(frameRect, bgPaint);
            }

            DrawEditorSurface(canvas, shared, frame, dial, area: null, faded: false, fillBackground: false,
                layer => layer.BehindSegments);

            for (int i = 0; i < wheelSegments.Count; i++)
            {
                TouchButton surface = i == wheelSegment ? touchButton : wheelSegments[i];
                using var area = WheelSplitGeometry.SegmentPath(wheelSplit, i, deviceWidth);
                DrawEditorSurface(canvas, surface, frame, dial, area, faded: false,
                    fillBackground: surface is { BackgroundEnabled: true });
            }

            if (wheelDividers)
                DrawEditorDividers(canvas, frame, wheelSplit);
            DrawEditorSurface(canvas, shared, frame, dial, area: null, faded: false, fillBackground: false,
                layer => !layer.BehindSegments);

            // Editing one segment: the rest of the wheel is shaded, so the segment stands out
            // without changing what it shows.
            if (!editingShared)
                ShadeOutsideSegment(canvas, frame, wheelSplit, wheelSegment);
        }
        else if (underlay != null)
        {
            // A Live S dial label: the key it sits on shows through wherever the label is
            // transparent, as on the device.
            lock (SkiaRenderGate.Sync)
            {
                if (underlay() is { } below)
                {
                    var source = new SKRect(0, 0, Math.Min(deviceWidth, below.Width), Math.Min(deviceHeight, below.Height));
                    canvas.DrawBitmap(below, source, frameRect, SKSamplingOptions.Default, paint: null);
                }
                else
                {
                    using var black = new SKPaint { Color = SKColors.Black };
                    canvas.DrawRect(frameRect, black);
                }
            }

            if (touchButton.BackgroundEnabled)
            {
                using var background = new SKPaint { Color = touchButton.BackColor.ToSKColor() };
                canvas.DrawRect(frameRect, background);
            }

            DrawEditorSurface(canvas, touchButton, frame, dial, area: null, faded: false, fillBackground: false);
        }
        else
        {
            DrawEditorSurface(canvas, touchButton, frame, dial, area: null, faded: false, fillBackground: true,
                zoneDial: stripZoneDial);
        }

        // A round screen (the CT wheel) only shows the inscribed circle: dim the corners the
        // glass hides and outline the visible edge, so the user places content where it shows.
        if (roundMask)
        {
            // A round rect with a radius of half the side is the inscribed circle.
            using SKRoundRect circle = new(frameRect, frameRect.Width / 2f, frameRect.Height / 2f);
            canvas.Save();
            canvas.ClipRoundRect(circle, SKClipOperation.Difference, antialias: true);
            using (var dim = new SKPaint { Color = new SKColor(0, 0, 0, 0x99) })
            {
                canvas.DrawRect(frameRect, dim);
            }
            canvas.Restore();

            using var edge = new SKPaint
            {
                Color = new SKColor(255, 255, 255, 0x80), StrokeWidth = 1,
                IsAntialias = true, Style = SKPaintStyle.Stroke
            };
            canvas.DrawOval(frameRect, edge);
        }

        if (split && wheelHover >= 0 && wheelHover != wheelSegment)
            DrawWheelSegmentHover(canvas, frame, wheelSplit, wheelHover);
        if (split && wheelSegment >= 0)
            DrawWheelSegmentOutline(canvas, frame, wheelSplit, wheelSegment);

        // Optional alignment grid, drawn on top of the layers but kept subtle so it
        // never competes with the content. Lines are spaced in device pixels and
        // mapped to canvas space so they line up with the snap lattice.
        if (drawGrid && gridStepDevice > 0)
        {
            using var gridPaint = new SKPaint
            {
                Color = new SKColor(255, 255, 255, 38),
                StrokeWidth = 1,
                IsAntialias = false,
                Style = SKPaintStyle.Stroke
            };

            for (var dx = 0; dx <= deviceWidth; dx += gridStepDevice)
            {
                var x = frameOffsetX + (dx * scale);
                canvas.DrawLine(x, frameOffsetY, x, frameOffsetY + frameH, gridPaint);
            }

            for (var dy = 0; dy <= deviceHeight; dy += gridStepDevice)
            {
                var y = frameOffsetY + (dy * scale);
                canvas.DrawLine(frameOffsetX, y, frameOffsetX + frameW, y, gridPaint);
            }

            // Segment dividers (free-draw side strips): stronger horizontal lines marking
            // the boundaries between the tap zones, so the three segments read clearly.
            // Gated on the grid toggle, per the editor's "show only with grid" behaviour.
            if (segmentCount > 1)
            {
                using var segPaint = new SKPaint
                {
                    Color = new SKColor(91, 155, 213, 220),
                    StrokeWidth = 2,
                    IsAntialias = false,
                    Style = SKPaintStyle.Stroke
                };

                for (var k = 1; k < segmentCount; k++)
                {
                    var dy = deviceHeight * k / (float)segmentCount;
                    var y = frameOffsetY + (dy * scale);
                    canvas.DrawLine(frameOffsetX, y, frameOffsetX + frameW, y, segPaint);
                }
            }
        }
    }

    /// <summary>
    /// Returns the on-canvas (editor-preview) rectangle that a layer currently occupies.
    /// Used by the View to position the selection overlay. Returns null if the layer has
    /// no resolvable geometry (e.g. image with missing asset).
    /// </summary>
    public static SKRect? GetLayerEditorBounds(
        LayerBase layer,
        int canvasWidth = 450,
        int canvasHeight = 450,
        int deviceWidth = 90,
        int deviceHeight = 90,
        int fitWidth = 0)
    {
        if (layer == null || !layer.Visible) return null;

        var deviceRect = GetLayerDeviceRect(layer, deviceWidth, deviceHeight, fitWidth);
        if (deviceRect == null) return null;

        var (scale, frameW, frameH) = ComputeEditorFrame(deviceWidth, deviceHeight);
        var frameOffsetX = (canvasWidth - frameW) / 2f;
        var frameOffsetY = (canvasHeight - frameH) / 2f;
        var dr = deviceRect.Value;
        return new SKRect(
            frameOffsetX + (dr.Left * scale),
            frameOffsetY + (dr.Top * scale),
            frameOffsetX + (dr.Right * scale),
            frameOffsetY + (dr.Bottom * scale));
    }

    /// <summary>
    /// Returns the bounding rectangle of a layer in 90×90 device-pixel space.
    /// Mirrors the geometry math used in <see cref="DrawImageLayerExtended"/> /
    /// <see cref="DrawSymbolLayer"/> so the selection overlay always matches
    /// the rendered output.
    /// </summary>
    internal static SKRect? GetLayerDeviceRect(LayerBase layer, int deviceW, int deviceH, int fitWidth = 0)
    {
        switch (layer)
        {
            case ImageLayer image:
            {
                var bmp = image.CachedImage;
                if (bmp == null && !string.IsNullOrEmpty(image.AssetRelativePath) && AssetResolver != null)
                {
                    bmp = AssetResolver(image.AssetRelativePath);
                    image.SetResolvedImage(bmp);
                }
                if (bmp == null) return null;

                return ImageLayerDeviceRect(image, bmp.Width, bmp.Height, deviceW, deviceH, fitWidth);
            }
            case SymbolLayer symbol:
                return CenteredSquareRect(symbol, deviceW, deviceH, fitWidth);
            case TextLayer text:
                return MeasureTextDeviceRect(text, deviceW, deviceH);
            case DialIndicatorLayer indicator:
                return CenteredSquareRect(indicator, deviceW, deviceH, fitWidth);
            case PluginLayer plugin:
            {
                var bmp = plugin.RenderedBitmap;
                if (bmp is not { Width: > 0, Height: > 0 }) return null;

                return FittedLayerRect(plugin, bmp.Width, bmp.Height, deviceW, deviceH, fitWidth);
            }
            default:
                return null;
        }
    }

    /// <summary>
    /// <see cref="GetLayerDeviceRect"/> for an image layer whose picture may not be loaded: then only
    /// its size is read, so measuring many layers neither decodes their pictures nor keeps them in
    /// memory. Null when the picture cannot be found.
    /// </summary>
    internal static SKRect? GetImageLayerDeviceRectWithoutLoading(ImageLayer image, int deviceW, int deviceH)
    {
        SKSizeI? size = image.CachedImage is { } bmp
            ? SourceSizeOf(bmp)
            : string.IsNullOrEmpty(image.AssetRelativePath) ? null : AssetSizeResolver?.Invoke(image.AssetRelativePath);

        return size is { Width: > 0, Height: > 0 } picture
            ? ImageLayerDeviceRect(image, picture.Width, picture.Height, deviceW, deviceH)
            : null;
    }

    /// <summary>
    /// Where <paramref name="image"/> is drawn when its picture is <paramref name="pictureWidth"/> ×
    /// <paramref name="pictureHeight"/> pixels: its source rectangle, or the whole picture, fitted into
    /// the device rect, then scaled and moved by the layer.
    /// </summary>
    private static SKRect ImageLayerDeviceRect(ImageLayer image, int pictureWidth, int pictureHeight,
        int deviceW, int deviceH, int fitWidth = 0)
    {
        float srcW, srcH;
        if (!image.SourceRect.IsEmpty &&
            image.SourceRect.Width > 0 && image.SourceRect.Height > 0)
        {
            srcW = image.SourceRect.Width;
            srcH = image.SourceRect.Height;
        }
        else
        {
            srcW = pictureWidth;
            srcH = pictureHeight;
        }

        return FittedLayerRect(image, srcW, srcH, deviceW, deviceH, fitWidth);
    }

    /// <summary>
    /// Returns the bounding rectangle (in device-pixel space) that the given text
    /// layer occupies when rendered by <see cref="DrawTextAt"/>. Mirrors the same
    /// font metrics + wrap logic so the editor selection overlay tracks the text.
    /// </summary>
    /// <summary>
    /// Returns the text-layout box rectangle in device-pixel space. This is the
    /// area the renderer wraps text into; the selection overlay tracks it so the
    /// user can drag the corners/edges to enlarge or shrink the wrap area.
    /// </summary>
    private static SKRect MeasureTextDeviceRect(TextLayer layer, int deviceW, int deviceH)
    {
        var (boxLeft, boxTop) = TextBoxOrigin(layer, deviceW, deviceH);
        return new SKRect(boxLeft, boxTop,
            boxLeft + layer.ResolveBoxWidth(deviceW),
            boxTop + layer.ResolveBoxHeight(deviceH));
    }

    /// <summary>
    /// Editor-canvas variant of <see cref="DrawImageLayer"/> that does NOT pre-render to
    /// a clipped 90×90 surface — it lets the image overflow the device area so the user
    /// can see what they're dragging past the frame.
    /// </summary>
    private static void DrawImageLayerExtended(SKCanvas canvas, ImageLayer layer, int deviceW, int deviceH,
        int fitWidth = 0)
    {
        var bmp = layer.CachedImage;
        if (bmp == null && !string.IsNullOrEmpty(layer.AssetRelativePath) && AssetResolver != null)
        {
            bmp = AssetResolver(layer.AssetRelativePath);
            layer.SetResolvedImage(bmp);
        }
        if (bmp == null) return;

        SKRect srcRect;
        if (!layer.SourceRect.IsEmpty &&
            layer.SourceRect.Width > 0 && layer.SourceRect.Height > 0)
        {
            srcRect = layer.SourceRect.ToSKRect();
        }
        else
        {
            SKSizeI source = SourceSizeOf(bmp);
            srcRect = new SKRect(0, 0, source.Width, source.Height);
        }

        SKRect dst = FittedLayerRect(layer, srcRect.Width, srcRect.Height, deviceW, deviceH, fitWidth);
        SKRect pixelRect = ToBitmapPixels(bmp, srcRect);
        canvas.DrawBitmap(bmp, pixelRect, dst,
            SamplingFor(pixelRect.Width, pixelRect.Height, dst.Width, dst.Height), paint: null);
    }

    /// <summary>
    /// Iterates the layer collection in order (later entries paint on top) and
    /// dispatches to the appropriate per-layer renderer.
    /// </summary>
    private static void DrawLayers(SKCanvas canvas,
        IEnumerable<LayerBase> layers,
        int width, int height, DialRenderContext? dial = null, KeyInset inset = default)
    {
        if (layers == null) return;

        // A key under a dial label lays its layers out beside the label, as on a narrower key.
        // Icons and pictures keep the size they have on the whole key (issue #708).
        int saved = canvas.Save();
        int maxTextWidth = 0;
        int fitWidth = 0;
        if (inset.Left > 0)
        {
            fitWidth = width;
            canvas.Translate(inset.Left, 0);
            width = Math.Max(1, width - inset.Left);
            canvas.ClipRect(new SKRect(0, 0, width, height));
            maxTextWidth = width;
        }

        foreach (var layer in layers)
        {
            if (layer == null || !layer.Visible) continue;

            switch (layer)
            {
                case ImageLayer image:
                    DrawImageLayer(canvas, image, width, height, fitWidth);
                    break;
                case TextLayer text:
                    DrawTextLayer(canvas, text, width, height, dial, maxTextWidth);
                    break;
                case SymbolLayer symbol:
                    DrawSymbolLayer(canvas, symbol, width, height, fitWidth);
                    break;
                case PluginLayer plugin:
                    DrawPluginLayer(canvas, plugin, width, height, fitWidth);
                    break;
                case DialIndicatorLayer indicator:
                    DrawDialIndicatorLayer(canvas, indicator, width, height, dial?.Normalized, fitWidth);
                    break;
            }
        }

        canvas.RestoreToCount(saved);
    }

    private static void DrawImageLayer(SKCanvas canvas, ImageLayer layer, int width, int height, int fitWidth = 0)
    {
        var bmp = layer.CachedImage;
        if (bmp == null && !string.IsNullOrEmpty(layer.AssetRelativePath) && AssetResolver != null)
        {
            bmp = AssetResolver(layer.AssetRelativePath);
            layer.SetResolvedImage(bmp);
        }
        if (bmp == null) return;

        // Draw directly onto the target canvas so layer alpha composites correctly.
        // The previous approach materialised an intermediate SKBitmap with the source's
        // AlphaType — for opaque sources (e.g. JPEG) the "transparent" surrounding area
        // stayed fully opaque black and overwrote any layers drawn beneath this one.
        SKSizeI source = SourceSizeOf(bmp);
        var srcRect = (!layer.SourceRect.IsEmpty &&
                       layer.SourceRect.Width > 0 && layer.SourceRect.Height > 0)
            ? layer.SourceRect.ToSKRect()
            : new SKRect(0, 0, source.Width, source.Height);

        SKRect dst = FittedLayerRect(layer, srcRect.Width, srcRect.Height, width, height, fitWidth);

        canvas.Save();
        canvas.ClipRect(new SKRect(0, 0, width, height));
        SKRect pixelRect = ToBitmapPixels(bmp, srcRect);
        canvas.DrawBitmap(bmp, pixelRect, dst,
            SamplingFor(pixelRect.Width, pixelRect.Height, dst.Width, dst.Height), paint: null);
        canvas.Restore();
    }

    /// <summary>
    /// Where a layer that is fitted into the surface (a picture, a plugin bitmap) of
    /// <paramref name="sourceWidth"/> × <paramref name="sourceHeight"/> is drawn on a surface of
    /// <paramref name="width"/> × <paramref name="height"/>: fitted, then scaled and moved by the layer.
    /// A <paramref name="fitWidth"/> wider than the surface sizes the layer as on that width instead
    /// (see <see cref="ShrinkToSurface"/>).
    /// </summary>
    private static SKRect FittedLayerRect(LayerBase layer, float sourceWidth, float sourceHeight,
        int width, int height, int fitWidth)
    {
        var fit = Math.Min(Math.Max(width, fitWidth) / sourceWidth, height / sourceHeight);
        var dstW = sourceWidth * fit * (float)Math.Max(0.01, layer.EffectiveScaleX);
        var dstH = sourceHeight * fit * (float)Math.Max(0.01, layer.EffectiveScaleY);
        var shrink = ShrinkToSurface(dstW, width, fitWidth);
        dstW *= shrink;
        dstH *= shrink;
        var drawX = ((width - dstW) / 2f) + layer.PositionX;
        var drawY = ((height - dstH) / 2f) + layer.PositionY;
        return new SKRect(drawX, drawY, drawX + dstW, drawY + dstH);
    }

    /// <summary>
    /// Beside a Live S dial label a key draws its layers on the part of the key the label leaves
    /// free, but sizes icons and pictures against the whole key, <paramref name="fitWidth"/> wide,
    /// so a layer keeps its size when the key is moved there or away (issue #708). Only a layer
    /// wider than the free part, <paramref name="width"/>, is shrunk, keeping its aspect, until it
    /// fits. Returns that factor: 1 for a layer that fits, and always on a surface sized against
    /// its own width.
    /// </summary>
    internal static float ShrinkToSurface(float layerWidth, int width, int fitWidth) =>
        fitWidth > width && layerWidth > width ? width / layerWidth : 1f;

    /// <summary>
    /// The factor <see cref="ShrinkToSurface"/> applies to <paramref name="layer"/> on a surface of
    /// <paramref name="width"/> × <paramref name="height"/> sized against <paramref name="fitWidth"/>.
    /// Text keeps its own box and is never shrunk.
    /// </summary>
    public static double LayerShrinkToSurface(LayerBase layer, int width, int height, int fitWidth)
    {
        if (fitWidth <= width || layer is TextLayer) return 1.0;

        // Laid out on the whole width, the layer has the size it has before it is shrunk.
        return GetLayerDeviceRect(layer, fitWidth, height) is { Width: > 0 } whole
            ? ShrinkToSurface(whole.Width, width, fitWidth)
            : 1.0;
    }

    /// <summary>
    /// The size of the image <paramref name="bitmap"/> stands for, in which an image layer's geometry
    /// is kept: the source's for a <see cref="DownscaledBitmap"/>, its own size otherwise.
    /// </summary>
    internal static SKSizeI SourceSizeOf(SKBitmap bitmap) => bitmap is DownscaledBitmap downscaled
        ? new SKSizeI(downscaled.SourceWidth, downscaled.SourceHeight)
        : new SKSizeI(bitmap.Width, bitmap.Height);

    /// <summary>Maps <paramref name="sourceRect"/>, in source pixels, onto <paramref name="bitmap"/>'s pixels.</summary>
    internal static SKRect ToBitmapPixels(SKBitmap bitmap, SKRect sourceRect)
    {
        if (bitmap is not DownscaledBitmap downscaled) return sourceRect;

        float sx = bitmap.Width / (float)downscaled.SourceWidth;
        float sy = bitmap.Height / (float)downscaled.SourceHeight;
        return new SKRect(sourceRect.Left * sx, sourceRect.Top * sy, sourceRect.Right * sx, sourceRect.Bottom * sy);
    }

    /// <summary>
    /// Device renderer for a <see cref="PluginLayer"/>: blits the plugin-pushed
    /// <see cref="PluginLayer.RenderedBitmap"/> with the same aspect-fit + scale + position
    /// math as <see cref="DrawImageLayer"/> (clipped to the button). Draws nothing until the
    /// plugin pushes its first bitmap.
    /// </summary>
    private static void DrawPluginLayer(SKCanvas canvas, PluginLayer layer, int width, int height, int fitWidth = 0)
    {
        var bmp = layer.RenderedBitmap;
        if (bmp is { Width: > 0, Height: > 0 })
        {
            SKRect dst = FittedLayerRect(layer, bmp.Width, bmp.Height, width, height, fitWidth);
            float drawX = dst.Left, drawY = dst.Top, dstW = dst.Width, dstH = dst.Height;

            canvas.Save();
            canvas.ClipRect(new SKRect(0, 0, width, height));
            ApplyRotation(canvas, layer.Rotation, drawX + (dstW / 2f), drawY + (dstH / 2f));

            if (canvas.TotalMatrix.ScaleX > 1.01f && bmp is RecordedBitmap { Picture: { } picture })
            {
                // A preview drawn larger than the device (issue #251): play the plugin's drawing
                // back at this resolution rather than scaling its device-sized bitmap up.
                canvas.Translate(drawX, drawY);
                canvas.Scale(dstW / bmp.Width, dstH / bmp.Height);
                canvas.ClipRect(new SKRect(0, 0, bmp.Width, bmp.Height));
                canvas.DrawPicture(picture);
            }
            else
            {
                canvas.DrawBitmap(bmp, new SKRect(drawX, drawY, drawX + dstW, drawY + dstH),
                    SamplingFor(bmp.Width, bmp.Height, dstW, dstH), paint: null);
            }

            canvas.Restore();
        }
    }

    /// <summary>Rotates the canvas by <paramref name="degrees"/> around (cx, cy) when non-zero.</summary>
    private static void ApplyRotation(SKCanvas canvas, double degrees, float cx, float cy)
    {
        if (Math.Abs(degrees) < 0.01) return;
        canvas.RotateDegrees((float)degrees, cx, cy);
    }

    /// <summary>
    /// Sampling for drawing a <paramref name="srcW"/>×<paramref name="srcH"/> bitmap into a
    /// <paramref name="dstW"/>×<paramref name="dstH"/> rect: bicubic (Mitchell) when enlarging,
    /// linear with mipmaps when shrinking so large reductions keep smooth edges instead of the
    /// jagged, aliased result nearest-neighbour gives.
    /// </summary>
    internal static SKSamplingOptions SamplingFor(float srcW, float srcH, float dstW, float dstH)
    {
        if (Math.Abs(dstW) > srcW || Math.Abs(dstH) > srcH)
        {
            return new SKSamplingOptions(SKCubicResampler.Mitchell);
        }

        return new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear);
    }

    /// <summary>
    /// Editor-canvas variant of <see cref="DrawPluginLayer"/> that does NOT clip to the
    /// device area (so the user sees content dragged past the frame), mirroring
    /// <see cref="DrawImageLayerExtended"/>.
    /// </summary>
    private static void DrawPluginLayerExtended(SKCanvas canvas, PluginLayer layer, int deviceW, int deviceH,
        int fitWidth = 0)
    {
        var bmp = layer.RenderedBitmap;
        if (bmp is { Width: > 0, Height: > 0 })
        {
            SKRect dst = FittedLayerRect(layer, bmp.Width, bmp.Height, deviceW, deviceH, fitWidth);
            float drawX = dst.Left, drawY = dst.Top, dstW = dst.Width, dstH = dst.Height;

            canvas.Save();
            ApplyRotation(canvas, layer.Rotation, drawX + (dstW / 2f), drawY + (dstH / 2f));
            canvas.DrawBitmap(bmp, new SKRect(drawX, drawY, drawX + dstW, drawY + dstH),
                SamplingFor(bmp.Width, bmp.Height, dstW, dstH), paint: null);
            canvas.Restore();
        }
    }

    /// <summary>
    /// The string a text layer draws: its own text, or — for a dial <see cref="TextSource"/> — the
    /// label or value text from <paramref name="dial"/>. Null or empty means nothing is drawn.
    /// </summary>
    internal static string ResolveText(TextLayer layer, DialRenderContext? dial) => layer.TextSource switch
    {
        TextSource.DialLabel => dial?.Label,
        TextSource.DialValue => dial?.ValueText,
        TextSource.ValueDetail => dial?.ValueDetail,
        TextSource.Command => layer.LiveText ?? layer.Text,
        _ => layer.Text
    };

    private static void DrawTextLayer(SKCanvas canvas, TextLayer layer, int width, int height,
        DialRenderContext? dial = null, int maxBoxWidth = 0)
    {
        var text = ResolveText(layer, dial);
        if (string.IsNullOrEmpty(text)) return;

        var boxW = layer.ResolveBoxWidth(width);
        var boxH = layer.ResolveBoxHeight(height);
        var (boxLeft, boxTop) = TextBoxOrigin(layer, width, height);

        // A narrower box keeps its centre, so centred text stays where it was.
        if (maxBoxWidth > 0 && boxW > maxBoxWidth)
        {
            if (layer.Centered)
                boxLeft += (boxW - maxBoxWidth) / 2f;
            boxW = maxBoxWidth;
        }

        var saved = canvas.Save();
        canvas.Translate(boxLeft, boxTop);

        DrawTextAt(
            canvas,
            text,
            layer.TextColor.ToSKColor(),
            layer.TextSize,
            layer.Centered,
            posX: 0,
            posY: 0,
            imageWidth: boxW,
            imageHeight: boxH,
            layer.Bold,
            layer.Italic,
            layer.Outlined,
            layer.OutlineColor.ToSKColor(),
            layer.FontFamily);

        canvas.RestoreToCount(saved);
    }

    /// <summary>
    /// Box of a layer that scales uniformly from the surface's short side (symbols, dial
    /// indicators): <c>Min(width,height) · Scale</c> centred at the layer position. The renderer
    /// and the editor's hit-test both use it so the selection frame always matches the drawing.
    /// A <paramref name="fitWidth"/> wider than the surface sizes the box as on that width (see
    /// <see cref="ShrinkToSurface"/>).
    /// </summary>
    private static SKRect CenteredSquareRect(LayerBase layer, int deviceW, int deviceH, int fitWidth = 0)
    {
        var baseSize = Math.Min(Math.Max(deviceW, fitWidth), deviceH);
        var dstW = baseSize * (float)Math.Max(0.01, layer.EffectiveScaleX);
        var dstH = baseSize * (float)Math.Max(0.01, layer.EffectiveScaleY);
        var shrink = ShrinkToSurface(dstW, deviceW, fitWidth);
        dstW *= shrink;
        dstH *= shrink;
        var cx = (deviceW / 2f) + layer.PositionX;
        var cy = (deviceH / 2f) + layer.PositionY;
        return new SKRect(cx - (dstW / 2f), cy - (dstH / 2f), cx + (dstW / 2f), cy + (dstH / 2f));
    }

    /// <summary>
    /// Draws a <see cref="DialIndicatorLayer"/>: the track over the whole sweep, then the fill up
    /// to <paramref name="normalized"/>. Nothing is drawn without a position, matching the
    /// automatic wheel layout, where a <c>NaN</c> value shows text alone. The stroke is
    /// proportional to the box's short side so the arc keeps its weight when resized.
    /// </summary>
    private static void DrawDialIndicatorLayer(SKCanvas canvas, DialIndicatorLayer layer,
        int width, int height, double? normalized, int fitWidth = 0)
    {
        if (normalized is not { } position || double.IsNaN(position)) return;

        var box = CenteredSquareRect(layer, width, height, fitWidth);
        var side = Math.Min(box.Width, box.Height);
        if (side <= 0) return;

        var stroke = (float)Math.Max(1.0, side * Math.Clamp(layer.Thickness, 0.005, 0.5));
        var inset = stroke / 2f + side * (float)Math.Clamp(layer.Inset, 0.0, 0.45);
        var arcRect = new SKRect(box.Left + inset, box.Top + inset, box.Right - inset, box.Bottom - inset);
        if (arcRect.Width <= 0 || arcRect.Height <= 0) return;

        DrawIndicatorArc(canvas, arcRect,
            start: (float)(layer.StartAngle + layer.Rotation),
            sweep: (float)Math.Clamp(layer.SweepAngle, 0.0, 360.0),
            position, stroke,
            layer.RoundCaps ? SKStrokeCap.Round : SKStrokeCap.Butt,
            layer.TrackColor.ToSKColor(), layer.FillColor.ToSKColor());
    }

    /// <summary>
    /// The arc both the automatic wheel layout and <see cref="DialIndicatorLayer"/> draw: the
    /// track over the whole <paramref name="sweep"/> from <paramref name="start"/>, then the fill
    /// over the first <paramref name="position"/> (0..1) of it.
    /// </summary>
    private static void DrawIndicatorArc(SKCanvas canvas, SKRect arcRect, float start, float sweep,
        double position, float stroke, SKStrokeCap cap, SKColor trackColor, SKColor fillColor)
    {
        if (sweep <= 0f) return;

        using (var track = new SKPaint
               {
                   IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = stroke,
                   StrokeCap = cap, Color = trackColor
               })
        {
            canvas.DrawArc(arcRect, start, sweep, false, track);
        }

        var filled = (float)(Math.Clamp(position, 0d, 1d) * sweep);
        if (filled <= 0f) return;

        using var fill = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = stroke,
            StrokeCap = cap, Color = fillColor
        };
        canvas.DrawArc(arcRect, start, filled, false, fill);
    }

    private static (float Left, float Top) TextBoxOrigin(TextLayer layer, int deviceW, int deviceH)
    {
        var boxW = layer.ResolveBoxWidth(deviceW);
        var boxH = layer.ResolveBoxHeight(deviceH);
        if (layer.Centered)
        {
            return (((deviceW - boxW) / 2f) + layer.PositionX,
                    ((deviceH - boxH) / 2f) + layer.PositionY);
        }
        return (layer.PositionX, layer.PositionY);
    }

    /// <summary>
    /// Renders a <see cref="SymbolLayer"/> as a glyph from the bundled Material
    /// Design Icons font. The glyph is converted to an <see cref="SKPath"/> and
    /// transformed into device-pixel space (so outline width and shadow blur stay
    /// consistent regardless of symbol scale), then drawn shadow → outline → fill.
    /// The glyph's tight bounds are stretched to fill a
    /// <c>Min(width,height) · Scale</c> box centered at the layer position, so the
    /// geometry matches <see cref="GetLayerDeviceRect"/>. Falls back to the dashed
    /// placeholder when the symbol id is unknown or the font/glyph is missing.
    /// </summary>
    private static void DrawSymbolLayer(SKCanvas canvas, SymbolLayer layer, int width, int height, int fitWidth = 0)
    {
        var rect = CenteredSquareRect(layer, width, height, fitWidth);

        if (layer.IsImageIcon)
        {
            DrawSymbolBitmap(canvas, layer, rect);
            return;
        }

        DrawSymbolGlyph(
            canvas, layer.SymbolId, rect, layer.Tint.ToSKColor(),
            rotation: (float)layer.Rotation,
            outlined: layer.Outlined, outlineColor: layer.OutlineColor.ToSKColor(), outlineWidth: (float)layer.OutlineWidth,
            shadow: layer.Shadow, shadowColor: layer.ShadowColor.ToSKColor(), shadowBlur: (float)layer.ShadowBlur,
            shadowOffsetX: layer.ShadowOffsetX, shadowOffsetY: layer.ShadowOffsetY,
            useGradient: layer.UseGradient, gradientStart: layer.GradientStartColor.ToSKColor(),
            gradientEnd: layer.GradientEndColor.ToSKColor(), gradientAngle: (float)layer.GradientAngle);
    }

    /// <summary>
    /// Renders a symbol glyph (from <see cref="SymbolLibrary"/>) fitted into <paramref name="rect"/>,
    /// drawn shadow → outline → fill (solid tint or linear gradient). Shared by the symbol layer
    /// renderer and the plugin draw-canvas (<c>IRenderCanvas.DrawSymbol</c>, which passes tint only).
    /// Falls back to a dashed placeholder when the id is unknown or the font/glyph is missing.
    /// </summary>
    internal static void DrawSymbolGlyph(
        SKCanvas canvas, string symbolId, SKRect rect, SKColor tint,
        float rotation = 0,
        bool outlined = false, SKColor outlineColor = default, float outlineWidth = 0,
        bool shadow = false, SKColor shadowColor = default, float shadowBlur = 0,
        float shadowOffsetX = 0, float shadowOffsetY = 0,
        bool useGradient = false, SKColor gradientStart = default, SKColor gradientEnd = default,
        float gradientAngle = 0)
    {
        if (rect.Width <= 0 || rect.Height <= 0) return;

        if (!SymbolLibrary.TryGet(symbolId, out var def))
        {
            DrawSymbolPlaceholderRect(canvas, rect, tint);
            return;
        }

        var typeface = SymbolLibrary.GetTypeface(def.Library);
        if (typeface == null)
        {
            DrawSymbolPlaceholderRect(canvas, rect, tint);
            return;
        }

        var glyph = SymbolLibrary.GlyphString(def.Codepoint);

        // A fixed reference size keeps the glyph path precise; the final size
        // comes from the matrix applied to the path below.
        const float refSize = 128f;
        using var font = new SKFont(typeface, refSize)
        {
            Edging = SKFontEdging.Antialias,
            Subpixel = true,
            Hinting = SKFontHinting.None
        };

        var glyphIds = font.GetGlyphs(glyph);
        if (glyphIds.Length == 0)
        {
            DrawSymbolPlaceholderRect(canvas, rect, tint);
            return;
        }

        using var path = font.GetGlyphPath(glyphIds[0]);
        if (path == null || path.IsEmpty)
        {
            DrawSymbolPlaceholderRect(canvas, rect, tint);
            return;
        }

        var gb = path.TightBounds;
        if (gb.Width <= 0 || gb.Height <= 0)
        {
            DrawSymbolPlaceholderRect(canvas, rect, tint);
            return;
        }

        var cx = rect.MidX;
        var cy = rect.MidY;
        var sx = rect.Width / gb.Width;
        var sy = rect.Height / gb.Height;

        // Transform the glyph path into device-pixel space:
        // translate(-tightCenter) -> scale -> rotate -> translate(cx,cy).
        var m = SKMatrix.CreateTranslation(cx, cy);
        m = SKMatrix.Concat(m, SKMatrix.CreateRotationDegrees(rotation));
        m = SKMatrix.Concat(m, SKMatrix.CreateScale(sx, sy));
        m = SKMatrix.Concat(m, SKMatrix.CreateTranslation(-gb.MidX, -gb.MidY));
        path.Transform(m);

        // 1) Drop shadow.
        if (shadow)
        {
            using var shadowPaint = new SKPaint
            {
                Color = shadowColor,
                Style = SKPaintStyle.Fill,
                IsAntialias = true
            };
            using SKMaskFilter blur = shadowBlur > 0 ? SKMaskFilter.CreateBlur(SKBlurStyle.Normal, shadowBlur) : null;
            shadowPaint.MaskFilter = blur;

            var saved = canvas.Save();
            canvas.Translate(shadowOffsetX, shadowOffsetY);
            canvas.DrawPath(path, shadowPaint);
            canvas.RestoreToCount(saved);
        }

        // 2) Outline.
        if (outlined && outlineWidth > 0)
        {
            using var outlinePaint = new SKPaint
            {
                Color = outlineColor,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = outlineWidth,
                StrokeJoin = SKStrokeJoin.Round,
                StrokeCap = SKStrokeCap.Round,
                IsAntialias = true
            };
            canvas.DrawPath(path, outlinePaint);
        }

        // 3) Fill (solid tint or linear gradient).
        using var fillPaint = new SKPaint
        {
            Style = SKPaintStyle.Fill,
            IsAntialias = true
        };

        SKShader gradientShader = null;
        if (useGradient)
        {
            var db = path.Bounds;
            var rad = gradientAngle * Math.PI / 180.0;
            var dx = (float)Math.Cos(rad);
            var dy = (float)Math.Sin(rad);
            var half = 0.5f * ((Math.Abs(dx) * db.Width) + (Math.Abs(dy) * db.Height));
            if (half > 0)
            {
                var center = new SKPoint(db.MidX, db.MidY);
                var p0 = new SKPoint(center.X - (dx * half), center.Y - (dy * half));
                var p1 = new SKPoint(center.X + (dx * half), center.Y + (dy * half));
                gradientShader = SKShader.CreateLinearGradient(
                    p0, p1, new[] { gradientStart, gradientEnd }, null, SKShaderTileMode.Clamp);
            }
        }

        if (gradientShader != null)
            fillPaint.Shader = gradientShader;
        else
            fillPaint.Color = useGradient ? gradientStart : tint;

        canvas.DrawPath(path, fillPaint);
        gradientShader?.Dispose();
    }

    /// <summary>
    /// Renders a pack icon (<see cref="SymbolLayer.IconAssetPath"/>) into <paramref name="rect"/> with
    /// the same effects as a glyph: shadow → outline → fill. The icon's alpha plays the role of the
    /// glyph shape, so a single-color icon tints exactly like a glyph; with
    /// <see cref="SymbolLayer.KeepOriginalColors"/> the fill keeps the icon's own colors. Transparent
    /// padding is cropped so the visible content fills the box. Falls back to the dashed placeholder
    /// when the asset is missing.
    /// </summary>
    private static void DrawSymbolBitmap(SKCanvas canvas, SymbolLayer layer, SKRect rect)
    {
        if (rect.Width <= 0 || rect.Height <= 0) return;

        SKColor tint = layer.Tint.ToSKColor();
        SKBitmap source = AssetResolver?.Invoke(layer.IconAssetPath);
        if (source == null)
        {
            DrawSymbolPlaceholderRect(canvas, rect, tint);
            return;
        }

        SKRect src = IconColorAnalysis.GetContentBounds(source);
        SKRect dst = new(-rect.Width / 2f, -rect.Height / 2f, rect.Width / 2f, rect.Height / 2f);
        SKSamplingOptions sampling = new(SKFilterMode.Linear, SKMipmapMode.Linear);

        // Draws the icon centered on the layer position and rotated about it; offset shifts it in
        // device space (the shadow), like the glyph renderer translates before drawing its path.
        void DrawIcon(SKPaint paint, float offsetX = 0, float offsetY = 0)
        {
            int saved = canvas.Save();
            canvas.Translate(rect.MidX + offsetX, rect.MidY + offsetY);
            canvas.RotateDegrees((float)layer.Rotation);
            canvas.DrawBitmap(source, src, dst, sampling, paint);
            canvas.RestoreToCount(saved);
        }

        // 1) Drop shadow: the icon's alpha in the shadow color, blurred.
        if (layer.Shadow)
        {
            using SKColorFilter shadowColor = SKColorFilter.CreateBlendMode(layer.ShadowColor.ToSKColor(), SKBlendMode.SrcIn);
            using SKImageFilter colorize = SKImageFilter.CreateColorFilter(shadowColor);
            float blur = (float)Math.Max(0, layer.ShadowBlur);
            using SKImageFilter filter = blur > 0 ? SKImageFilter.CreateBlur(blur, blur, colorize) : null;
            using SKPaint shadowPaint = new() { IsAntialias = true, ImageFilter = filter ?? colorize };
            DrawIcon(shadowPaint, layer.ShadowOffsetX, layer.ShadowOffsetY);
        }

        // 2) Outline: the alpha grown by half the stroke width, so it matches a stroke centered on
        // the glyph's edge.
        if (layer.Outlined && layer.OutlineWidth > 0)
        {
            float radius = (float)layer.OutlineWidth / 2f;
            using SKImageFilter dilate = SKImageFilter.CreateDilate(radius, radius);
            using SKColorFilter outlineColor = SKColorFilter.CreateBlendMode(layer.OutlineColor.ToSKColor(), SKBlendMode.SrcIn);
            using SKImageFilter filter = SKImageFilter.CreateColorFilter(outlineColor, dilate);
            using SKPaint outlinePaint = new() { IsAntialias = true, ImageFilter = filter };
            DrawIcon(outlinePaint);
        }

        // 3) Fill: original colors, solid tint, or a gradient masked by the icon's alpha.
        if (layer.KeepOriginalColors)
        {
            using SKPaint plain = new() { IsAntialias = true };
            DrawIcon(plain);
            return;
        }

        if (!layer.UseGradient)
        {
            using SKColorFilter tintFilter = SKColorFilter.CreateBlendMode(tint, SKBlendMode.SrcIn);
            using SKPaint tinted = new() { IsAntialias = true, ColorFilter = tintFilter };
            DrawIcon(tinted);
            return;
        }

        // The gradient runs in device space over the rotated icon's bounds, as it does over a
        // glyph's transformed path.
        SKMatrix toDevice = SKMatrix.CreateTranslation(rect.MidX, rect.MidY)
            .PreConcat(SKMatrix.CreateRotationDegrees((float)layer.Rotation));
        SKRect bounds = toDevice.MapRect(dst);

        double rad = layer.GradientAngle * Math.PI / 180.0;
        float dx = (float)Math.Cos(rad);
        float dy = (float)Math.Sin(rad);
        float half = 0.5f * ((Math.Abs(dx) * bounds.Width) + (Math.Abs(dy) * bounds.Height));
        SKPoint p0 = new(bounds.MidX - (dx * half), bounds.MidY - (dy * half));
        SKPoint p1 = new(bounds.MidX + (dx * half), bounds.MidY + (dy * half));

        int layerSave = canvas.SaveLayer(bounds, null);
        using (SKPaint mask = new() { IsAntialias = true })
            DrawIcon(mask);

        using SKShader shader = SKShader.CreateLinearGradient(
            p0, p1, [layer.GradientStartColor.ToSKColor(), layer.GradientEndColor.ToSKColor()], null,
            SKShaderTileMode.Clamp);
        using SKPaint gradientPaint = new() { Shader = shader, BlendMode = SKBlendMode.SrcIn };
        canvas.DrawRect(bounds, gradientPaint);
        canvas.RestoreToCount(layerSave);
    }

    /// <summary>Fallback renderer: a dashed box in <paramref name="rect"/>, drawn when a symbol
    /// id is unknown or the icon font could not be loaded.</summary>
    private static void DrawSymbolPlaceholderRect(SKCanvas canvas, SKRect rect, SKColor tint)
    {
        using SKPathEffect dash = SKPathEffect.CreateDash(new float[] { 4, 4 }, 0);
        using var paint = new SKPaint
        {
            Color = tint,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 2,
            IsAntialias = true,
            PathEffect = dash
        };
        canvas.DrawRect(rect, paint);
    }

    /// <summary>
    /// Scales and positions a bitmap and returns the result as a new SKBitmap.
    /// </summary>
    public static SKBitmap ScaleAndPositionBitmap(
        SKBitmap source,
        int targetWidth,
        int targetHeight,
        float imageScale = 100f,
        int posX = 0,
        int posY = 0,
        ScalingOption scalingOption = ScalingOption.Fit)
    {
        ArgumentNullException.ThrowIfNull(source);

        // ---------- 1) Basic size after scaling (without imageScale) --------
        float baseW = source.Width;
        float baseH = source.Height;

        switch (scalingOption)
        {
            case ScalingOption.Fit:
            {
                var f = Math.Min(targetWidth / baseW, targetHeight / baseH);
                baseW *= f;
                baseH *= f;
                break;
            }
            case ScalingOption.Fill:
            {
                var f = Math.Max(targetWidth / baseW, targetHeight / baseH);
                baseW *= f;
                baseH *= f;
                break;
            }
            case ScalingOption.Stretch:
                baseW = targetWidth;
                baseH = targetHeight;
                break;
            case ScalingOption.None:
            case ScalingOption.Center:
            case ScalingOption.Tile:
                // no change
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(scalingOption), scalingOption, null);
        }

        // ---------- 2) imageScale as the final stage -----------------------------
        var scale = Math.Max(0.01f, imageScale / 100f);
        var dstW = Math.Max(1, (int)Math.Round(baseW * scale));
        var dstH = Math.Max(1, (int)Math.Round(baseH * scale));

        // ---------- 3) Sampler (Downscale = linear + MipMaps, Upscale = Biqubic Mitchell)  ------------------
        SKSamplingOptions sampling;

        if (scale > 1)
        {
            sampling = new SKSamplingOptions(SKCubicResampler.Mitchell);
        }
        else
        {
            sampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear);
        }

        // ---------- 4) Bitmap (one-time) high-quality resampling ------------------
        using var scaledBmp = new SKBitmap(dstW, dstH, source.ColorType, source.AlphaType);
        source.ScalePixels(scaledBmp, sampling);

        // ---------- 5) Prepare target surface --------------------------------
        var dstInfo = new SKImageInfo(targetWidth, targetHeight, source.ColorType, source.AlphaType);
        var dst = new SKBitmap(dstInfo);
        dst.Erase(SKColors.Transparent);

        using var canvas = new SKCanvas(dst);

        // ---------- 6) Render paths ---------------------------------------------
        if (scalingOption == ScalingOption.Tile)
        {
            // *** Tile shader: imageScale takes effect via the scaledBmp size ***
            var localMatrix = SKMatrix.CreateTranslation(-posX, -posY);

            using var shader = scaledBmp.ToShader(
                SKShaderTileMode.Repeat,
                SKShaderTileMode.Repeat,
                sampling,
                localMatrix);

            using var p = new SKPaint();
            p.Shader = shader;

            canvas.DrawRect(new SKRect(0, 0, targetWidth, targetHeight), p);
        }
        else
        {
            // Single image
            float drawX = posX;
            float drawY = posY;

            if (scalingOption is ScalingOption.Center or ScalingOption.Fit or ScalingOption.Fill)
            {
                drawX += (targetWidth - dstW) * 0.5f;
                drawY += (targetHeight - dstH) * 0.5f;
            }

            var destRect = new SKRect(drawX, drawY, drawX + dstW, drawY + dstH);
            canvas.DrawBitmap(scaledBmp,
                new SKRect(0, 0, dstW, dstH), // Quelle 1:1
                destRect,
                sampling,
                paint: null);
        }

        canvas.Flush();
        return dst;
    }

    public static SKColor ToSKColor(this Color color)
    {
        return new SKColor(color.R, color.G, color.B, color.A);
    }

    /// <summary>
    /// Renders a folder entry slot — wallpaper background extracted from the page (matching
    /// the slot's grid position), then optional image, then text.
    /// </summary>
    public static SKBitmap RenderFolderEntry(
        Services.FolderNavigation.FolderEntry entry,
        LoupedeckConfig config,
        int slotIndex,
        int width,
        int height,
        int gridColumns,
        SKRectI? wallpaperSource = null)
    {
        ArgumentNullException.ThrowIfNull(entry);

        var bitmap = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bitmap);

        DrawWallpaperOrColor(canvas, config, slotIndex, width, height, gridColumns, entry.BackColor, wallpaperSource);

        if (entry.Image is { Width: > 0, Height: > 0 } image)
        {
            // Fitted and centred, as ScaleAndPositionBitmap would do it, but drawn straight onto the
            // key: a folder redraws every slot, and going through it allocated two bitmaps a slot.
            float fit = Math.Min(width / (float)image.Width, height / (float)image.Height);
            int fitW = Math.Max(1, (int)Math.Round(image.Width * fit));
            int fitH = Math.Max(1, (int)Math.Round(image.Height * fit));
            SKRect destRect = SKRect.Create((width - fitW) * 0.5f, (height - fitH) * 0.5f, fitW, fitH);
            canvas.DrawBitmap(image, destRect, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), paint: null);
        }

        // A plugin that draws the slot itself gets the key's real size, so it can put pixel-exact
        // content on it instead of handing over a picture the host has to scale.
        if (entry.Render != null)
        {
            lock (SkiaRenderGate.Sync)
            {
                try
                {
                    entry.Render(new SkiaRenderCanvas(canvas, width, height));
                }
                catch (Exception ex)
                {
                    // The slot stays usable without the plugin's layer.
                    Console.WriteLine($"Folder entry render callback failed: {ex.Message}");
                }
            }
        }

        if (!string.IsNullOrEmpty(entry.Text))
        {
            DrawTextAt(
                canvas,
                entry.Text,
                entry.TextColor.ToSKColor(),
                entry.TextSize * FixedTextScale(height),
                centered: true,
                posX: 0,
                posY: 0,
                imageWidth: width,
                imageHeight: height,
                bold: entry.Bold);
        }

        canvas.Flush();
        return bitmap;
    }

    /// <summary>
    /// Renders the folder back-button slot — wallpaper background plus a centered chevron-left arrow.
    /// </summary>
    public static SKBitmap RenderFolderBackButton(
        LoupedeckConfig config,
        int slotIndex,
        int width,
        int height,
        int gridColumns,
        SKRectI? wallpaperSource = null)
    {
        var bitmap = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bitmap);

        DrawWallpaperOrColor(canvas, config, slotIndex, width, height, gridColumns,
            Color.FromArgb(160, 0, 0, 0), wallpaperSource);

        DrawFolderNavChevron(canvas, FolderNavTile.Back, width, height);

        canvas.Flush();
        return bitmap;
    }

    /// <summary>
    /// Draws the white chevron-left arrow of a folder Back tile centered on the canvas. Shared by
    /// plugin menus and custom folders so both Back tiles look the same.
    /// </summary>
    /// <summary>The chevron of a folder navigation tile: left for Back, right for Next.</summary>
    private static void DrawFolderNavChevron(SKCanvas canvas, FolderNavTile tile, int width, int height)
    {
        using var arrowPaint = new SKPaint();
        arrowPaint.Color = SKColors.White;
        arrowPaint.Style = SKPaintStyle.Stroke;
        arrowPaint.StrokeWidth = 6;
        arrowPaint.IsAntialias = true;
        arrowPaint.StrokeCap = SKStrokeCap.Round;
        arrowPaint.StrokeJoin = SKStrokeJoin.Round;

        var cx = width / 2f;
        var cy = height / 2f;
        var size = Math.Min(width, height) * 0.30f;

        // Mirrored for Next, so it points right.
        var direction = tile == FolderNavTile.Next ? -1f : 1f;

        using var builder = new SKPathBuilder();
        builder.MoveTo(cx + (direction * size * 0.5f), cy - size);
        builder.LineTo(cx - (direction * size * 0.5f), cy);
        builder.LineTo(cx + (direction * size * 0.5f), cy + size);
        using var path = builder.Detach();

        canvas.DrawPath(path, arrowPaint);
    }

    /// <summary>
    /// Renders an empty (disabled) folder slot — only the wallpaper cutout, no foreground.
    /// Visually communicates "no action here".
    /// </summary>
    public static SKBitmap RenderEmptyFolderSlot(
        LoupedeckConfig config,
        int slotIndex,
        int width,
        int height,
        int gridColumns,
        SKRectI? wallpaperSource = null)
    {
        var bitmap = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bitmap);

        DrawWallpaperOrColor(canvas, config, slotIndex, width, height, gridColumns, Colors.Black, wallpaperSource);

        canvas.Flush();
        return bitmap;
    }

    /// <summary>
    /// Size of all text on a side strip, dial labels and values alike: the caption size a
    /// key's label gets (ActionAssignment's LabelTextSizePx), so the strips match the keys
    /// and a word such as "Changes" fits the 60 px strip on one line. Values stay bold.
    /// </summary>
    private const int StripLabelTextSize = RotaryButton.DefaultStripTextSize;

    /// <summary>
    /// Renders a side strip in segmented mode: the strip's full height is split into
    /// one region per knob on that dial column (3 × 60×90 on the Razer), each showing
    /// the knob's <see cref="RotaryButton.DisplayText"/> label centered — or, when the knob
    /// is bound to an adjustment command, that command's value as a bar with its text. The
    /// background
    /// is the page wallpaper's true panel region for this strip (left = x 0–60, right =
    /// x 420–480 of the 480-wide panel) so the image stays continuous with the centre
    /// grid across the bezel; falls back to a solid dark fill when no wallpaper is set.
    /// <paramref name="drawBackground"/> false leaves the background transparent, for a strip
    /// composited over a video wallpaper.
    /// </summary>
    public static SKBitmap RenderRotaryStrip(
        RotaryButtonPage page,
        LoupedeckConfig config,
        int width,
        int height,
        RotarySide side,
        Func<int, LoupixDeck.PluginSdk.IRenderCanvas, bool> drawSegment = null,
        Func<int, LoupixDeck.PluginSdk.AdjustmentValue?> valueFor = null,
        bool drawBackground = true,
        Func<int, SKBitmap> tapImageFor = null)
    {
        ArgumentNullException.ThrowIfNull(page);

        var buttons = page.RotaryButtons;
        return RenderRotaryStrip(buttons?.Count ?? 0, i => buttons[i]?.DisplayText, config, width, height, side,
            drawSegment, valueFor, drawBackground, i => StripSegmentStyle.From(buttons[i]), tapImageFor);
    }

    /// <summary>
    /// Renders a segmented side strip from <paramref name="count"/> dial segments without a
    /// rotary page behind them: <paramref name="labelFor"/> supplies each segment's label. Same
    /// look as the page overload above, which delegates here. <paramref name="styleFor"/>
    /// supplies each segment's icon, indicator style and accent color; null, or a default
    /// style, draws the plain label and bar. <paramref name="tapImageFor"/> supplies, for a
    /// segment set to its strip tap command's look, the key image that command last drew (rendered
    /// beforehand, so no plugin runs inside the strip render); null for none.
    /// </summary>
    public static SKBitmap RenderRotaryStrip(
        int count,
        Func<int, string> labelFor,
        LoupedeckConfig config,
        int width,
        int height,
        RotarySide side,
        Func<int, LoupixDeck.PluginSdk.IRenderCanvas, bool> drawSegment = null,
        Func<int, LoupixDeck.PluginSdk.AdjustmentValue?> valueFor = null,
        bool drawBackground = true,
        Func<int, StripSegmentStyle> styleFor = null,
        Func<int, SKBitmap> tapImageFor = null)
    {
        ArgumentNullException.ThrowIfNull(labelFor);

        // Recorded, so the on-screen view can draw the strip sharp at its own size (#251).
        using var recording = new RecordedRender(width, height);

        lock (SkiaRenderGate.Sync)
        {
            var canvas = recording.Canvas;

            if (drawBackground)
                DrawStripWallpaperOrColor(canvas, config, side, width, height, SKColors.Black);

            if (count == 0)
                return recording.Finish();

            var segmentHeight = height / (float)count;

            for (var i = 0; i < count; i++)
            {
                var top = i * segmentHeight;

                // A dial set to show its strip tap command's look: the image that command last drew,
                // scaled onto the whole segment as on a touch key. Without one (none drawn yet, or the
                // command declined) the segment falls back to the dial look below.
                if (tapImageFor?.Invoke(i) is { } tapImage)
                {
                    using SKPaint imagePaint = new() { IsAntialias = true };
                    canvas.DrawBitmap(tapImage, new SKRect(0, top, width, top + segmentHeight),
                        new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), imagePaint);
                    continue;
                }

                StripSegmentStyle style = styleFor?.Invoke(i) ?? StripSegmentStyle.Default;

                // A segment provider (segmented mode) may own this segment — e.g. an audio
                // dial's volume bar. It draws onto a canvas clipped to the segment; if it
                // returns true we skip the label, otherwise fall through to the dial label.
                // A dial the user styled (icon, indicator, accent, value) draws its own look
                // instead, so the styling shows on dials whose plugin also draws segments.
                if (drawSegment != null && style.IsDefault)
                {
                    var rc = new SkiaRenderCanvas(canvas, width, (int)Math.Round(segmentHeight), 0, top);
                    bool drawn;
                    try { drawn = drawSegment(i, rc); }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"RenderRotaryStrip: segment {i} override failed: {ex.Message}");
                        drawn = false;
                    }
                    if (drawn) continue;
                }

                var text = labelFor(i);

                // A dial bound to an adjustment command shows that command's value instead of
                // a bare label: the bar says where it sits, the text says what it is.
                LoupixDeck.PluginSdk.AdjustmentValue? value = null;
                if (valueFor != null)
                {
                    try { value = valueFor(i); }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"RenderRotaryStrip: segment {i} value failed: {ex.Message}");
                    }
                }

                if (!style.IsDefault)
                {
                    // Clipped to its own segment, so a long caption cannot spill into a neighbour.
                    canvas.Save();
                    canvas.ClipRect(new SKRect(0, top, width, top + segmentHeight));
                    // A hidden value keeps its position for the indicator; only its text goes.
                    LoupixDeck.PluginSdk.AdjustmentValue? shown = (style.ShowValue || value is null) ? value : value.Value with { Text = null };
                    DrawStyledSegment(canvas, style, shown, text, width, top, segmentHeight);
                    canvas.Restore();
                    continue;
                }

                if (value.HasValue)
                {
                    DrawAdjustmentIndicator(canvas, value.Value, text, width, top, segmentHeight);
                    continue;
                }

                if (string.IsNullOrWhiteSpace(text))
                    continue;

                DrawTextAt(
                    canvas,
                    text,
                    SKColors.White,
                    StripLabelTextSize,
                    centered: true,
                    posX: 0,
                    posY: top,
                    imageWidth: width,
                    imageHeight: segmentHeight,
                    bold: false);
            }

            return recording.Finish();
        }
    }

    // Dial indicator palette. Deliberately neutral: the host draws this for every plugin's
    // adjustment command, so it must not look like it belongs to one of them.
    private static readonly SKColor IndicatorTrack = new(0x30, 0x30, 0x30);
    // Must stay the legacy bar fill (light grey): a dial whose accent equals it takes the unstyled
    // path, so it comes from the one constant the model uses as the accent's default.
    private static readonly SKColor IndicatorFill = RotaryButton.DefaultStripAccent.ToSKColor();

    /// <summary>
    /// Draws one dial's adjustment indicator into its strip segment: a horizontal bar filled
    /// to <see cref="LoupixDeck.PluginSdk.AdjustmentValue.Normalized"/>, the value text above
    /// it, and the dial's own label above that when it has one.
    /// <para>
    /// A <c>Normalized</c> of <c>NaN</c> means the command supplies text but no scale position
    /// (it only implements <c>GetValueText</c>); then the caption is drawn alone, because an
    /// empty bar would claim a value the command never reported.
    /// </para>
    /// <paramref name="fill"/> overrides the bar's fill color and <paramref name="textTop"/>
    /// moves the top of the text stack down (for an icon above it); <paramref name="textColor"/> and
    /// <paramref name="textSize"/> restyle the text. Null keeps the defaults.
    /// </summary>
    private static void DrawAdjustmentIndicator(
        SKCanvas canvas,
        LoupixDeck.PluginSdk.AdjustmentValue value,
        string label,
        int width,
        float top,
        float segmentHeight,
        SKColor? fill = null,
        float? textTop = null,
        SKColor? textColor = null,
        float? textSize = null)
    {
        SKColor color = textColor ?? SKColors.White;
        float size = textSize ?? StripLabelTextSize;
        bool hasBar = !double.IsNaN(value.Normalized);
        bool hasLabel = !string.IsNullOrWhiteSpace(label);
        bool hasText = !string.IsNullOrWhiteSpace(value.Text);

        if (!hasBar)
        {
            // Caption only — same treatment a plain label gets, so the two look alike.
            if (hasText || hasLabel)
            {
                DrawTextAt(canvas, hasText ? value.Text : label, color, size, centered: true,
                    posX: 0, posY: top, imageWidth: width, imageHeight: segmentHeight, bold: hasText);
            }

            return;
        }

        // The bar sits at the bottom of the segment with the text stacked above it, so three
        // dials in a column read as three rows rather than as one block of numbers.
        const float BarHeight = 6f;
        float sideInset = Math.Max(4f, width * 0.12f);
        float barBottom = top + segmentHeight - Math.Max(6f, segmentHeight * 0.12f);
        float barTop = barBottom - BarHeight;
        float barLeft = sideInset;
        float barRight = width - sideInset;

        using (var paint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = IndicatorTrack })
        {
            canvas.DrawRoundRect(new SKRect(barLeft, barTop, barRight, barBottom), 3f, 3f, paint);
        }

        float filledWidth = (float)(value.Normalized * (barRight - barLeft));
        if (filledWidth > 0f)
        {
            using SKPaint paint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = fill ?? IndicatorFill };
            canvas.DrawRoundRect(new SKRect(barLeft, barTop, barLeft + filledWidth, barBottom), 3f, 3f, paint);
        }

        float textStart = textTop ?? top;
        float textHeight = barTop - textStart;
        if (textHeight <= 0f)
            return;

        if (hasLabel && hasText)
        {
            float half = textHeight / 2f;
            DrawTextAt(canvas, label, color, size, centered: true,
                posX: 0, posY: textStart, imageWidth: width, imageHeight: half, bold: false);
            DrawTextAt(canvas, value.Text, color, size, centered: true,
                posX: 0, posY: textStart + half, imageWidth: width, imageHeight: half, bold: true);
            return;
        }

        if (hasLabel || hasText)
        {
            DrawTextAt(canvas, hasText ? value.Text : label, color, size, centered: true,
                posX: 0, posY: textStart, imageWidth: width, imageHeight: textHeight, bold: hasText);
        }
    }

    /// <summary>
    /// How a dial's segment on a segmented side strip is styled: an optional icon, the bar or arc
    /// indicator, its accent color, whether the value text shows, and the color and size of the
    /// text. The default is today's plain white label and grey bar with the value.
    /// </summary>
    public readonly record struct StripSegmentStyle(
        string Icon, StripIndicatorStyle Indicator, SKColor Accent, bool ShowValue, SKColor TextColor, float TextSize)
    {
        public static StripSegmentStyle Default { get; } =
            new(null, StripIndicatorStyle.Bar, IndicatorFill, true, SKColors.White, StripLabelTextSize);

        public bool IsDefault => string.IsNullOrEmpty(Icon)
                                 && Indicator == StripIndicatorStyle.Bar
                                 && Accent == IndicatorFill
                                 && ShowValue
                                 && TextColor == SKColors.White
                                 && TextSize == StripLabelTextSize;

        public static StripSegmentStyle From(RotaryButton button) =>
            button == null
                ? Default
                : new StripSegmentStyle(button.StripIcon, button.StripIndicator, button.StripAccentColor.ToSKColor(),
                    button.StripShowValue, button.StripTextColor.ToSKColor(), button.StripTextSize);
    }

    /// <summary>
    /// Draws a segment whose dial has an icon, the arc indicator or an accent color. Layout in a
    /// 60x90 segment: with a value, an arc (or the bar) with the icon and text around it; without
    /// one, the icon with the label or value text below it. An unknown icon id is skipped.
    /// </summary>
    private static void DrawStyledSegment(
        SKCanvas canvas,
        StripSegmentStyle style,
        LoupixDeck.PluginSdk.AdjustmentValue? value,
        string label,
        int width,
        float top,
        float segmentHeight)
    {
        bool hasSymbol = SymbolLibrary.TryGet(style.Icon ?? string.Empty, out SymbolDefinition symbol);
        StripIcon icon = hasSymbol ? new StripIcon(symbol, null) : new StripIcon(null, StripIconImage(style.Icon));
        bool hasIcon = icon.Symbol != null || icon.Image != null;
        bool hasLabel = !string.IsNullOrWhiteSpace(label);
        bool hasPosition = value.HasValue && !double.IsNaN(value.Value.Normalized);
        bool hasText = value.HasValue && !string.IsNullOrWhiteSpace(value.Value.Text);

        if (!hasPosition)
        {
            // No scale position: icon plus one caption (the value text wins over the label), no
            // arc or bar, as a plain segment shows a caption alone.
            string caption = hasText ? value.Value.Text : label;
            bool hasCaption = !string.IsNullOrWhiteSpace(caption);

            if (hasIcon)
            {
                float iconSize = hasCaption ? 28f : 34f;
                float iconCenterY = hasCaption ? top + 32f : top + (segmentHeight / 2f);
                DrawStripIcon(canvas, icon, style.Accent, width / 2f, iconCenterY, iconSize, iconSize);
            }

            if (hasCaption)
            {
                // Without an icon the caption takes the whole segment, as an unstyled one does.
                float textTop = hasIcon ? top + 50f : top;
                float textHeight = hasIcon ? ((top + segmentHeight) - textTop - 2f) : segmentHeight;
                DrawTextAt(canvas, caption, style.TextColor, style.TextSize, centered: true,
                    posX: 0, posY: textTop, imageWidth: width, imageHeight: textHeight, bold: hasText);
            }

            return;
        }

        LoupixDeck.PluginSdk.AdjustmentValue current = value.Value;

        if (style.Indicator == StripIndicatorStyle.Bar)
        {
            float? textTop = null;
            if (hasIcon)
            {
                DrawStripIcon(canvas, icon, style.Accent, width / 2f, top + 15f, 22f, 22f);
                textTop = top + 28f;
            }

            DrawAdjustmentIndicator(canvas, current, label, width, top, segmentHeight, style.Accent, textTop,
                style.TextColor, style.TextSize);
            return;
        }

        // Arc: optional label on top, the arc below it, the value inside the arc or, with an icon
        // in it (or a value too wide for it), under the arc.
        const float ArcStroke = 4f;
        const float ArcInset = 2f;
        string text = hasText ? current.Text : null;
        bool textInside = text != null && !hasIcon && MeasureStripText(text, bold: true, style.TextSize) <= 34f;
        float arcSize = (text != null && !textInside && !hasIcon) ? 40f : 44f;
        float labelHeight = hasLabel ? 15f : 0f;
        float labelGap = hasLabel ? 17f : 0f;

        // With no text under the arc (none reported, or hidden), the label and arc are centred
        // as one block instead of leaving the bottom of the segment empty.
        float blockTop = text == null
            ? top + ((segmentHeight - (labelGap + arcSize)) / 2f)
            : top + (hasLabel ? 0f : 10f);
        float arcTop = blockTop + labelGap;
        float arcLeft = (width - arcSize) / 2f;

        if (hasLabel)
        {
            // One line only: shrunk, then ellipsized, to fit the width instead of wrapping.
            string fitted = FitStripLine(label.Trim(), width - 4f, style.TextSize, out float labelSize);
            DrawTextAt(canvas, fitted, style.TextColor, labelSize, centered: true,
                posX: 0, posY: blockTop + 1f, imageWidth: width, imageHeight: labelHeight, bold: false);
        }

        float edge = (ArcStroke / 2f) + ArcInset;
        SKRect arcRect = new SKRect(arcLeft + edge, arcTop + edge, (arcLeft + arcSize) - edge, (arcTop + arcSize) - edge);
        DrawIndicatorArc(canvas, arcRect, 135f, 270f, current.Normalized, ArcStroke, SKStrokeCap.Round,
            IndicatorTrack, style.Accent);

        float arcCenterY = arcTop + (arcSize / 2f);
        if (hasIcon)
            DrawStripIcon(canvas, icon, style.Accent, width / 2f, arcCenterY, 18f, 18f);

        if (text == null)
            return;

        if (textInside)
        {
            DrawTextAt(canvas, text, style.TextColor, style.TextSize, centered: true,
                posX: arcLeft, posY: arcTop, imageWidth: arcSize, imageHeight: arcSize, bold: true);
            return;
        }

        float textTopBelow = (arcTop + arcSize) + 1f;
        DrawTextAt(canvas, text, style.TextColor, style.TextSize, centered: true,
            posX: 0, posY: textTopBelow, imageWidth: width,
            imageHeight: Math.Max(12f, ((top + segmentHeight) - textTopBelow) - 2f), bold: true);
    }

    /// <summary>
    /// A preview of one dial's segment of a segmented side strip, <paramref name="scale"/> times its
    /// device size, on black. <paramref name="strip"/> is cut to segment <paramref name="index"/> of
    /// <paramref name="count"/>; a recorded strip is played back at the larger size, so the preview
    /// stays sharp. Null when the strip is null or
    /// already disposed. The caller owns the result.
    /// </summary>
    public static SKBitmap RenderStripSegmentPreview(SKBitmap strip, int index, int count, float scale)
    {
        if (strip == null || count <= 0 || index < 0 || index >= count || scale <= 0f) return null;

        lock (SkiaRenderGate.Sync)
        {
            if (strip.Handle == IntPtr.Zero || strip.IsNull || strip.Width <= 0 || strip.Height <= 0) return null;

            float segmentHeight = strip.Height / (float)count;
            int width = (int)Math.Round(strip.Width * scale);
            int height = (int)Math.Round(segmentHeight * scale);
            if (width <= 0 || height <= 0) return null;

            SKBitmap preview = new(width, height);
            using SKCanvas canvas = new(preview);
            canvas.Clear(SKColors.Black);
            canvas.Scale(scale);
            canvas.Translate(0f, -index * segmentHeight);
            canvas.ClipRect(new SKRect(0f, index * segmentHeight, strip.Width, (index + 1) * segmentHeight));

            if (strip is RecordedBitmap { Picture: { } picture })
            {
                canvas.DrawPicture(picture);
            }
            else
            {
                using SKPaint paint = new() { IsAntialias = true };
                canvas.DrawBitmap(strip, new SKRect(0f, 0f, strip.Width, strip.Height),
                    new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None), paint);
            }

            canvas.Flush();
            return preview;
        }
    }

    /// <summary>A strip icon: a library symbol, or an imported image (a pack icon); one is set.</summary>
    private readonly record struct StripIcon(SymbolDefinition Symbol, SKBitmap Image);

    /// <summary>Content bounds and color analysis of an image strip icon, cached per bitmap.</summary>
    private sealed record StripIconImageInfo(SKRectI Bounds, bool Monochrome);

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SKBitmap, StripIconImageInfo>
        StripIconImageInfos = new();

    /// <summary>
    /// The image of a strip icon that names an imported asset (<c>assets/…</c>), or null when it
    /// names none or the asset is missing.
    /// </summary>
    private static SKBitmap StripIconImage(string iconId) =>
        iconId != null && iconId.StartsWith("assets/", StringComparison.Ordinal)
            ? AssetResolver?.Invoke(iconId)
            : null;

    /// <summary>
    /// Draws a strip icon centred on (<paramref name="cx"/>, <paramref name="cy"/>), fitted into the
    /// given box at its own aspect ratio. A symbol, or a single-color image, is tinted
    /// <paramref name="tint"/>; a multi-color image (such as an app logo) keeps its colors.
    /// </summary>
    private static void DrawStripIcon(SKCanvas canvas, StripIcon icon, SKColor tint,
        float cx, float cy, float boxWidth, float boxHeight)
    {
        if (icon.Image is { } image)
        {
            StripIconImageInfo info = StripIconImageInfos.GetValue(image, static bmp =>
                new StripIconImageInfo(IconColorAnalysis.GetContentBounds(bmp), IconColorAnalysis.IsMonochrome(bmp)));
            if (info.Bounds.Width <= 0 || info.Bounds.Height <= 0) return;

            float imageAspect = info.Bounds.Width / (float)info.Bounds.Height;
            float iw = boxWidth;
            float ih = boxWidth / imageAspect;
            if (ih > boxHeight)
            {
                ih = boxHeight;
                iw = boxHeight * imageAspect;
            }

            using SKColorFilter tintFilter = info.Monochrome ? SKColorFilter.CreateBlendMode(tint, SKBlendMode.SrcIn) : null;
            using SKPaint paint = new SKPaint { IsAntialias = true, ColorFilter = tintFilter };
            canvas.DrawBitmap(image, info.Bounds,
                new SKRect(cx - (iw / 2f), cy - (ih / 2f), cx + (iw / 2f), cy + (ih / 2f)),
                new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), paint);
            return;
        }

        if (icon.Symbol == null) return;

        float aspect = (float)SymbolLibrary.GlyphAspectRatio(icon.Symbol);
        float w = boxWidth;
        float h = boxWidth / aspect;
        if (h > boxHeight)
        {
            h = boxHeight;
            w = boxHeight * aspect;
        }

        DrawSymbolGlyph(canvas, icon.Symbol.Id, new SKRect(cx - (w / 2f), cy - (h / 2f), cx + (w / 2f), cy + (h / 2f)), tint);
    }

    /// <summary>Width in pixels of <paramref name="text"/> at the strip text size, for fit checks.</summary>
    private static float MeasureStripText(string text, bool bold, float size = StripLabelTextSize)
    {
        using SKFont font = new SKFont(GetTextTypeface(bold, false, null), size);
        return font.MeasureText(text);
    }

    /// <summary>
    /// Fits a regular-weight caption on one line of <paramref name="maxWidth"/>: the strip text
    /// size (<paramref name="startSize"/>), shrunk down to 8 px, then cut with an ellipsis if it
    /// still does not fit.
    /// </summary>
    private static string FitStripLine(string text, float maxWidth, float startSize, out float size)
    {
        const float MinSize = 8f;
        size = startSize;
        while (size > MinSize && MeasureStripText(text, false, size) > maxWidth)
            size -= 1f;

        if (MeasureStripText(text, false, size) <= maxWidth)
            return text;

        string cut = text;
        while (cut.Length > 1 && MeasureStripText(cut + "…", false, size) > maxWidth)
            cut = cut[..^1];

        return cut.TrimEnd() + "…";
    }

    /// <summary>
    /// Renders the Loupedeck CT's wheel screen from the wheel's own layer canvas
    /// (<see cref="RotaryButton.Canvas"/>): the canvas background colour (black when the
    /// background is off — the wheel has no wallpaper to show through), then its layers, with
    /// the dial's label and live <paramref name="value"/> available to indicator and dial-text
    /// layers. The caller owns the bitmap and publishes it as the wheel's rendered image.
    /// </summary>
    public static SKBitmap RenderWheelCanvas(RotaryButton wheel, TouchButton canvas,
        LoupixDeck.PluginSdk.AdjustmentValue? value, int size, WheelBackdrop backdrop)
    {
        ArgumentNullException.ThrowIfNull(wheel);
        ArgumentNullException.ThrowIfNull(canvas);

        // Recorded, so the on-screen view can draw the wheel sharp at its own size (#251).
        using var recording = new RecordedRender(size, size);

        lock (SkiaRenderGate.Sync)
        {
            var skCanvas = recording.Canvas;
            DrawWheelBackground(skCanvas, backdrop,
                canvas.BackgroundEnabled ? canvas.BackColor.ToSKColor() : SKColors.Black, size);
            DrawLayers(skCanvas, canvas.Layers, size, size, new DialRenderContext(wheel.DisplayText, value));
            return recording.Finish();
        }
    }

    /// <summary>Where the device frame sits on the editor canvas and how it is scaled.</summary>
    /// <remarks><c>FitWidth</c> is the width icons and pictures are sized against; see
    /// <see cref="ShrinkToSurface"/>.</remarks>
    private readonly record struct EditorFrame(float OffsetX, float OffsetY, float Scale, SKRect Rect,
        int DeviceWidth, int DeviceHeight, int FitWidth)
    {
        /// <summary>Maps a path in device pixels onto the editor canvas. The caller disposes it.</summary>
        public SKPath ToEditor(SKPath devicePath)
        {
            var path = new SKPath(devicePath);
            path.Transform(SKMatrix.CreateScaleTranslation(Scale, Scale, OffsetX, OffsetY));
            return path;
        }
    }

    // Opacity of the surfaces a split wheel preview shows but does not edit.
    private const byte EditorFadedAlpha = 0x50;

    /// <summary>
    /// Draws one editable surface into the device frame: with <paramref name="fillBackground"/> its
    /// background colour (black when it has none or is null), then its layers (those
    /// <paramref name="include"/> accepts, all when null) in device-pixel space, clipped to
    /// <paramref name="area"/> (device pixels; null for the whole frame). A
    /// <paramref name="faded"/> surface is drawn translucent over what lies below it.
    /// </summary>
    private static void DrawEditorSurface(SKCanvas canvas, TouchButton surface, EditorFrame frame,
        DialRenderContext? dial, SKPath area, bool faded, bool fillBackground, Func<LayerBase, bool> include = null,
        Func<int, DialRenderContext> zoneDial = null)
    {
        canvas.Save();
        canvas.ClipRect(frame.Rect);
        if (area != null)
        {
            using var clip = frame.ToEditor(area);
            canvas.ClipPath(clip, antialias: true);
        }

        using var fade = new SKPaint { Color = SKColors.White.WithAlpha(EditorFadedAlpha) };
        if (faded)
            canvas.SaveLayer(frame.Rect, fade);

        // The state's background colour when it draws one, otherwise black: what the bare key
        // looks like on a page without a wallpaper.
        if (fillBackground)
        {
            using var bgPaint = new SKPaint
            {
                Color = surface is { BackgroundEnabled: true } ? surface.BackColor.ToSKColor() : SKColors.Black
            };
            canvas.DrawRect(frame.Rect, bgPaint);
        }

        // Device-pixel space inside the frame, so layer positions and scale match exactly what the
        // device render produces.
        canvas.Save();
        canvas.Translate(frame.OffsetX, frame.OffsetY);
        canvas.Scale(frame.Scale);

        foreach (var layer in surface?.Layers ?? [])
        {
            if (layer == null || !layer.Visible) continue;
            if (include != null && !include(layer)) continue;

            // A tap-zone strip layer shows the dial beside its zone, as on the device.
            DialRenderContext? layerDial = zoneDial != null && ReadsDial(layer)
                ? zoneDial(StripZoneOf(layer, frame.DeviceWidth, frame.DeviceHeight))
                : dial;

            switch (layer)
            {
                case ImageLayer image:
                    DrawImageLayerExtended(canvas, image, frame.DeviceWidth, frame.DeviceHeight, frame.FitWidth);
                    break;
                case TextLayer text:
                    DrawTextLayer(canvas, text, frame.DeviceWidth, frame.DeviceHeight, layerDial);
                    break;
                case SymbolLayer symbol:
                    DrawSymbolLayer(canvas, symbol, frame.DeviceWidth, frame.DeviceHeight, frame.FitWidth);
                    break;
                case PluginLayer plugin:
                    DrawPluginLayerExtended(canvas, plugin, frame.DeviceWidth, frame.DeviceHeight, frame.FitWidth);
                    break;
                case DialIndicatorLayer indicator:
                    DrawDialIndicatorLayer(canvas, indicator, frame.DeviceWidth, frame.DeviceHeight,
                        layerDial?.Normalized, frame.FitWidth);
                    break;
            }
        }

        canvas.Restore();

        if (faded)
            canvas.Restore();

        canvas.Restore();
    }

    /// <summary>Darkens the device frame outside segment <paramref name="index"/>.</summary>
    private static void ShadeOutsideSegment(SKCanvas canvas, EditorFrame frame, WheelSplitMode mode, int index)
    {
        using var area = WheelSplitGeometry.SegmentPath(mode, index, frame.DeviceWidth);
        using var segment = frame.ToEditor(area);

        canvas.Save();
        canvas.ClipRect(frame.Rect);
        canvas.ClipPath(segment, SKClipOperation.Difference, antialias: true);
        using var shade = new SKPaint { Color = new SKColor(0, 0, 0, 0x90) };
        canvas.DrawRect(frame.Rect, shade);
        canvas.Restore();
    }

    /// <summary>The divider lines of a split wheel, drawn into the editor's device frame.</summary>
    private static void DrawEditorDividers(SKCanvas canvas, EditorFrame frame, WheelSplitMode mode)
    {
        canvas.Save();
        canvas.ClipRect(frame.Rect);
        canvas.Translate(frame.OffsetX, frame.OffsetY);
        canvas.Scale(frame.Scale);
        WheelSplitGeometry.DrawDividers(canvas, mode, frame.DeviceWidth, new SKColor(255, 255, 255, 0x80),
            1f / frame.Scale);
        canvas.Restore();
    }

    /// <summary>
    /// Editor overlay for the segment under the pointer: a light accent tint and a thin outline,
    /// so the user sees which segment a click selects.
    /// </summary>
    private static void DrawWheelSegmentHover(SKCanvas canvas, EditorFrame frame, WheelSplitMode mode, int index)
    {
        using var visible = VisibleSegmentPath(frame, mode, index);
        using var tint = new SKPaint { Color = new SKColor(0x4D, 0xA3, 0xFF, 0x30), IsAntialias = true };
        canvas.DrawPath(visible, tint);
        using var edge = new SKPaint
        {
            Color = new SKColor(0x4D, 0xA3, 0xFF, 0x90), StrokeWidth = 1, IsAntialias = true, Style = SKPaintStyle.Stroke
        };
        canvas.DrawPath(visible, edge);
    }

    /// <summary>The part of a segment the round glass shows, in editor pixels. The caller disposes it.</summary>
    private static SKPath VisibleSegmentPath(EditorFrame frame, WheelSplitMode mode, int index)
    {
        using var area = WheelSplitGeometry.SegmentPath(mode, index, frame.DeviceWidth);
        using var segment = frame.ToEditor(area);
        using var circle = new SKPath();
        circle.AddOval(frame.Rect);
        return segment.Op(circle, SKPathOp.Intersect) ?? new SKPath(segment);
    }

    /// <summary>
    /// Editor overlay for the edited segment of a split wheel: an accent outline around the
    /// segment so it is clear which one the layers belong to.
    /// </summary>
    private static void DrawWheelSegmentOutline(SKCanvas canvas, EditorFrame frame, WheelSplitMode mode, int index)
    {
        // The visible part of the segment, so the outline follows the rim as well as the dividers.
        using var outline = VisibleSegmentPath(frame, mode, index);

        using var accent = new SKPaint
        {
            Color = new SKColor(0x4D, 0xA3, 0xFF), StrokeWidth = 2, IsAntialias = true, Style = SKPaintStyle.Stroke
        };
        canvas.DrawPath(outline, accent);
    }

    // Divider between the segments of a split wheel: thin and dim, so it separates without
    // competing with the segments' own content.
    private static readonly SKColor WheelDividerColor = new(255, 255, 255, 0x60);

    /// <summary>
    /// Renders a split wheel screen (<see cref="RotaryButton.SplitMode"/>), back to front: the
    /// all-segments surface's background and its layers behind the segments
    /// (<see cref="RotaryButton.SplitCanvas"/>); each segment clipped to its area and drawn from its
    /// own canvas (background colour when on, then layers); the divider lines; the all-segments
    /// layers in front. Dial layers see the wheel mode's label and live <paramref name="value"/>.
    /// The caller owns the bitmap.
    /// </summary>
    public static SKBitmap RenderWheelSegments(RotaryButton wheel, LoupixDeck.PluginSdk.AdjustmentValue? value,
        int size, WheelBackdrop backdrop)
    {
        ArgumentNullException.ThrowIfNull(wheel);

        var mode = wheel.SplitMode;
        var segments = wheel.ActiveSegments();
        var shared = wheel.SplitCanvas;
        var dial = new DialRenderContext(wheel.DisplayText, value);

        // Recorded, so the on-screen view can draw the wheel sharp at its own size (#251).
        using var recording = new RecordedRender(size, size);

        lock (SkiaRenderGate.Sync)
        {
            var canvas = recording.Canvas;
            DrawWheelBackground(canvas, backdrop,
                shared is { BackgroundEnabled: true } ? shared.BackColor.ToSKColor() : SKColors.Black, size);
            if (shared != null)
                DrawLayers(canvas, shared.Layers.Where(l => l is { BehindSegments: true }), size, size, dial);

            for (int i = 0; i < segments.Count; i++)
            {
                var segment = segments[i];
                using var area = WheelSplitGeometry.SegmentPath(mode, i, size);

                canvas.Save();
                canvas.ClipPath(area, antialias: true);

                if (segment.Canvas is { } segmentCanvas)
                {
                    if (segmentCanvas.BackgroundEnabled)
                        canvas.DrawColor(segmentCanvas.BackColor.ToSKColor());
                    DrawLayers(canvas, segmentCanvas.Layers, size, size, dial);
                }

                canvas.Restore();
            }

            if (wheel.ShowSplitDividers)
                WheelSplitGeometry.DrawDividers(canvas, mode, size, WheelDividerColor, Math.Max(1f, size / 120f));
            if (shared != null)
                DrawLayers(canvas, shared.Layers.Where(l => l is { BehindSegments: false }), size, size, dial);
            return recording.Finish();
        }
    }

    /// <summary>The resolved background of the wheel screen and the dim drawn over it; a null
    /// bitmap means none.</summary>
    public readonly record struct WheelBackdrop(SKBitmap Bitmap, double Opacity);

    /// <summary>
    /// Resolves the background behind the wheel screen, before the render gate is taken: the
    /// touch page's main wallpaper as the touch keys draw it when the workspace's wheel follows the
    /// touch pages (issue #760), otherwise the wheel mode's own background (issue #743) baked to
    /// the screen.
    /// </summary>
    public static WheelBackdrop ResolveWheelBackdrop(LoupedeckConfig config, RotaryButton wheel, int size)
    {
        if (config?.ActiveWorkspace?.WheelFollowsTouchBackground == true)
        {
            // The panel-sized bake the touch keys use, so following costs no extra bake.
            var (wallpaper, opacity) = ResolveWallpaper(config);
            return new WheelBackdrop(wallpaper, opacity);
        }

        WallpaperSlot slot = wheel?.WheelBackground;
        return new WheelBackdrop(GetOrBakeSlot(slot, size, size), slot?.Opacity ?? 0);
    }

    /// <summary>
    /// Paints the wheel screen's background: the resolved <paramref name="backdrop"/>, its largest
    /// centred square scaled to the screen, with its dim on top, or <paramref name="fallback"/>
    /// when there is none. The backdrop wins over the background colour of the mode's canvas,
    /// which defaults to black and would otherwise hide it.
    /// </summary>
    private static void DrawWheelBackground(SKCanvas canvas, WheelBackdrop backdrop, SKColor fallback, int size)
    {
        SKBitmap background = backdrop.Bitmap;
        if (background == null)
        {
            canvas.Clear(fallback);
            return;
        }

        canvas.Clear(SKColors.Black);
        int side = Math.Min(background.Width, background.Height);
        var source = SKRect.Create((background.Width - side) / 2f, (background.Height - side) / 2f, side, side);
        canvas.DrawBitmap(background, source, new SKRect(0, 0, size, size),
            new SKSamplingOptions(SKFilterMode.Linear), paint: null);
        if (backdrop.Opacity > 0)
        {
            using var dim = new SKPaint { Color = new SKColor(0, 0, 0, (byte)(255 * backdrop.Opacity)) };
            canvas.DrawRect(0, 0, size, size, dim);
        }
    }

    /// <summary>
    /// Lets a plugin draw the wheel screen (<paramref name="size"/> square) onto a black canvas.
    /// Returns the frame, or null when <paramref name="render"/> declines or throws, so the caller
    /// falls back to the normal wheel look. The caller owns the bitmap.
    /// </summary>
    public static SKBitmap RenderWheelPlugin(int size, Func<LoupixDeck.PluginSdk.IRenderCanvas, bool> render)
    {
        ArgumentNullException.ThrowIfNull(render);

        try
        {
            // Recorded, so the on-screen view can draw the wheel sharp at its own size (#251).
            using var recording = new RecordedRender(size, size);
            lock (SkiaRenderGate.Sync)
            {
                recording.Canvas.Clear(SKColors.Black);
                if (render(new SkiaRenderCanvas(recording.Canvas, size, size)))
                    return recording.Finish();
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Plugin wheel render failed: {ex.Message}");
        }

        return null;
    }

    /// <summary>
    /// Returns <paramref name="frame"/> with a ring along the inner edge of the round wheel screen,
    /// the cue that the wheel has an fn binding while the fn layer is on (#779). Drawn into a new
    /// recording so the on-screen view shows the ring too. Disposes <paramref name="frame"/>.
    /// </summary>
    public static SKBitmap AddWheelRing(SKBitmap frame, SKColor color, int size)
    {
        ArgumentNullException.ThrowIfNull(frame);

        SKBitmap ringed;
        using (var recording = new RecordedRender(size, size))
        {
            lock (SkiaRenderGate.Sync)
            {
                var canvas = recording.Canvas;
                if (frame is RecordedBitmap { Picture: { } picture })
                    canvas.DrawPicture(picture);
                else
                    canvas.DrawBitmap(frame, new SKRect(0, 0, size, size));

                // Kept clear of the very edge, which the bezel covers.
                float stroke = size * 0.03f;
                float radius = size / 2f - stroke / 2f - size * 0.015f;
                using var paint = new SKPaint
                {
                    IsAntialias = true,
                    Style = SKPaintStyle.Stroke,
                    StrokeWidth = stroke,
                    Color = color
                };
                canvas.DrawCircle(size / 2f, size / 2f, radius, paint);
                ringed = recording.Finish();
            }
        }

        frame.Dispose();
        return ringed;
    }

    /// <summary>
    /// Renders the Loupedeck CT's round wheel screen (<paramref name="size"/> square, the
    /// visible area being the inscribed circle): the wheel's <see cref="RotaryButton.DisplayText"/>
    /// centred, or — when the wheel is bound to an adjustment command — a 270° arc filled to the
    /// value with the value text in the middle and the label above it. Same rules as a strip
    /// segment's <see cref="DrawAdjustmentIndicator"/>: a <c>NaN</c> position draws the text
    /// without an arc.
    /// </summary>
    public static SKBitmap RenderWheelScreen(RotaryButton wheel, LoupixDeck.PluginSdk.AdjustmentValue? value, int size,
        WheelBackdrop backdrop)
    {

        // Recorded, so the on-screen view can draw the wheel sharp at its own size (#251).
        using var recording = new RecordedRender(size, size);

        lock (SkiaRenderGate.Sync)
        {
            var canvas = recording.Canvas;
            DrawWheelBackground(canvas, backdrop, SKColors.Black, size);

            var label = wheel?.DisplayText;
            bool hasLabel = !string.IsNullOrWhiteSpace(label);
            bool hasText = value.HasValue && !string.IsNullOrWhiteSpace(value.Value.Text);
            bool hasArc = value.HasValue && !double.IsNaN(value.Value.Normalized);

            // Text stays inside a square inscribed well within the circle, so a long label
            // wraps instead of running off the round glass.
            float textBox = size * 0.62f;
            float textLeft = (size - textBox) / 2f;

            if (hasArc)
            {
                // The same arc a default DialIndicatorLayer draws at scale 1, so "Edit appearance"
                // opens on exactly this look; the layer's defaults are the single source of the
                // proportions, angles and palette.
                var defaults = new DialIndicatorLayer();
                float stroke = size * (float)defaults.Thickness;
                float inset = stroke / 2f + size * (float)defaults.Inset;
                var arcRect = new SKRect(inset, inset, size - inset, size - inset);
                DrawIndicatorArc(canvas, arcRect, (float)defaults.StartAngle, (float)defaults.SweepAngle,
                    value.Value.Normalized, stroke, SKStrokeCap.Round,
                    defaults.TrackColor.ToSKColor(), defaults.FillColor.ToSKColor());
            }

            if (hasLabel && hasText)
            {
                float half = textBox / 2f;
                DrawTextAt(canvas, label, SKColors.White, 22, centered: true,
                    posX: textLeft, posY: textLeft, imageWidth: textBox, imageHeight: half * 0.8f, bold: false);
                DrawTextAt(canvas, value.Value.Text, SKColors.White, 40, centered: true,
                    posX: textLeft, posY: textLeft + half * 0.8f, imageWidth: textBox, imageHeight: half * 1.2f, bold: true);
            }
            else if (hasLabel || hasText)
            {
                DrawTextAt(canvas, hasText ? value.Value.Text : label, SKColors.White, hasText ? 40 : 30,
                    centered: true, posX: textLeft, posY: textLeft, imageWidth: textBox, imageHeight: textBox,
                    bold: hasText);
            }

            return recording.Finish();
        }
    }

    private static readonly SKColor WheelMenuHighlight = new(0x3D, 0x9B, 0xFF);
    private static readonly SKColor WheelMenuDim = new(0x8A, 0x8A, 0x8A);

    /// <summary>
    /// Renders the CT wheel's mode menu on its round screen: the highlighted mode large in a pill
    /// across the middle, its neighbours dimmed above and below (wrapping, like the menu itself),
    /// and the highlight's position at the bottom.
    /// </summary>
    public static SKBitmap RenderWheelMenu(IReadOnlyList<string> labels, int highlight, int size)
    {
        ArgumentNullException.ThrowIfNull(labels);
        // Recorded, so the on-screen view can draw the wheel sharp at its own size (#251).
        using var recording = new RecordedRender(size, size);

        lock (SkiaRenderGate.Sync)
        {
            var canvas = recording.Canvas;
            canvas.Clear(SKColors.Black);

            var count = labels.Count;
            if (count == 0)
            {
                return recording.Finish();
            }

            float rowHeight = size * 0.24f;
            float centreTop = (size - rowHeight) / 2f;
            float pillInset = size * 0.12f;

            using (var pill = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = WheelMenuHighlight })
            {
                canvas.DrawRoundRect(new SKRect(pillInset, centreTop, size - pillInset, centreTop + rowHeight),
                    rowHeight / 2f, rowHeight / 2f, pill);
            }

            // The rows above and below sit where the circle is narrower, so their boxes shrink.
            void Row(int offset, float textSize, SKColor color, bool bold)
            {
                if (count < 2 && offset != 0) return;
                if (count == 2 && offset == -1) return; // two modes: show the other one once, below
                var index = ((highlight + offset) % count + count) % count;
                float top = centreTop + offset * rowHeight * 1.05f;
                float inset = pillInset + Math.Abs(offset) * size * 0.06f;
                DrawTextAt(canvas, labels[index], color, textSize, centered: true, posX: inset, posY: top,
                    imageWidth: size - inset * 2, imageHeight: rowHeight, bold: bold);
            }

            Row(-1, 18, WheelMenuDim, false);
            Row(1, 18, WheelMenuDim, false);
            Row(0, 24, SKColors.White, true);

            DrawTextAt(canvas, $"{highlight + 1} / {count}", WheelMenuDim, 13, centered: true,
                posX: 0, posY: size * 0.82f, imageWidth: size, imageHeight: size * 0.1f);

            return recording.Finish();
        }
    }

    /// <summary>
    /// Composites two side-strip bitmaps into a single frame for a swipe-follow
    /// animation. <paramref name="current"/> is drawn shifted vertically by
    /// <paramref name="offsetY"/> and <paramref name="neighbor"/> fills the gap it
    /// leaves: a negative offset (finger moving up, paging to the next page) reveals
    /// the neighbor entering from below; a positive offset (finger down, previous page)
    /// reveals it from above. <paramref name="neighbor"/> may be null (no adjacent
    /// page) — then only the shifted current page is drawn over black.
    /// </summary>
    public static SKBitmap ComposeVerticalSlide(SKBitmap current, SKBitmap neighbor, int offsetY)
    {
        ArgumentNullException.ThrowIfNull(current);

        var width = current.Width;
        var height = current.Height;
        var bitmap = new SKBitmap(width, height);

        lock (SkiaRenderGate.Sync)
        {
            using var canvas = new SKCanvas(bitmap);
            canvas.Clear(SKColors.Black);
            canvas.DrawBitmap(current, 0, offsetY, SKSamplingOptions.Default, paint: null);
            if (neighbor != null)
            {
                var neighborY = offsetY < 0 ? offsetY + height : offsetY - height;
                canvas.DrawBitmap(neighbor, 0, neighborY, SKSamplingOptions.Default, paint: null);
            }
            canvas.Flush();
        }

        return bitmap;
    }

    /// <summary>
    /// Horizontal analogue of <see cref="ComposeVerticalSlide"/> for the touch-page slide, drawn
    /// into <paramref name="target"/> (the size of <paramref name="current"/>) so a slide reuses
    /// one frame buffer. <paramref name="current"/> is drawn shifted horizontally by
    /// <paramref name="offsetX"/> and <paramref name="neighbor"/> fills the gap it leaves: a
    /// negative offset (paging to the next page) reveals the neighbor entering from the right; a
    /// positive offset (previous page) reveals it from the left. <paramref name="neighbor"/> may
    /// be null — then only the shifted current page is drawn over black.
    /// </summary>
    public static void DrawHorizontalSlide(SKBitmap target, SKBitmap current, SKBitmap neighbor, int offsetX)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(current);

        var width = current.Width;

        lock (SkiaRenderGate.Sync)
        {
            using var canvas = new SKCanvas(target);
            canvas.Clear(SKColors.Black);
            canvas.DrawBitmap(current, offsetX, 0, SKSamplingOptions.Default, paint: null);
            if (neighbor != null)
            {
                var neighborX = offsetX < 0 ? offsetX + width : offsetX - width;
                canvas.DrawBitmap(neighbor, neighborX, 0, SKSamplingOptions.Default, paint: null);
            }
            canvas.Flush();
        }
    }

    /// <summary>
    /// Composes a page's slot bitmaps into a single grid-region bitmap
    /// (<paramref name="columns"/>*<paramref name="keySize"/> × <paramref name="rows"/>*<paramref name="keySize"/>),
    /// laid out left-to-right, top-to-bottom. Null slots stay black. Only the first
    /// <c>columns*rows</c> slots (the touch grid) are used — trailing side-strip slots are
    /// ignored. Used to build the outgoing/incoming frames for the touch-page slide.
    /// </summary>
    /// <param name="keySize">Edge length of one key, from the device's geometry. Required
    /// rather than defaulted so a caller that still assumes 90 fails to compile.</param>
    public static SKBitmap ComposeTouchGrid(IReadOnlyList<SKBitmap> slots, LoupedeckDevice.Device.LoupedeckDevice device)
    {
        var count = slots?.Count ?? 0;
        return ComposeTouchGrid(i => i < count ? slots[i] : null, device);
    }

    /// <summary>
    /// Composes the grid from the buttons' current <see cref="TouchButton.RenderedImage"/>s,
    /// indexed by <see cref="TouchButton.Index"/>.
    /// </summary>
    /// <remarks>
    /// A rendered image belongs to its button, which frees it a few renders after replacing it.
    /// Holding those bitmaps across a render pass and composing them afterwards let a busy key
    /// (a plugin pushing state, dynamic text) free one first, and the compose then drew freed
    /// pixels: a native crash in the touch-page slide. Each image is read here, inside the
    /// render gate that the retirement also takes, so the one drawn is always alive.
    /// </remarks>
    public static SKBitmap ComposeTouchGrid(IEnumerable<TouchButton> buttons, LoupedeckDevice.Device.LoupedeckDevice device)
    {
        ArgumentNullException.ThrowIfNull(device);

        var byIndex = new TouchButton[device.Columns * device.Rows];
        foreach (var button in buttons ?? [])
        {
            if (button != null && button.Index >= 0 && button.Index < byIndex.Length)
                byIndex[button.Index] = button;
        }

        return ComposeTouchGrid(i => byIndex[i]?.RenderedImage, device);
    }

    /// <summary><paramref name="slotAt"/> is called under the render gate, once per grid slot.</summary>
    private static SKBitmap ComposeTouchGrid(Func<int, SKBitmap> slotAt, LoupedeckDevice.Device.LoupedeckDevice device)
    {
        ArgumentNullException.ThrowIfNull(device);

        SKSizeI size = device.GetGridRegionSize();
        var bitmap = new SKBitmap(size.Width, size.Height);

        lock (SkiaRenderGate.Sync)
        {
            using var canvas = new SKCanvas(bitmap);
            canvas.Clear(device.BlankColor);
            var count = device.Columns * device.Rows;
            for (var i = 0; i < count; i++)
            {
                var slot = slotAt(i);
                if (slot == null) continue;

                // Calibrated position, so a gapped grid keeps its gaps here too. The canvas
                // clips an outer key that hangs over the edge, exactly as the panel does.
                SKRectI rect = device.GetKeyRectInGridRegion(i);
                canvas.DrawBitmap(slot, rect.Left, rect.Top, SKSamplingOptions.Default, paint: null);
            }
            canvas.Flush();
        }

        // The slide draws the outgoing and incoming grids into every one of its frames.
        bitmap.SetImmutable();
        return bitmap;
    }

    /// <summary>
    /// Renders a side strip in free-draw mode: the strip's wallpaper region as the
    /// background, with the page's <see cref="RotaryButtonPage.StripCanvas"/> layers
    /// (image/text/symbol) composited on top across the full 60×270 surface. No per-knob
    /// labels are drawn, but an indicator layer and a text layer with a dial source show the
    /// dial next to the tap zone the layer's centre sits in: <paramref name="zoneDial"/> resolves
    /// that dial's label and value per zone (top 0, middle 1, bottom 2). Falls back to just the background
    /// when the canvas is empty. <paramref name="drawBackground"/> false leaves the background
    /// transparent, for a strip composited over a video wallpaper.
    /// </summary>
    public static SKBitmap RenderStripCanvas(
        TouchButton canvas,
        LoupedeckConfig config,
        int width,
        int height,
        RotarySide side,
        bool drawBackground = true,
        Func<int, DialRenderContext> zoneDial = null)
    {
        // Recorded, so the on-screen view can draw the strip sharp at its own size (#251).
        using var recording = new RecordedRender(width, height);

        lock (SkiaRenderGate.Sync)
        {
            var skCanvas = recording.Canvas;

            // No wallpaper → fall back to the canvas's own background colour (default black),
            // matching touch-button behaviour. Avoids sending a washed-out grey to the device.
            if (drawBackground)
            {
                var fallback = canvas?.BackColor.ToSKColor() ?? SKColors.Black;
                DrawStripWallpaperOrColor(skCanvas, config, side, width, height, fallback);
            }

            foreach (var layer in canvas?.Layers ?? [])
            {
                DialRenderContext? dial = zoneDial != null && ReadsDial(layer)
                    ? zoneDial(StripZoneOf(layer, width, height))
                    : null;
                DrawLayers(skCanvas, [layer], width, height, dial);
            }

            return recording.Finish();
        }
    }

    /// <summary>True when a layer draws a dial's label or value: an indicator, or a text layer
    /// with a dial source.</summary>
    public static bool ReadsDial(LayerBase layer) =>
        layer is DialIndicatorLayer or TextLayer { IsDynamicText: true };

    /// <summary>
    /// The tap zone (top 0, middle 1, bottom 2) a strip-canvas layer's centre sits in; the
    /// middle zone for a layer without bounds. The zones split the strip into equal thirds,
    /// as the tap routing does.
    /// </summary>
    public static int StripZoneOf(LayerBase layer, int width, int height)
    {
        if (height <= 0 || GetLayerDeviceRect(layer, width, height) is not { } rect)
            return RotaryButtonPage.StripSegmentCount / 2;

        var zone = (int)Math.Floor(rect.MidY * RotaryButtonPage.StripSegmentCount / height);
        return Math.Clamp(zone, 0, RotaryButtonPage.StripSegmentCount - 1);
    }

    /// <summary>
    /// Fills a side strip with its true region of the page wallpaper (left = panel
    /// x 0–60, right = x 420–480), scaled from the stored 480×270 wallpaper, with the
    /// page's opacity dim on top. Falls back to <paramref name="fallbackColor"/> (black,
    /// or the free-draw canvas's own background) when no wallpaper is set.
    /// </summary>
    // Linear: identical to nearest at the device's exact 1:1 cutout, and smooth when a recorded
    // strip is played back larger in the on-screen view (issue #251).
    private static readonly SKSamplingOptions StripWallpaperSampling = new(SKFilterMode.Linear, SKMipmapMode.None);

    /// <summary>
    /// Paints what sits behind a plugin-drawn side strip: this strip's region of the page
    /// wallpaper, or black without one. A provider that clears its canvas covers it exactly as
    /// before; one that leaves its background transparent lets the wallpaper show through, the
    /// same way the segmented and free-draw strips already sit on it.
    ///
    /// Must be called under <see cref="SkiaRenderGate"/>.Sync, like everything else that draws.
    /// </summary>
    public static void DrawPluginStripBackground(
        SKCanvas canvas,
        LoupedeckConfig config,
        RotarySide side,
        int width,
        int height)
        => DrawStripWallpaperOrColor(canvas, config, side, width, height, SKColors.Black);

    /// <summary>
    /// Puts a strip rendered without its background (for a video wallpaper) back onto that
    /// background — the strip's wallpaper region, or <paramref name="fallback"/> without one — so
    /// the same render also serves the on-screen view instead of drawing the strip a second time.
    /// The strip is drawn from its recording where it has one, which keeps the result sharp in the
    /// on-screen view (#251). The caller keeps ownership of <paramref name="strip"/>.
    /// </summary>
    public static SKBitmap ComposeStripOverBackground(
        SKBitmap strip,
        LoupedeckConfig config,
        RotarySide side,
        int width,
        int height,
        SKColor fallback)
    {
        ArgumentNullException.ThrowIfNull(strip);

        using var recording = new RecordedRender(width, height);
        lock (SkiaRenderGate.Sync)
        {
            var canvas = recording.Canvas;
            DrawStripWallpaperOrColor(canvas, config, side, width, height, fallback);

            if (strip is RecordedBitmap { Picture: { } picture })
                canvas.DrawPicture(picture);
            else
                canvas.DrawBitmap(strip, new SKRect(0, 0, width, height), SKSamplingOptions.Default);

            var composed = recording.Finish();
            composed.SetImmutable();
            return composed;
        }
    }

    private static void DrawStripWallpaperOrColor(
        SKCanvas canvas,
        LoupedeckConfig config,
        RotarySide side,
        int width,
        int height,
        SKColor fallbackColor)
    {
        // A dedicated side-display wallpaper overdraws the main wallpaper's region.
        var (sideWallpaper, sideOpacity) = ResolveSideWallpaper(config, side, width, height);
        if (sideWallpaper != null)
        {
            var sideDest = new SKRect(0, 0, width, height);
            canvas.DrawBitmap(sideWallpaper, sideDest, StripWallpaperSampling, paint: null);
            if (sideOpacity > 0)
            {
                using var dim = new SKPaint { Color = new SKColor(0, 0, 0, (byte)(255 * sideOpacity)) };
                canvas.DrawRect(sideDest, dim);
            }
            return;
        }

        var (wallpaper, opacity) = ResolveWallpaper(config);

        if (wallpaper == null)
        {
            canvas.Clear(fallbackColor);
            return;
        }

        // Panel-space x where this strip starts: left at 0, right at panel width - strip width.
        int panelWidth = config.Geometry.PanelWidth;
        int stripWidth = config.Geometry.StripWidth;
        var panelStartX = side == RotarySide.Right ? panelWidth - stripWidth : 0;
        var scaleX = wallpaper.Width / (float)panelWidth;
        var scaleY = wallpaper.Height / (float)height; // strip height == panel height

        var srcRect = new SKRect(
            panelStartX * scaleX,
            0,
            (panelStartX + stripWidth) * scaleX,
            height * scaleY);
        var destRect = new SKRect(0, 0, width, height);

        canvas.DrawBitmap(wallpaper, srcRect, destRect, StripWallpaperSampling, paint: null);

        if (opacity > 0)
        {
            using var dim = new SKPaint { Color = new SKColor(0, 0, 0, (byte)(255 * opacity)) };
            canvas.DrawRect(destRect, dim);
        }
    }

    /// <summary>
    /// Paints a folder slot's wallpaper cutout, or the fallback colour when the page has none.
    /// <paramref name="wallpaperSource"/> is the part of the panel-wide wallpaper the key covers
    /// (<c>device.GetWallpaperKeyRect</c>), which is what the page's own keys sample, so a folder shows the
    /// wallpaper exactly where the page did. Without it the cutout is taken from a gapless grid that starts at
    /// the wallpaper's origin, which is not where the grid sits on a device with side strips.
    /// </summary>
    private static void DrawWallpaperOrColor(
        SKCanvas canvas,
        LoupedeckConfig config,
        int slotIndex,
        int width,
        int height,
        int gridColumns,
        Color fallbackColor,
        SKRectI? wallpaperSource = null)
    {
        var (wallpaperToUse, opacityToUse) = ResolveWallpaper(config);

        if (ReferenceEquals(wallpaperToUse, WallpaperBehindKeys))
        {
            canvas.Clear(SKColors.Transparent);
        }
        else if (wallpaperToUse != null && (gridColumns > 0 || wallpaperSource != null))
        {
            var col = gridColumns > 0 ? slotIndex % gridColumns : 0;
            var row = gridColumns > 0 ? slotIndex / gridColumns : 0;

            var srcRect = wallpaperSource is { } source
                ? new SKRect(source.Left, source.Top, source.Right, source.Bottom)
                : new SKRect(
                    col * width,
                    row * height,
                    (col + 1) * width,
                    (row + 1) * height);
            var destRect = new SKRect(0, 0, width, height);

            canvas.DrawBitmap(wallpaperToUse, srcRect, destRect, SKSamplingOptions.Default, paint: null);

            using var paint = new SKPaint();
            paint.Color = new SKColor(0, 0, 0, (byte)(255 * opacityToUse));
            canvas.DrawRect(destRect, paint);
        }
        else
        {
            canvas.Clear(fallbackColor.ToSKColor());
        }
    }

    /// <summary>Factor for a text size that was chosen for the keys of USB decks, which have 74 to
    /// 96 px. Those get it as it is; the 180 px keys of a remote deck need twice the size.</summary>
    private static int FixedTextScale(int keySize) => Math.Max(1, keySize / 90);

    public static SKBitmap RenderTextToBitmap(string text, int imageWidth, int imageHeight)
    {
        // Create an SKBitmap for rendering
        var bitmap = new SKBitmap(imageWidth, imageHeight);
        using var canvas = new SKCanvas(bitmap);

        // Set black background
        canvas.Clear(SKColors.Black);

        // Draw text
        DrawTextAt(
            canvas,
            text,
            SKColors.White,
            14 * FixedTextScale(imageHeight),
            true,
            0,
            0,
            imageWidth,
            imageHeight
        );

        // Convert SKBitmap to RenderTargetBitmap
        return bitmap;
    }

    /// <summary>
    /// Draws text at the given position in the specified DrawingContext.
    /// </summary>
    // Small reference-keyed LRU of decoded plugin images, so a plugin that holds a static image
    // and draws it every frame (via IRenderCanvas.DrawImage(byte[])) only pays the decode once.
    // Keyed by the byte[] instance (treat the array as immutable). All access + the Skia
    // Decode/Dispose happen under SkiaRenderGate.Sync (callers already hold it; the lock is
    // re-entrant), so evicted bitmaps are disposed without racing an active render.
    private const int ImageCacheCapacity = 32;
    private static readonly LinkedList<KeyValuePair<byte[], SKBitmap>> ImageLru = new();
    private static readonly Dictionary<byte[], LinkedListNode<KeyValuePair<byte[], SKBitmap>>> ImageCache
        = new(ReferenceEqualityComparer.Instance);

    /// <summary>Decodes <paramref name="bytes"/> to an <see cref="SKBitmap"/>, caching by array
    /// reference. The returned bitmap is owned by the cache — callers must NOT dispose it. Returns
    /// null on empty/undecodable input. Must be called under <see cref="SkiaRenderGate"/>.Sync.</summary>
    internal static SKBitmap DecodeCached(byte[] bytes)
    {
        if (bytes is not { Length: > 0 }) return null;

        lock (SkiaRenderGate.Sync)
        {
            if (ImageCache.TryGetValue(bytes, out var existing))
            {
                ImageLru.Remove(existing);
                ImageLru.AddFirst(existing);
                return existing.Value.Value;
            }

            var bmp = DecodeImage(bytes);
            if (bmp == null) return null;

            var node = ImageLru.AddFirst(new KeyValuePair<byte[], SKBitmap>(bytes, bmp));
            ImageCache[bytes] = node;

            while (ImageCache.Count > ImageCacheCapacity && ImageLru.Last is { } last)
            {
                ImageLru.RemoveLast();
                ImageCache.Remove(last.Value.Key);
                last.Value.Value.Dispose();
            }

            return bmp;
        }
    }

    private const float SvgImageSize = 512f;

    /// <summary>Decodes PNG, JPEG and the other Skia formats, and SVG, which is rendered with its
    /// longest edge at 512 pixels. The caller owns the bitmap. Null when the bytes are not an image.</summary>
    public static SKBitmap DecodeImage(byte[] bytes)
    {
        if (bytes is not { Length: > 0 }) return null;
        if (!LooksLikeSvg(bytes))
        {
            using var codec = SKCodec.Create(new SKMemoryStream(bytes));
            return codec == null ? null : SKBitmap.Decode(codec);
        }

        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            using var svg = new Svg.Skia.SKSvg();
            var picture = svg.Load(stream);
            if (picture == null) return null;

            var bounds = picture.CullRect;
            if (bounds.Width <= 0 || bounds.Height <= 0) return null;

            var scale = SvgImageSize / Math.Max(bounds.Width, bounds.Height);
            var bitmap = new SKBitmap(new SKImageInfo(
                Math.Max(1, (int)Math.Round(bounds.Width * scale)),
                Math.Max(1, (int)Math.Round(bounds.Height * scale)),
                SKColorType.Bgra8888, SKAlphaType.Premul));
            using var canvas = new SKCanvas(bitmap);
            canvas.Clear(SKColors.Transparent);
            canvas.Scale(scale);
            canvas.Translate(-bounds.Left, -bounds.Top);
            canvas.DrawPicture(picture);
            canvas.Flush();
            return bitmap;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"BitmapHelper: an SVG image could not be read: {ex.Message}");
            return null;
        }
    }

    /// <summary>True when the bytes start like an SVG document: an svg element within the first kilobyte.</summary>
    private static bool LooksLikeSvg(byte[] bytes)
    {
        var head = Encoding.UTF8.GetString(bytes, 0, Math.Min(bytes.Length, 1024)).TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        return head.StartsWith('<') && head.Contains("<svg", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Single-line advance width of <paramref name="text"/> in the UI font (no wrap).
    /// Backs <c>IRenderCanvas.MeasureText</c> so plugins can fit/ellipsize without their own Skia.</summary>
    internal static float MeasureTextWidth(string text, float fontSize, bool bold = false, bool italic = false)
    {
        if (string.IsNullOrEmpty(text)) return 0f;
        using var font = new SKFont(GetTextTypeface(bold, italic), fontSize);
        return FallbackText.Measure(font, text);
    }

    internal static void DrawTextAt(
        SKCanvas canvas,
        string text,
        SKColor color,
        float textSize,
        bool centered,
        float posX = 0,
        float posY = 0,
        float imageWidth = 90,
        float imageHeight = 90,
        bool bold = false,
        bool italic = false,
        bool outlined = false,
        SKColor outlineColor = default,
        string fontFamily = null)
    {
        // Center maps to (Center, Middle); top-left to (Left, Top).
        DrawTextAligned(canvas, text, color, textSize, centered ? 1 : 0, centered ? 1 : 0,
            posX, posY, imageWidth, imageHeight, bold, italic, outlined, outlineColor, fontFamily);
    }

    /// <summary>
    /// Core wrapped-text renderer with independent horizontal (<paramref name="hAlign"/>:
    /// 0=Left, 1=Center, 2=Right) and vertical (<paramref name="vAlign"/>: 0=Top, 1=Middle,
    /// 2=Bottom) alignment within the box. Backs both <see cref="DrawTextAt"/> and the canvas
    /// alignment overload.
    /// </summary>
    internal static void DrawTextAligned(
        SKCanvas canvas, string text, SKColor color, float textSize,
        int hAlign, int vAlign,
        float posX = 0, float posY = 0, float imageWidth = 90, float imageHeight = 90,
        bool bold = false, bool italic = false, bool outlined = false, SKColor outlineColor = default,
        string fontFamily = null)
    {
        if (canvas == null || string.IsNullOrEmpty(text))
            throw new ArgumentException("Canvas and text must not be null!");

        // Snap fill/outline onto the panel colour grid. A glyph interior is a flat fill, and a
        // grid-aligned colour quantizes with a zero residual, so it picks up no dither pattern
        // — on text that would read as grain rather than as a smoother gradient. Anti-aliased
        // edges blend towards the background and still dither, which keeps them smooth.
        // Symbols, images and animations are deliberately left to dither. See
        // Rgb565Dither.SnapToGrid.
        color = Rgb565Dither.SnapToGrid(color);
        outlineColor = Rgb565Dither.SnapToGrid(outlineColor);

        // Reuse the cached typeface; only the per-size SKFont is allocated here and
        // it is disposed at scope exit so it does not leak to the finalizer thread.
        var typeface = GetTextTypeface(bold, italic, fontFamily);

        using var font = new SKFont(typeface, textSize)
        {
            Edging = SKFontEdging.Antialias,
            Subpixel = true,
            Hinting = SKFontHinting.Full
        };

        using var textPaint = new SKPaint();

        textPaint.Color = color;
        textPaint.Style = SKPaintStyle.Fill;
        textPaint.IsAntialias = true;
        textPaint.StrokeJoin = SKStrokeJoin.Round;
        textPaint.StrokeCap = SKStrokeCap.Round;

        // Split text into lines based on available width
        var lines = WrapText(text, font, imageWidth);
        var lineHeight = font.Spacing;
        var totalHeight = lineHeight * lines.Count;
        var startY = vAlign switch
        {
            0 => posY - font.Metrics.Ascent,                                   // Top
            2 => posY + (imageHeight - totalHeight) - font.Metrics.Ascent,     // Bottom
            _ => posY + ((imageHeight - totalHeight) / 2) - font.Metrics.Ascent  // Middle
        };

        // Draw every line
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];

            var textWidth = FallbackText.Measure(font, line);
            var drawX = hAlign switch
            {
                0 => posX,                                  // Left
                2 => posX + (imageWidth - textWidth),       // Right
                _ => posX + ((imageWidth - textWidth) / 2f)   // Center
            };

            var drawY = startY + (i * lineHeight);

            if (outlined)
            {
                using var outlinePaint = new SKPaint();

                outlinePaint.Color = outlineColor;
                outlinePaint.Style = SKPaintStyle.Stroke;
                outlinePaint.StrokeWidth = 3;
                outlinePaint.IsAntialias = true;
                outlinePaint.StrokeJoin = SKStrokeJoin.Round;
                outlinePaint.StrokeCap = SKStrokeCap.Round;

                FallbackText.Draw(canvas, line, drawX, drawY, font, outlinePaint);
            }

            FallbackText.Draw(canvas, line, drawX, drawY, font, textPaint);
        }
    }

    private static List<string> WrapText(string text, SKFont font, float maxWidth)
    {
        List<string> lines = [];
        if (string.IsNullOrEmpty(text))
            return lines;

        ReadOnlySpan<char> span = text.AsSpan();
        if (span.Contains('\n'))
        {
            foreach (Range range in span.Split('\n'))
            {
                ReadOnlySpan<char> segment = span[range];
                if (segment is [.., '\r'])
                    segment = segment[..^1];
                WrapParagraph(segment, font, maxWidth, lines);
            }

            return lines;
        }

        WrapParagraph(span, font, maxWidth, lines);
        return lines;
    }

    private static void WrapParagraph(ReadOnlySpan<char> text, SKFont font, float maxWidth, List<string> lines)
    {
        StringBuilder currentLine = new();

        foreach (Range wordRange in text.Split(' '))
        {
            ReadOnlySpan<char> word = text[wordRange];
            if (MeasureJoined(font, currentLine, word) <= maxWidth)
            {
                if (currentLine.Length > 0)
                    currentLine.Append(' ');
                currentLine.Append(word);
                continue;
            }

            if (currentLine.Length > 0)
            {
                lines.Add(currentLine.ToString());
                currentLine.Clear();
            }

            if (FallbackText.Measure(font, word) > maxWidth)
            {
                foreach (char c in word)
                {
                    int mark = currentLine.Length;
                    currentLine.Append(c);
                    if (MeasureLine(font, currentLine) <= maxWidth)
                        continue;

                    currentLine.Length = mark;
                    lines.Add(currentLine.ToString());
                    currentLine.Clear();
                    currentLine.Append(c);
                }
            }
            else
            {
                currentLine.Append(word);
            }
        }

        if (currentLine.Length > 0)
            lines.Add(currentLine.ToString());
    }

    private static float MeasureJoined(SKFont font, StringBuilder current, ReadOnlySpan<char> word)
    {
        int extra = current.Length == 0 ? word.Length : 1 + word.Length;
        int total = current.Length + extra;
        if (total == 0)
            return 0;

        if (total <= 256)
        {
            Span<char> buffer = stackalloc char[total];
            current.CopyTo(0, buffer, current.Length);
            int written = current.Length;
            if (written > 0)
                buffer[written++] = ' ';
            word.CopyTo(buffer[written..]);
            return FallbackText.Measure(font, buffer);
        }

        int mark = current.Length;
        if (mark > 0)
            current.Append(' ');
        current.Append(word);
        float width = MeasureLine(font, current);
        current.Length = mark;
        return width;
    }

    private static float MeasureLine(SKFont font, StringBuilder line)
    {
        if (line.Length == 0)
            return 0;

        if (line.Length <= 256)
        {
            Span<char> buffer = stackalloc char[line.Length];
            line.CopyTo(0, buffer, line.Length);
            return FallbackText.Measure(font, buffer);
        }

        return FallbackText.Measure(font, line.ToString());
    }
}