using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia.Threading;
using LoupixDeck.Localization;
using LoupixDeck.LoupedeckDevice;
using LoupixDeck.Models;
using LoupixDeck.Services.Commands;
using LoupixDeck.Utils;
using Microsoft.Extensions.DependencyInjection;

namespace LoupixDeck.Controllers;

public partial class LoupedeckLiveSController
{
    // shortcut: the side strip keeps drawing the normal command. Add a shifted strip when it
    // needs to follow the layer.
    // shortcut: a free-draw side strip's own segment commands are not shifted.

    private readonly FnLayer _fn = new();
    private readonly object _fnGate = new();
    private Profile _fnProfile;

    /// <summary>Follows the active profile so the fn key editor's Hold/Latch choice takes effect at once.</summary>
    private void WatchFnProfile()
    {
        Profile profile = config.ActiveProfile;
        if (!ReferenceEquals(_fnProfile, profile))
        {
            if (_fnProfile != null)
                _fnProfile.PropertyChanged -= OnFnProfileChanged;
            _fnProfile = profile;
            if (_fnProfile != null)
                _fnProfile.PropertyChanged += OnFnProfileChanged;
        }

        SyncFnStyle();
    }

    private void OnFnProfileChanged(object sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(Profile.FnLatch) or nameof(Profile.FnChordLock))
            SyncFnStyle();
        else if (e.PropertyName == nameof(Profile.FnLedColor) && FnActive())
            PaintFnCues();
    }

    private void SyncFnStyle()
    {
        bool paint;
        lock (_fnGate)
        {
            bool was = _fn.Active;
            bool wasLocked = _fn.Locked;
            ApplyFnProfile();
            paint = (was && !_fn.Active) || (wasLocked && !_fn.Locked);
        }

        if (paint)
            PaintFnCues();
        RefreshFnPresentation();
    }

    /// <summary>Copies the active profile's fn options into the layer. Call under <see cref="_fnGate"/>.</summary>
    private void ApplyFnProfile()
    {
        _fn.Style = config.ActiveProfile?.FnLatch == true ? FnStyle.Latch : FnStyle.Hold;
        _fn.ChordLock = config.ActiveProfile?.FnChordLock == true;
    }

    /// <summary>True while both fn keys locked the layer (#782). Wheel swipes do nothing then.</summary>
    private bool FnLocked()
    {
        lock (_fnGate)
            return _fn.Locked;
    }

    /// <summary>Workspace changed. The key-up that follows must not leave the shift stuck on.</summary>
    private void ReleaseFnLayer()
    {
        bool was;
        lock (_fnGate)
        {
            was = _fn.Active;
            _fn.Release();
        }

        WatchFnProfile();
        if (was)
            PaintFnCues();
        RefreshFnPresentation();
    }

    /// <summary>
    /// An fn key event. Returns true when the key is the modifier, so the press handler
    /// must not also run its command. A key that already has a command is left alone.
    /// </summary>
    private bool TryConsumeFn(Constants.ButtonType id, bool down)
    {
        if (id is not (Constants.ButtonType.CT_FN_L or Constants.ButtonType.CT_FN_R))
            return false;

        SimpleButton button = config.SimpleButtons?.FirstOrDefault(b => b != null && b.Id == id);
        // A release still counts while the device is off, or a hold from before it slept stays on.
        if (down && _isDeviceOff && button?.EnableWhenOff != true)
            return false;

        bool hasCommand = button != null && !CommandBinding.IsNullOrEmpty(button.Command);
        bool paint;
        bool consumed;
        FnKey key = id == Constants.ButtonType.CT_FN_L ? FnKey.Left : FnKey.Right;
        lock (_fnGate)
        {
            ApplyFnProfile();
            bool was = _fn.Active;
            bool wasLocked = _fn.Locked;
            consumed = _fn.OnKey(key, down, hasCommand);
            // A lock taken while the layer is already on changes only the fn key colours.
            paint = was != _fn.Active || wasLocked != _fn.Locked;
        }

        if (paint)
        {
            PaintFnCues();
            RefreshFnPresentation();
        }

        return consumed;
    }

    private bool FnSelects(CommandBinding alternate)
    {
        lock (_fnGate)
            return FnLayer.PreferAlternate(_fn.Active, !CommandBinding.IsNullOrEmpty(alternate));
    }

    /// <summary>
    /// True when the profile lets fn silence LED buttons without an fn binding and this press
    /// would otherwise fall back to the normal command (#779). The fn keys are never silenced.
    /// </summary>
    private bool FnSkips(SimpleButton button)
    {
        if (config.ActiveProfile?.FnSkipUnbound != true || IsFnKey(button) || HasFnPress(button))
            return false;
        return FnActive();
    }

    private CommandBinding Shifted(CommandBinding primary, CommandBinding alternate) =>
        FnSelects(alternate) ? alternate : primary;

    private static bool IsFnKey(SimpleButton button) =>
        button != null && button.Id is Constants.ButtonType.CT_FN_L or Constants.ButtonType.CT_FN_R;

    private static bool IsFnModifier(SimpleButton button) =>
        IsFnKey(button) && CommandBinding.IsNullOrEmpty(button.Command);

    /// <summary>True when the button's next press runs an fn command while the layer is on.</summary>
    private static bool HasFnPress(SimpleButton button) =>
        !CommandBinding.IsNullOrEmpty(button.ActiveState?.FnCommand);

    /// <summary>
    /// The colour to send. While the layer is on, white marks an empty fn key that is the
    /// modifier, a button with an fn binding shows the profile's fn colour and any other button
    /// goes dark (#779). An fn key with its own command keeps its colour.
    /// </summary>
    private Avalonia.Media.Color ShownLed(SimpleButton button) =>
        _isDeviceOff ? LedColourWhileOff(button) : FnLed(button);

    /// <summary>The colour while the device is on. Also used by the restore path, which runs
    /// before the device counts as on again.</summary>
    private Avalonia.Media.Color FnLed(SimpleButton button)
    {
        bool active;
        bool locked;
        lock (_fnGate)
        {
            active = _fn.Active;
            locked = _fn.Locked;
        }
        if (!active)
            return button.ButtonColor;
        if (IsFnKey(button))
        {
            if (!IsFnModifier(button)) return button.ButtonColor;
            // Red marks the lock, as on the stock Loupedeck CT (#782).
            return locked ? Avalonia.Media.Colors.Red : Avalonia.Media.Colors.White;
        }
        return HasFnPress(button)
            ? config.ActiveProfile?.FnLedColor ?? Profile.DefaultFnLedColor
            : Avalonia.Media.Colors.Black;
    }

    /// <summary>
    /// Repaints what the layer changes on the hardware: every LED button, and the wheel for its
    /// fn ring. RedrawWheel does nothing on a device without a wheel.
    /// </summary>
    private void PaintFnCues()
    {
        _ = PaintFnLedsAsync();
        _ = RedrawWheel();
    }

    /// <summary>True while the layer is on and anything on the wheel has an fn binding (#779).</summary>
    private bool ShowsFnRing(RotaryButton wheel) => FnActive() && FnPresentation.RotaryHasBinding(wheel);

    /// <summary>The ring takes the same colour as the fn-bound LED buttons.</summary>
    private SkiaSharp.SKColor FnRingColor()
    {
        Avalonia.Media.Color color = config.ActiveProfile?.FnLedColor ?? Profile.DefaultFnLedColor;
        return new SkiaSharp.SKColor(color.R, color.G, color.B, color.A);
    }

    // One repaint at a time: a quick tap starts a second one before the first is done, and the
    // last to finish must be the one that read the final layer state.
    private readonly SemaphoreSlim _fnPaintGate = new(1, 1);

    private async Task PaintFnLedsAsync()
    {
        await _fnPaintGate.WaitAsync();
        try
        {
            if (config.SimpleButtons == null || deviceService.Device == null) return;
            foreach (SimpleButton button in config.SimpleButtons)
            {
                if (button == null) continue;
                SimpleButton painted = button;
                await TryDeviceIo($"setting the colour of button {painted.Id}", () =>
                {
                    var device = deviceService.Device;
                    return device == null
                        ? Task.CompletedTask
                        : device.SetButtonColor(painted.Id, ShownLed(painted));
                });
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Fn] LED update failed: {ex.Message}");
        }
        finally
        {
            _fnPaintGate.Release();
        }
    }

    private void RefreshFnPresentation()
    {
        if (Dispatcher.UIThread.CheckAccess())
            ApplyFnPresentation(FnActive());
        else
            Dispatcher.UIThread.Post(() => ApplyFnPresentation(FnActive()));
    }

    private bool FnActive()
    {
        lock (_fnGate)
            return _fn.Active;
    }

    /// <summary>Main-window cues for the shift. The CT layout reads them; nothing here is saved.</summary>
    private void ApplyFnPresentation(bool active)
    {
        if (deviceInfo?.DeviceType != typeof(LoupedeckDevice.Device.LoupedeckCtDevice))
            return;

        if (config.SimpleButtons != null)
        {
            foreach (SimpleButton button in config.SimpleButtons)
            {
                if (button == null) continue;
                ApplyMark(button, active, FnPresentation.HasStateBinding(button.States),
                    FnPresentation.ActiveFace(button.ActiveState?.FnCommand, CommandLabel), IsFnModifier(button));
            }
        }

        if (config.TouchButtonPages != null)
        {
            foreach (TouchButtonPage page in config.TouchButtonPages)
            {
                if (page == null) continue;
                if (page.TouchButtons != null)
                {
                    foreach (TouchButton button in page.TouchButtons)
                    {
                        if (button == null) continue;
                        ApplyMark(button, active, FnPresentation.HasStateBinding(button.States),
                            FnPresentation.ActiveFace(button.ActiveState?.FnCommand, CommandLabel), false);
                    }
                }

                if (page.WheelModes == null) continue;
                foreach (RotaryButton wheel in page.WheelModes)
                {
                    if (wheel == null) continue;
                    ApplyMark(wheel, active, FnPresentation.RotaryHasBinding(wheel),
                        FnPresentation.RotaryFace(wheel, CommandLabel), false);
                }
            }
        }

        // The CT wheel's own pages, when the workspace has them (#744).
        foreach (RotaryButton wheel in config.ActiveWorkspace?.WheelPages?.WheelModes ?? [])
        {
            if (wheel == null) continue;
            ApplyMark(wheel, active, FnPresentation.RotaryHasBinding(wheel),
                FnPresentation.RotaryFace(wheel, CommandLabel), false);
        }

        MarkRotaries(config.LeftRotaryButtonPages, active);
        MarkRotaries(config.RightRotaryButtonPages, active);
        MarkRotaries(config.RotaryButtonPages, active);
    }

    private void MarkRotaries(ObservableCollection<RotaryButtonPage> pages, bool active)
    {
        if (pages == null) return;
        foreach (RotaryButtonPage page in pages)
        {
            if (page?.RotaryButtons == null) continue;
            foreach (RotaryButton button in page.RotaryButtons)
            {
                if (button == null) continue;
                ApplyMark(button, active, FnPresentation.RotaryHasBinding(button),
                    FnPresentation.RotaryFace(button, CommandLabel), false);
            }
        }
    }

    /// <summary>
    /// The translated display name of a command, as the editor's chips show it. Null for a command
    /// that is not registered (a missing plugin, free shell text), so the caller falls back to the id.
    /// </summary>
    private string CommandLabel(string commandName)
    {
        Commands.Base.CommandInfo info = serviceProvider.GetService<ICommandRegistry>()?.Get(commandName)?.Info;
        if (string.IsNullOrWhiteSpace(info?.DisplayName)) return null;
        return LocalizationManager.Instance.TrText(info.DisplayName, info.OwnerPluginId);
    }

    private static void ApplyMark(LoupedeckButton button, bool active, bool has, string face, bool engage)
    {
        button.HasFnBinding = has;
        button.FnEngaged = active && engage;
        button.ShowFnFace = active && face != null;
        button.FnFaceText = face;
    }
}
