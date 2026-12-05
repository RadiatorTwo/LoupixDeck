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
    // shortcut: a latched fn key lights white, and the side strip keeps drawing the normal
    // command. Add on/off colours and a shifted strip when those need to follow the layer.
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
        if (e.PropertyName == nameof(Profile.FnLatch))
            SyncFnStyle();
    }

    private void SyncFnStyle()
    {
        bool paint;
        lock (_fnGate)
        {
            bool was = _fn.Active;
            _fn.Style = config.ActiveProfile?.FnLatch == true ? FnStyle.Latch : FnStyle.Hold;
            paint = was && !_fn.Active;
        }

        if (paint)
            PaintFnKeys();
        RefreshFnPresentation();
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
            PaintFnKeys();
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
        lock (_fnGate)
        {
            _fn.Style = config.ActiveProfile?.FnLatch == true ? FnStyle.Latch : FnStyle.Hold;
            bool was = _fn.Active;
            consumed = _fn.OnKey(down, hasCommand);
            paint = was != _fn.Active;
        }

        if (paint)
        {
            PaintFnKeys();
            RefreshFnPresentation();
        }

        return consumed;
    }

    private bool FnSelects(CommandBinding alternate)
    {
        lock (_fnGate)
            return FnLayer.PreferAlternate(_fn.Active, !CommandBinding.IsNullOrEmpty(alternate));
    }

    private CommandBinding Shifted(CommandBinding primary, CommandBinding alternate) =>
        FnSelects(alternate) ? alternate : primary;

    private static bool IsFnKey(SimpleButton button) =>
        button != null && button.Id is Constants.ButtonType.CT_FN_L or Constants.ButtonType.CT_FN_R;

    private static bool IsFnModifier(SimpleButton button) =>
        IsFnKey(button) && CommandBinding.IsNullOrEmpty(button.Command);

    /// <summary>The colour to send. White stands in for the shift while an empty fn key is the modifier.</summary>
    private Avalonia.Media.Color ShownLed(SimpleButton button)
    {
        if (_isDeviceOff)
            return LedColourWhileOff(button);

        bool active;
        lock (_fnGate)
            active = _fn.Active;
        return active && IsFnModifier(button) ? Avalonia.Media.Colors.White : button.ButtonColor;
    }

    private void PaintFnKeys() => _ = PaintFnKeysAsync();

    private async Task PaintFnKeysAsync()
    {
        try
        {
            if (config.SimpleButtons == null || deviceService.Device == null) return;
            foreach (SimpleButton button in config.SimpleButtons)
            {
                if (!IsFnKey(button)) continue;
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
