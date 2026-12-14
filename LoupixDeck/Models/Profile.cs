using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Newtonsoft.Json;

namespace LoupixDeck.Models;

/// <summary>
/// A profile represents an application or usage scenario (e.g. "Desktop", "OBS", "Rider")
/// and groups one or more <see cref="Workspace"/>s (issue #132). Exactly one profile is
/// active on a device at a time; activating it opens its <see cref="HomeWorkspaceId">home
/// workspace</see> by default. Context rules that activate profiles automatically are added
/// in a later phase (#132) as additive, optional fields.
/// </summary>
public partial class Profile : ObservableObject
{
    public Profile()
    {
        // Assign via the generated setter so any future setter-driven wiring runs
        // (mirrors the Workspace/LoupedeckConfig collection-init gotcha).
        Workspaces = new();
    }

    /// <summary>Stable identity used by commands and context rules to target this profile.</summary>
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>User-assigned profile name (e.g. "OBS", "Rider").</summary>
    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    [ObservableProperty]
    public partial ObservableCollection<Workspace> Workspaces { get; set; }

    /// <summary>
    /// Id of the workspace opened when this profile is activated (the return target inside the
    /// profile). Falls back to the first workspace when it does not resolve.
    /// </summary>
    public Guid HomeWorkspaceId { get; set; }

    /// <summary>
    /// The profile's own round LED buttons (since config v12). Null until the controller builds the
    /// device defaults on the profile's first activation — a profile created in the settings UI
    /// starts out without them, and a profile imported from another device model may not match the
    /// attached device's button set.
    /// </summary>
    public SimpleButton[] SimpleButtons { get; set; }

    /// <summary>
    /// Relative priority used to break ties when several profiles' context rules match the same
    /// foreground window. Higher wins. Default 0. (Consumed by the rule engine in a later phase.)
    /// </summary>
    public int Priority { get; set; }

    /// <summary>
    /// When true, either empty fn key toggles the secondary layer until it is pressed again.
    /// When false, the layer is on only while an fn key is held. Omitted when false, so a
    /// profile saved before this existed is unchanged.
    /// </summary>
    [ObservableProperty]
    public partial bool FnLatch { get; set; }

    public bool ShouldSerializeFnLatch() => FnLatch;

    /// <summary>Violet, the colour the stock Loupedeck software uses for the fn layer.</summary>
    public static readonly Color DefaultFnLedColor = Color.FromRgb(0x8A, 0x2B, 0xE2);

    /// <summary>
    /// While the fn layer is on, LED buttons with an fn binding light in this colour and the
    /// others go dark (#779). Omitted while it is the default, so an older profile is unchanged.
    /// </summary>
    [ObservableProperty]
    public partial Color FnLedColor { get; set; } = DefaultFnLedColor;

    public bool ShouldSerializeFnLedColor() => FnLedColor != DefaultFnLedColor;

    /// <summary>
    /// When true, an LED button without an fn binding does nothing while the fn layer is on,
    /// matching its dark LED (#779). When false it runs its normal command. Omitted when false,
    /// so a profile saved before this existed is unchanged.
    /// </summary>
    [ObservableProperty]
    public partial bool FnSkipUnbound { get; set; }

    public bool ShouldSerializeFnSkipUnbound() => FnSkipUnbound;

    /// <summary>
    /// When true, pressing both empty fn keys together locks the fn layer on and blocks the
    /// swipes on the CT wheel, until both are pressed together again (#782). Omitted when
    /// false, so a profile saved before this existed is unchanged.
    /// </summary>
    [ObservableProperty]
    public partial bool FnChordLock { get; set; }

    public bool ShouldSerializeFnChordLock() => FnChordLock;

    /// <summary>The home workspace resolved from <see cref="HomeWorkspaceId"/>, or the first
    /// workspace when the id does not resolve. Null only when the profile has no workspaces.</summary>
    [JsonIgnore]
    public Workspace HomeWorkspace =>
        Workspaces?.FirstOrDefault(w => w.Id == HomeWorkspaceId)
        ?? Workspaces?.FirstOrDefault();
}
