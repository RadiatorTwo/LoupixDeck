using System.Net;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using LoupixDeck.Services.RemoteDeck;

namespace LoupixDeck.RemoteDeck.Tests;

public sealed class ProtocolTests
{
    private static bool Parse(string json, out RemoteDeckMessage message) =>
        RemoteDeckProtocol.TryParse(Encoding.UTF8.GetBytes(json), out message);

    [Fact]
    public void PairMessageIsParsed()
    {
        Assert.True(Parse("""
            {"type":"pair","protocol":{"major":1,"minor":3},"capabilities":["x"],"code":"abc","future":[1],
             "client":{"name":"Phone","kind":"android","version":"0.1.0"}}
            """, out RemoteDeckMessage message));

        Assert.Equal("pair", message.Type);
        Assert.Equal(1, message.Protocol.Major);
        Assert.Equal(3, message.Protocol.Minor);
        Assert.Equal("abc", message.Code);
        Assert.Equal("Phone", message.Client.Name);
        Assert.Equal("android", message.Client.Kind);
    }

    [Fact]
    public void UnknownTypeIsNotAnError()
    {
        Assert.True(Parse("""{"type":"from-the-future","a":1}""", out RemoteDeckMessage message));
        Assert.Equal("from-the-future", message.Type);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("""{"type":5}""")]
    [InlineData("""{"type":"pair","client":7}""")]
    [InlineData("""{"type":"pair",""")]
    [InlineData("")]
    public void InvalidMessagesAreRefused(string json) => Assert.False(Parse(json, out _));

    [Fact]
    public void AbsentFieldsAreNotWritten()
    {
        string json = Encoding.UTF8.GetString(RemoteDeckProtocol.Write(new RemoteDeckMessage { Type = "ping", N = 17 }));
        Assert.Equal("""{"type":"ping","n":17}""", json);
    }

    [Fact]
    public void KeyMessagesFollowTheSpecification()
    {
        string layout = Encoding.UTF8.GetString(RemoteDeckProtocol.Write(new RemoteDeckMessage
        {
            Type = "layout", Columns = 4, Rows = 3, Dials = 0, KeySize = 180
        }));
        Assert.Equal("""{"type":"layout","columns":4,"rows":3,"dials":0,"keySize":180}""", layout);

        string id = RemoteDeckProtocol.ImageId(0x01b2c3d4e5f60718);
        string keys = Encoding.UTF8.GetString(RemoteDeckProtocol.Write(new RemoteDeckMessage
        {
            Type = "keys", N = 5, Keys = [new KeyImageRef(0, id)]
        }));
        Assert.Equal("""{"type":"keys","n":5,"keys":[{"index":0,"image":"01b2c3d4e5f60718"}]}""", keys);

        Assert.Equal([1, 0x01, 0xb2, 0xc3, 0xd4, 0xe5, 0xf6, 0x07, 0x18, 42], RemoteDeckProtocol.WriteImage(0x01b2c3d4e5f60718, [42]));

        Assert.True(Parse("""{"type":"key","index":3,"down":true}""", out RemoteDeckMessage key));
        Assert.Equal((3, true), (key.Index, key.Down));
        Assert.False(Parse("""{"type":"key","index":"3","down":true}""", out _));
    }

    [Fact]
    public void BrightnessAndVibrationFollowTheSpecification()
    {
        Assert.Equal("""{"type":"brightness","level":0.8}""", Encoding.UTF8.GetString(RemoteDeckProtocol.Write(
            new RemoteDeckMessage { Type = RemoteDeckMessageTypes.Brightness, Level = 0.8 })));
        Assert.Equal("""{"type":"vibrate","steps":[{"ms":20,"strength":1},{"ms":80,"strength":0}]}""",
            Encoding.UTF8.GetString(RemoteDeckProtocol.Write(new RemoteDeckMessage
            {
                Type = RemoteDeckMessageTypes.Vibrate, Steps = [new VibrationStep(20, 1), new VibrationStep(80, 0)]
            })));
        Assert.Equal("""{"type":"vibrate","steps":[]}""", Encoding.UTF8.GetString(RemoteDeckProtocol.Write(
            new RemoteDeckMessage { Type = RemoteDeckMessageTypes.Vibrate, Steps = [] })));
    }

    [Fact]
    public void DialMessagesFollowTheSpecification()
    {
        Assert.Equal(
            """{"type":"dials","values":[{"index":0,"label":"Volume","value":0.42,"text":"42%"},{"index":1,"label":""}]}""",
            Encoding.UTF8.GetString(RemoteDeckProtocol.Write(new RemoteDeckMessage
            {
                Type = RemoteDeckMessageTypes.Dials,
                Values = [new DialValue(0, "Volume", 0.42, "42%"), new DialValue(1, "", null, null)]
            })));

        Assert.True(Parse("""{"type":"dial","index":0,"turn":-3}""", out RemoteDeckMessage turn));
        Assert.Equal((RemoteDeckMessageTypes.Dial, 0, -3, (bool?)null), (turn.Type, turn.Index, turn.Turn, turn.Down));
        Assert.True(Parse("""{"type":"dial","index":0,"down":true}""", out RemoteDeckMessage press));
        Assert.Equal((0, (int?)null, true), (press.Index, press.Turn, press.Down));
        Assert.False(Parse("""{"type":"dial","index":0,"turn":1.5}""", out _));
    }

    private static string Written(RemoteDeckMessage message) => Encoding.UTF8.GetString(RemoteDeckProtocol.Write(message));

    [Fact]
    public void LayerMessagesFollowTheSpecification()
    {
        Assert.Equal(4, RemoteDeckProtocol.Minor);
        Assert.Equal("layers", RemoteDeckProtocol.LayersCapability);
        Assert.Equal("{\"type\":\"keys\",\"n\":2,\"keys\":[],\"slide\":-1}",
            Written(new RemoteDeckMessage { Type = RemoteDeckMessageTypes.Keys, N = 2, Keys = [], Slide = -1 }));
        Assert.Equal("{\"type\":\"wallpaper\",\"portrait\":\"01b2c3d4e5f60718\"}",
            Written(new RemoteDeckMessage { Type = RemoteDeckMessageTypes.Wallpaper, Portrait = RemoteDeckProtocol.ImageId(0x01b2c3d4e5f60718) }));
        Assert.Equal("{\"type\":\"clear\",\"layer\":\"cover\"}",
            Written(new RemoteDeckMessage { Type = RemoteDeckMessageTypes.Clear, Layer = RemoteDeckProtocol.LayerName(FrameLayer.Cover) }));
        Assert.Equal("{\"type\":\"pages\",\"count\":4,\"current\":1}",
            Written(new RemoteDeckMessage { Type = RemoteDeckMessageTypes.Pages, Count = 4, Current = 1 }));

        Assert.True(Parse("{\"type\":\"screen\",\"width\":1080,\"height\":2400}", out RemoteDeckMessage screen));
        Assert.Equal((RemoteDeckMessageTypes.Screen, 1080, 2400), (screen.Type, screen.Width, screen.Height));
        Assert.True(Parse("{\"type\":\"need\",\"images\":[\"0f1e2d3c4b5a6978\"]}", out RemoteDeckMessage need));
        Assert.Equal(["0f1e2d3c4b5a6978"], need.Images);

        Assert.Equal([2, 0x01, 0xb2, 0xc3, 0xd4, 0xe5, 0xf6, 0x07, 0x18, 0, 0, 0, 4, 0, 0, 0, 1, 11, 12],
            RemoteDeckProtocol.WriteWallpaper(0x01b2c3d4e5f60718, [10, 11, 12, 13], 1, 2));
        Assert.Equal([3, 1, 0, 0, 0, 0, 0, 0, 1, 2, 42], RemoteDeckProtocol.WriteFrame(FrameLayer.Cover, 258, [42]));
    }

    [Fact]
    public void CertificateIsKept()
    {
        using TempDir dir = new();
        using X509Certificate2 first = RemoteDeckCertificate.LoadOrCreate(dir.File("cert.pfx"));
        using X509Certificate2 second = RemoteDeckCertificate.LoadOrCreate(dir.File("cert.pfx"));

        Assert.True(second.HasPrivateKey);
        Assert.Equal(43, RemoteDeckCertificate.Fingerprint(first).Length);
        Assert.Equal(RemoteDeckCertificate.Fingerprint(first), RemoteDeckCertificate.Fingerprint(second));
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(dir.File("cert.pfx")));
    }

    [Fact]
    public void DamagedCertificateIsReplacedAndKept()
    {
        using TempDir dir = new();
        File.WriteAllText(dir.File("cert.pfx"), "not a certificate");

        using X509Certificate2 certificate = RemoteDeckCertificate.LoadOrCreate(dir.File("cert.pfx"));

        Assert.True(certificate.HasPrivateKey);
        Assert.Equal("not a certificate", File.ReadAllText(dir.File("cert.pfx.bad")));
    }

    [Fact]
    public void PairingLinkEscapesItsValues()
    {
        string link = PairingLink.Build(new PairingLinkData("host1", "Büro & Co #1",
            ["192.168.1.5", "10.0.0.2"], 47815, "finger_print-x", "code-1"));

        // The same link is parsed by PairingLinkTest in the LoupixPad repository.
        Assert.Equal("https://192.168.1.5:47815/pair#v=1&h=host1&n=B%C3%BCro%20%26%20Co%20%231" +
                     "&a=192.168.1.5,10.0.0.2&f=finger_print-x&c=code-1", link);
    }

    [Fact]
    public void AddressesWithGatewayComeFirst()
    {
        IReadOnlyList<string> ordered = LanAddresses.Order(
        [
            (IPAddress.Parse("192.168.142.1"), false),
            (IPAddress.Loopback, false),
            (IPAddress.Parse("169.254.2.119"), true),
            (IPAddress.Parse("192.168.1.179"), true),
            (IPAddress.Parse("fe80::1"), true)
        ]);

        Assert.Equal(["192.168.1.179", "192.168.142.1"], ordered);
    }
}
