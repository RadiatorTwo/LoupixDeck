using SkiaSharp;

namespace LoupixDeck.LoupedeckDevice.MxKeypad;

/// <summary>Part of the panel to send: its place, its pixels and the keys it shows.</summary>
public sealed class MxKeypadImage(SKRectI region, SKBitmap pixels, IReadOnlyDictionary<int, long> covers)
    : IDisposable
{
    /// <summary>Where on the panel the image goes.</summary>
    public SKRectI Region { get; } = region;

    /// <summary>The pixels of <see cref="Region"/>.</summary>
    public SKBitmap Pixels { get; } = pixels;

    /// <summary>The keys the image shows, each with the version of its content.</summary>
    public IReadOnlyDictionary<int, long> Covers { get; } = covers;

    public void Dispose() => Pixels.Dispose();
}

/// <summary>
/// A copy of what the keypad's panel should show. The device draws into it from any thread; the
/// sender takes from it whatever changed since the keypad last confirmed it.
///
/// The keypad draws slower than images can be sent, so nothing is queued per change. A key that
/// changes three times before the sender gets to it is sent once, with its newest content, and
/// several changed keys go out as one image over all of them (the approach of Julusian's
/// drawQueue.ts, MIT, Copyright (c) 2024 Julian Waller).
/// </summary>
public sealed class MxKeypadScreen : IDisposable
{
    private const long NeverShown = -1;

    private readonly Lock _gate = new();
    private readonly SKBitmap _panel;
    private readonly SKCanvas _canvas;
    private readonly SKPaint _replace = new() { BlendMode = SKBlendMode.Src };
    private readonly bool[] _staged = new bool[MxKeypadProtocol.KeyCount];
    private readonly long[] _wanted = new long[MxKeypadProtocol.KeyCount];
    private readonly long[] _shown = new long[MxKeypadProtocol.KeyCount];
    private bool _disposed;

    public MxKeypadScreen()
    {
        _panel = new SKBitmap(new SKImageInfo(MxKeypadProtocol.PanelSize, MxKeypadProtocol.PanelSize,
            SKColorType.Bgra8888, SKAlphaType.Opaque));
        _panel.Erase(SKColors.Black);
        _canvas = new SKCanvas(_panel);
        Array.Fill(_shown, NeverShown);
    }

    /// <summary>Raised after <see cref="Show"/> or <see cref="Invalidate"/> left something to send.</summary>
    public event Action Changed;

    /// <summary>The rectangle of a key on the panel.</summary>
    public static SKRectI KeyRect(int slot)
    {
        (int x, int y) = MxKeypadProtocol.KeyOrigin(slot);
        return SKRectI.Create(x, y, MxKeypadProtocol.KeySize, MxKeypadProtocol.KeySize);
    }

    /// <summary>True while a key waits to be sent.</summary>
    public bool HasChanges
    {
        get
        {
            lock (_gate)
            {
                for (int i = 0; i < _wanted.Length; i++)
                {
                    if (_wanted[i] != _shown[i])
                        return true;
                }

                return false;
            }
        }
    }

    /// <summary>
    /// Copies a region into the panel. The pixels are taken during the call, so the bitmap may
    /// be reused or freed right after it. Nothing is sent before <see cref="Show"/>.
    /// </summary>
    /// <param name="bitmap">Holds the pixels.</param>
    /// <param name="source">The part of the bitmap to take.</param>
    /// <param name="x">Left edge of the region on the panel.</param>
    /// <param name="y">Top edge of the region on the panel.</param>
    public void Write(SKBitmap bitmap, SKRectI source, int x, int y)
    {
        ArgumentNullException.ThrowIfNull(bitmap);

        SKRectI target = SKRectI.Create(x, y, source.Width, source.Height);
        lock (_gate)
        {
            if (_disposed || target.IsEmpty)
                return;

            _canvas.DrawBitmap(bitmap, source, target, SKSamplingOptions.Default, _replace);
            for (int slot = 0; slot < _staged.Length; slot++)
            {
                if (KeyRect(slot).IntersectsWith(target))
                    _staged[slot] = true;
            }
        }
    }

    /// <summary>Releases everything written since the last call for sending.</summary>
    public void Show()
    {
        bool changed = false;
        lock (_gate)
        {
            for (int slot = 0; slot < _staged.Length; slot++)
            {
                if (!_staged[slot])
                    continue;

                _staged[slot] = false;
                _wanted[slot]++;
                changed = true;
            }
        }

        if (changed)
            Changed?.Invoke();
    }

    /// <summary>
    /// Forgets what the keypad shows, so every key is sent again: after a connect, and when the
    /// keypad reports that its display only now became active.
    /// </summary>
    public void Invalidate()
    {
        lock (_gate)
            Array.Fill(_shown, NeverShown);

        Changed?.Invoke();
    }

    /// <summary>
    /// The next image to send, or null when the keypad is up to date. The caller owns it.
    /// </summary>
    /// <param name="combine">
    /// One image over all changed keys and everything between them. Otherwise the first
    /// changed key alone.
    /// </param>
    public MxKeypadImage Next(bool combine)
    {
        lock (_gate)
        {
            if (_disposed)
                return null;

            SKRectI region = SKRectI.Empty;
            for (int slot = 0; slot < _wanted.Length; slot++)
            {
                if (_wanted[slot] == _shown[slot])
                    continue;

                region = region.IsEmpty ? KeyRect(slot) : SKRectI.Union(region, KeyRect(slot));
                if (!combine)
                    break;
            }

            if (region.IsEmpty)
                return null;

            // Every key inside the region is drawn by the image, changed or not.
            Dictionary<int, long> covers = [];
            for (int slot = 0; slot < _wanted.Length; slot++)
            {
                if (KeyRect(slot).IntersectsWith(region))
                    covers[slot] = _wanted[slot];
            }

            SKBitmap pixels = new(new SKImageInfo(region.Width, region.Height, SKColorType.Bgra8888,
                SKAlphaType.Opaque));
            using (SKCanvas canvas = new(pixels))
            {
                canvas.DrawBitmap(_panel, region, SKRect.Create(region.Width, region.Height),
                    SKSamplingOptions.Default, _replace);
            }

            return new MxKeypadImage(region, pixels, covers);
        }
    }

    /// <summary>
    /// Records that the keypad took <paramref name="image"/>, or that it is not to be tried
    /// again. A key that changed since the image was made stays waiting.
    /// </summary>
    public void Confirm(MxKeypadImage image)
    {
        lock (_gate)
        {
            foreach ((int slot, long version) in image.Covers)
            {
                if (version > _shown[slot])
                    _shown[slot] = version;
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;

            _disposed = true;
            _canvas.Dispose();
            _panel.Dispose();
            _replace.Dispose();
        }
    }
}
