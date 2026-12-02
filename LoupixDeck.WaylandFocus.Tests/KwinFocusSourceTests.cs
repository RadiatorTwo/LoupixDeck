using LoupixDeck.WaylandFocus.Ipc;
using LoupixDeck.WaylandFocus.Sources;

namespace LoupixDeck.WaylandFocus.Tests;

/// <summary>
/// The KWin callback is a D-Bus method call. These tests lock the framing this library
/// speaks, and the mapping from that call onto a focus event. They do not need Plasma.
/// </summary>
public class KwinFocusSourceTests
{
    [Fact]
    public void MethodCall_RoundTripsThreeStrings()
    {
        byte[] body = DBusWriter.Body("org.kde.konsole", "loupedeckapp : grok — Konsole", "26974");
        byte[] frame = DBusMessage.EncodeCall(7, KwinFocusSource.BusName, "/org/loupixdeck/Focus",
            KwinFocusSource.BusName, "FocusChanged", "sss", body);

        Assert.Equal(frame.Length, DBusMessage.FrameLength(frame));
        DBusMessage message = DBusMessage.Decode(frame);

        Assert.Equal(DBusMessage.MethodCall, message.Type);
        Assert.Equal(7u, message.Serial);
        Assert.Equal("FocusChanged", message.Member);
        Assert.Equal("sss", message.Signature);
        Assert.Equal("/org/loupixdeck/Focus", message.Path);

        FocusInfo? focus = KwinFocusSource.ToFocus(message);
        Assert.NotNull(focus);
        Assert.Equal("org.kde.konsole", focus!.AppId);
        Assert.Equal("loupedeckapp : grok — Konsole", focus.Title);
        Assert.Equal(26974, focus.Pid);
    }

    [Fact]
    public void ToFocus_EmptyStrings_AreNoWindow()
    {
        byte[] body = DBusWriter.Body("", "", "0");
        byte[] frame = DBusMessage.EncodeCall(1, KwinFocusSource.BusName, "/org/loupixdeck/Focus",
            KwinFocusSource.BusName, "FocusChanged", "sss", body);

        Assert.Null(KwinFocusSource.ToFocus(DBusMessage.Decode(frame)));
    }

    [Fact]
    public void ToFocus_RejectsADifferentSignature()
    {
        byte[] frame = DBusMessage.EncodeCall(1, KwinFocusSource.BusName, "/org/loupixdeck/Focus",
            KwinFocusSource.BusName, "FocusChanged", "s", DBusWriter.Body("only-one"));

        Assert.Throws<InvalidOperationException>(() => KwinFocusSource.ToFocus(DBusMessage.Decode(frame)));
    }

    [Fact]
    public void MethodReturn_CarriesTheReplySerial()
    {
        byte[] frame = DBusMessage.EncodeReturn(3, ":1.42", 9);
        DBusMessage message = DBusMessage.Decode(frame);

        Assert.Equal(DBusMessage.MethodReturn, message.Type);
        Assert.Equal(":1.42", message.Destination);
        Assert.Equal(9u, message.ReplySerial);
        Assert.Empty(message.Body);
    }
}
