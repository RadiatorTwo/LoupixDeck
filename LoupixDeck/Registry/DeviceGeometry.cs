namespace LoupixDeck.Registry;

/// <summary>
/// Pixel geometry and hardware capabilities of one device model — the single source of
/// truth for every size the renderer, the layer editor and the framebuffer path need.
///
/// Before this record the touch-key tile was a literal 90 repeated across ~30 call sites
/// and the panel a literal 480x270 duplicated in three places. Both are per-device: the
/// Razer Stream Controller X draws its keys onto a 480x270 panel of its own. Sizes must therefore
/// come from here rather than from a constant, so the framebuffer is pixel-exact and no
/// scaling step is needed anywhere.
/// </summary>
public sealed record DeviceGeometry
{
    /// <summary>Edge length of one centre-grid touch key, in device pixels. Keys are square.</summary>
    public required int KeySize { get; init; }

    /// <summary>
    /// Columns of the centre key grid. On the registry entry rather than only on the device
    /// class, because services are built before the device object exists — the same reason
    /// the pixel sizes live here.
    /// </summary>
    public required int Columns { get; init; }

    /// <summary>Rows of the centre key grid.</summary>
    public required int Rows { get; init; }

    /// <summary>Addressable keys in the centre grid.</summary>
    public int GridSlots => Columns * Rows;

    /// <summary>
    /// Width of the unified panel the touch coordinates and the wallpaper live on.
    /// This is the whole surface including any side strips — on the Loupedeck CT it stays
    /// 480 even though the device draws it through four separate framebuffers
    /// (60 left + 360 centre + 60 right).
    /// </summary>
    public required int PanelWidth { get; init; }

    /// <summary>Height of the unified panel, in device pixels.</summary>
    public required int PanelHeight { get; init; }

    /// <summary>
    /// Width of one side display strip, or 0 when the device has none. The strips occupy
    /// the outer columns of the panel and are <see cref="PanelHeight"/> tall.
    /// </summary>
    public int StripWidth { get; init; }

    /// <summary>
    /// True when the centre grid is a set of physical keys rather than a touchscreen.
    /// Such a device reports key presses as BUTTON_PRESS frames; the device class
    /// translates them into synthetic touches so the whole consumer path is unchanged.
    /// </summary>
    public bool PhysicalKeys { get; init; }

    /// <summary>False on devices without a haptic motor — SET_VIBRATION is then not sent.</summary>
    public bool HasVibration { get; init; } = true;

    /// <summary>False on devices without addressable LED buttons — SET_COLOR is then not sent.</summary>
    public bool HasLedButtons { get; init; } = true;

    /// <summary>
    /// True for a deck that can be turned and shows the wallpaper on its whole screen, so pages have one
    /// for portrait and one for landscape.
    /// </summary>
    public bool HasOrientations { get; init; }

    /// <summary>Size of one full-panel BGRA frame, as used by the full-display animation path.</summary>
    public int FrameBytes => PanelWidth * PanelHeight * 4;

    /// <summary>
    /// Where this model's keys sit on its panel, as measured. Devices that tile their grid
    /// gaplessly from the corner leave this unset and get exactly that from
    /// <see cref="KeySize"/>; only a device whose keys are smaller than their pitch has to
    /// state its own. This is the factory default — the user's own measurement, when they
    /// have one, lives in <c>LoupedeckConfig.KeyCalibration</c>.
    /// </summary>
    public KeyGridCalibration DefaultKeyCalibration
    {
        get => field ?? KeyGridCalibration.Gapless(KeySize);
        init;
    }

    /// <summary>
    /// Geometry of the Loupedeck family as it was hard-coded before this record existed.
    /// Used as the fallback wherever no device is resolved yet, so those paths keep
    /// behaving exactly as they did.
    /// </summary>
    public static readonly DeviceGeometry Default = new()
    {
        KeySize = 90,
        PanelWidth = 480,
        PanelHeight = 270,
        StripWidth = 60,
        Columns = 4,
        Rows = 3
    };
}
