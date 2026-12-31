namespace LoupixDeck.LoupedeckDevice.MxKeypad;

/// <summary>One report from the keypad, as <see cref="MxKeypadProtocol.Parse"/> read it.</summary>
public abstract record MxKeypadMessage
{
    private MxKeypadMessage()
    {
    }

    /// <summary>Too short, not for us, or a report this driver does not know.</summary>
    public sealed record Unknown : MxKeypadMessage
    {
        public static readonly Unknown Instance = new();
    }

    /// <summary>The answer to one of our requests.</summary>
    /// <param name="FeatureIndex">The feature index of the request.</param>
    /// <param name="Function">The function of the request.</param>
    /// <param name="Parameters">Everything after the first four bytes.</param>
    public sealed record HidppReply(byte FeatureIndex, byte Function, byte[] Parameters) : MxKeypadMessage;

    /// <summary>The keypad refused one of our requests.</summary>
    /// <param name="FeatureIndex">The feature index of the refused request.</param>
    /// <param name="Function">The function of the refused request.</param>
    /// <param name="Code">The HID++ error code.</param>
    public sealed record HidppError(byte FeatureIndex, byte Function, byte Code) : MxKeypadMessage;

    /// <summary>The answer to one image packet.</summary>
    /// <param name="Packet">
    /// The number of the packet it answers. Only the low four bits are read: mx-keypad recorded
    /// 0xc1 for a single packet sent as 0xe1, keydeck 0xc2 and 0xc6 for later packets, so the
    /// upper bits do not simply repeat what was sent.
    /// </param>
    /// <param name="Status">0x00 when taken, 0xfb when the screen was busy.</param>
    /// <param name="Pictures">How many pictures this packet completed. 0 on a packet that is not the last.</param>
    public sealed record ImageAck(int Packet, byte Status, byte Pictures) : MxKeypadMessage
    {
        public bool IsOk => Status == MxKeypadProtocol.ImageStatusOk;
        public bool IsBusy => Status == MxKeypadProtocol.ImageStatusBusy;
    }

    /// <summary>All LCD keys that are held right now, as ids 1 to 9 in reading order.</summary>
    public sealed record LcdKeys(int[] Held) : MxKeypadMessage;

    /// <summary>All side buttons that are held right now, as control ids.</summary>
    public sealed record SideButtons(int[] Held) : MxKeypadMessage;

    /// <summary>The display changed its state; see <see cref="MxKeypadProtocol.DisplayStateActive"/>.</summary>
    public sealed record DisplayState(byte State) : MxKeypadMessage;
}
