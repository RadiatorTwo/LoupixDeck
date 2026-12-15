using System.ComponentModel;
using LoupixDeck.Models;
using LoupixDeck.PluginSdk;
using LoupixDeck.Services.RemoteDeck;

namespace LoupixDeck.Controllers;

/// <summary>
/// Labels and values of the dials for a device that shows them by itself
/// (<see cref="LoupedeckDevice.Device.LoupedeckDevice.ShowsDialValues"/>). Values come from plugins, which
/// may take their time, so they are read in the background.
/// </summary>
public partial class LoupedeckLiveSController
{
    private readonly Lock _shownDialsGate = new();

    // The dials whose edits reach the device; rewired whenever other dials are shown.
    private readonly HashSet<RotaryButton> _shownDials = [];
    private bool _dialValuesStopped;

    private LatestOnly DialValueUpdates => field ?? Interlocked.CompareExchange(ref field, new LatestOnly(SendDialValues), null) ?? field;

    /// <summary>Brings the dials on the device up to date. Returns at once; does nothing on a device that
    /// does not show them by itself.</summary>
    private void RefreshDialValues()
    {
        if (deviceService.Device?.ShowsDialValues == true)
            DialValueUpdates.Request();
    }

    private Task SendDialValues()
    {
        if (deviceService.Device is not { ShowsDialValues: true, RotaryCount: > 0 } device)
            return Task.CompletedTask;

        RotaryButton[] dials = [.. (config.CurrentRotaryButtonPage?.RotaryButtons ?? []).Take(device.RotaryCount)];
        WatchShownDials(dials);
        device.SetDials([.. Enumerable.Range(0, device.RotaryCount).Select(i => ReadDial(i, i < dials.Length ? dials[i] : null))]);
        return Task.CompletedTask;
    }

    /// <summary>What a dial shows, from whatever a turn of it would reach right now.</summary>
    private DialValue ReadDial(int index, RotaryButton dial)
    {
        string label = null;
        AdjustmentValue? value = null;
        try
        {
            if (exclusiveMode.Owns(ExclusiveControlScope.RotaryTurn))
            {
                // The provider does not say what its dials do.
            }
            else if (folderNav.IsActive)
            {
                if (folderNav.CurrentProvider?.RotaryOverrides?.TryGetValue(index, out var folderDial) == true)
                {
                    label = folderDial?.Label;
                    value = folderDial?.GetValue?.Invoke();
                }
            }
            else if (dial != null)
            {
                label = dial.DisplayText;
                value = ResolveDialAdjustmentValue(dial, index);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Reading the value of dial {index} failed: {ex.Message}");
        }

        return new DialValue(index, label, value?.Normalized, value?.Text);
    }

    private bool ShowsDialFor(string commandName)
    {
        lock (_shownDialsGate)
            return _shownDials.Any(dial => dial.DialCommands().Any(command => BindsCommand(command, commandName)));
    }

    private void WatchShownDials(IEnumerable<RotaryButton> dials)
    {
        lock (_shownDialsGate)
        {
            foreach (RotaryButton dial in _shownDials)
                dial.PropertyChanged -= ShownDialChanged;
            _shownDials.Clear();
            if (_dialValuesStopped)
                return;

            foreach (RotaryButton dial in dials.Where(static dial => dial != null))
            {
                if (_shownDials.Add(dial))
                    dial.PropertyChanged += ShownDialChanged;
            }
        }
    }

    private void ShownDialChanged(object sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(RotaryButton.DisplayText) or nameof(RotaryButton.Command)
            or nameof(RotaryButton.RotaryLeftCommand) or nameof(RotaryButton.RotaryRightCommand))
            RefreshDialValues();
    }

    /// <summary>Lets go of the dials when the device goes away.</summary>
    private void ShutdownDialValues()
    {
        lock (_shownDialsGate)
            _dialValuesStopped = true;
        WatchShownDials([]);
    }
}
