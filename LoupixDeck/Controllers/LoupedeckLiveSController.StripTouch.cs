using LoupixDeck.LoupedeckDevice;
using LoupixDeck.Models;
using LoupixDeck.PluginSdk;

namespace LoupixDeck.Controllers;

/// <summary>
/// Lets a plugin follow a finger along a side strip (issue #844): the frames of a touch that began
/// on a strip go to the exclusive provider owning the strips, or to the strip session when it
/// implements <see cref="ISideStripTouchHandler"/>. <see cref="StripTouchRouter"/> keeps the touches;
/// this part says who owns a strip and hooks the router into the input and detach paths.
/// </summary>
public partial class LoupedeckLiveSController
{
    private StripTouchRouter _stripTouchRouter;

    private StripTouchRouter StripTouches =>
        LazyInitializer.EnsureInitialized(ref _stripTouchRouter,
            () => new StripTouchRouter(StripTouchReceiver, IsLiveStripTouchReceiver, StripLocalPoint));

    /// <summary>What takes the touches of a strip right now, or null when the host keeps them: the
    /// exclusive provider owning the side displays, else the strip session of a plugin-override page
    /// or an open folder when it follows touches. Nothing while the strips are dark or taken over.</summary>
    private object StripTouchReceiver(StripSide side)
    {
        if (_isDeviceOff || _screensaverActive || _fullDisplayActive) return null;
        if (deviceService.Device?.HasSideStrips != true) return null;

        if (exclusiveMode.Owns(ExclusiveControlScope.SideDisplays))
            return exclusiveMode.Current;

        RotarySide rotarySide = side == StripSide.Right ? RotarySide.Right : RotarySide.Left;
        return IsPluginStripActive(rotarySide, out ISideStripSession session) && session is ISideStripTouchHandler
            ? session
            : null;
    }

    /// <summary>True while a receiver may still be told that it lost a touch. A released provider had
    /// its OnExit, and a session is cancelled before it is disposed (<see cref="DetachStripAt"/>).</summary>
    private bool IsLiveStripTouchReceiver(object receiver) =>
        ReferenceEquals(receiver, exclusiveMode.Current) ||
        ReferenceEquals(receiver, _stripSession[0]) ||
        ReferenceEquals(receiver, _stripSession[1]);

    /// <summary>A panel position in the strip's own space, clamped to the strip.</summary>
    private (int X, int Y) StripLocalPoint(StripSide side, int x, int y)
    {
        int slot = side == StripSide.Right
            ? LoupedeckDevice.Device.RazerStreamControllerDevice.RightSideIndex
            : LoupedeckDevice.Device.RazerStreamControllerDevice.LeftSideIndex;
        SkiaSharp.SKRectI? rect = deviceService.Device?.GetSideStripRect(slot);
        int left = rect?.Left ?? 0;
        int top = rect?.Top ?? 0;

        return (Math.Clamp(x - left, 0, StripWidth - 1), Math.Clamp(y - top, 0, StripHeight - 1));
    }

    /// <summary>Offers a start or move frame to the plugin following the strip. True when the frame
    /// belongs to a touch a plugin claimed, so nothing else may act on it.</summary>
    private bool OfferStripTouch(TouchEventArgs e)
    {
        TouchInfo touch = e.ChangedTouch;
        if (touch == null) return false;

        int slot = touch.Target.Key;
        StripSide? side = !IsSideStripSlot(slot)
            ? null
            : slot == LoupedeckDevice.Device.RazerStreamControllerDevice.RightSideIndex
                ? StripSide.Right
                : StripSide.Left;

        return StripTouches.OnFrame(touch.Id, e.Began, side, touch.X, touch.Y);
    }

    /// <summary>Ends the strip touch of a lifted finger. True when a plugin had claimed it, so the
    /// release is neither a tap nor the end of a swipe for the host.</summary>
    private bool EndStripTouch(TouchInfo touch)
    {
        if (touch == null) return false;
        if (!StripTouches.OnEnd(touch.Id, touch.X, touch.Y)) return false;

        // The touch may have been tracked as a possible tap before the plugin claimed it.
        foreach (StripTapState tap in _tapTrack)
        {
            if (tap.Active && tap.TouchId == touch.Id)
                tap.Active = false;
        }

        return true;
    }

    /// <summary>True while a touch a plugin claimed is down on the side's strip.</summary>
    private bool IsStripTouchClaimed(RotarySide side) =>
        side != RotarySide.Both &&
        StripTouches.IsClaimed(side == RotarySide.Right ? StripSide.Right : StripSide.Left);
}