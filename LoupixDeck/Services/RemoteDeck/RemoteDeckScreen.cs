using System.IO.Hashing;
using System.Runtime.InteropServices;
using LoupixDeck.Utils;
using SkiaSharp;

namespace LoupixDeck.Services.RemoteDeck;

/// <summary>The content of one key. Equal ids mean equal pixels.</summary>
public sealed class KeyImage(ulong id, byte[] pixels, SKImageInfo info)
{
    private const float Quality = 90;

    private readonly Lock _gate = new();
    private byte[] _pixels = pixels;
    private byte[] _encoded;

    public ulong Id => id;

    /// <summary>The image as WebP; null when it cannot be encoded. Encoded once, on first use.</summary>
    public byte[] Encode()
    {
        lock (_gate)
        {
            if (_pixels == null)
                return _encoded;

            GCHandle pinned = GCHandle.Alloc(_pixels, GCHandleType.Pinned);
            try
            {
                using SKPixmap pixmap = new(info, pinned.AddrOfPinnedObject());
                using SKData encoded = pixmap.Encode(new SKWebpEncoderOptions(SKWebpEncoderCompression.Lossy, Quality));
                _encoded = encoded?.ToArray();
            }
            finally
            {
                pinned.Free();
            }

            _pixels = null;
            return _encoded;
        }
    }
}

/// <summary>
/// What a remote deck shows. Written keys wait until <see cref="Show"/>, like framebuffer writes on a
/// USB deck wait for the refresh.
/// </summary>
public sealed class RemoteDeckScreen(int keys, int keySize)
{
    private readonly Lock _gate = new();
    private readonly KeyImage[] _written = new KeyImage[keys];
    private readonly KeyImage[] _shown = new KeyImage[keys];

    /// <summary>The shown image per key; null for a key that was never drawn.</summary>
    public KeyImage[] Shown
    {
        get
        {
            lock (_gate)
                return [.. _shown];
        }
    }

    /// <summary>Takes a key's pixels from <paramref name="bitmap"/>, starting at the given corner.</summary>
    public void Write(int index, SKBitmap bitmap, int left, int top)
    {
        SKImageInfo info = new(keySize, keySize, bitmap.ColorType, bitmap.AlphaType);
        int rowBytes = info.RowBytes;
        byte[] pixels = new byte[rowBytes * keySize];
        ulong id;
        lock (SkiaRenderGate.Sync)
        {
            ReadOnlySpan<byte> source = bitmap.GetPixelSpan();
            int offset = (top * bitmap.RowBytes) + (left * info.BytesPerPixel);
            for (int row = 0; row < keySize; row++)
                source.Slice(offset + (row * bitmap.RowBytes), rowBytes).CopyTo(pixels.AsSpan(row * rowBytes));
        }

        id = XxHash3.HashToUInt64(pixels, ((long)info.ColorType << 8) | (long)info.AlphaType);
        lock (_gate)
        {
            // The old one may be encoded already.
            if (_written[index]?.Id != id)
                _written[index] = new KeyImage(id, pixels, info);
        }
    }

    /// <summary>Shows everything written so far.</summary>
    public void Show()
    {
        lock (_gate)
            _written.CopyTo(_shown, 0);
    }
}
