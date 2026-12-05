using System.Text;
using LoupixDeck.Utils;
using SkiaSharp;

namespace LoupixDeck.PluginSettings.Tests;

public sealed class PluginImageDecodeTests
{
    [Fact]
    public void AnSvgImageIsRenderedWithItsLongestEdgeAt512Pixels()
    {
        var svg = Encoding.UTF8.GetBytes(
            "<?xml version=\"1.0\"?>\n<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"32\" height=\"16\">" +
            "<rect width=\"32\" height=\"16\" fill=\"#3366ff\"/></svg>");

        using var bitmap = BitmapHelper.DecodeImage(svg);

        Assert.NotNull(bitmap);
        Assert.Equal(512, bitmap.Width);
        Assert.Equal(256, bitmap.Height);
        Assert.Equal(new SKColor(0x33, 0x66, 0xff), bitmap.GetPixel(256, 128));
    }

    [Fact]
    public void APngImageIsDecodedAsBefore()
    {
        using var source = new SKBitmap(4, 2);
        source.Erase(SKColors.Red);
        using var data = SKImage.FromBitmap(source).Encode(SKEncodedImageFormat.Png, 100);

        using var bitmap = BitmapHelper.DecodeImage(data.ToArray());

        Assert.NotNull(bitmap);
        Assert.Equal(4, bitmap.Width);
        Assert.Equal(2, bitmap.Height);
    }

    [Fact]
    public void BytesThatAreNoImageGiveNull()
    {
        Assert.Null(BitmapHelper.DecodeImage(Encoding.UTF8.GetBytes("<html>no svg here</html>")));
        Assert.Null(BitmapHelper.DecodeImage([]));
    }
}
