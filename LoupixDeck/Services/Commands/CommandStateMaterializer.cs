using LoupixDeck.Commands.Base;
using LoupixDeck.Models;
using LoupixDeck.Models.Layers;
using LoupixDeck.Registry;
using LoupixDeck.Services.Actions;
using LoupixDeck.Utils;

namespace LoupixDeck.Services.Commands;

/// <summary>What reconciling a button against its bound command asked for.</summary>
public enum StateSyncResult
{
    /// <summary>Nothing to do — the button's states already match the bound command.</summary>
    Unchanged,

    /// <summary>The command's states were created on the button, which is now command-owned.</summary>
    Materialized,

    /// <summary>
    /// The owning command is gone or was replaced. The caller must ask the user whether the
    /// generated states are kept or discarded and then call
    /// <see cref="ICommandStateMaterializer.Release"/>; nothing has been changed yet.
    /// </summary>
    ReleaseRequested
}

/// <summary>
/// Keeps a stateful button's states in sync with a command that declares its own
/// (<c>CommandDescriptor.States</c>): creates them when such a command is assigned, and releases
/// them again when it is removed or replaced. A command-owned button is driven by its plugin, so
/// it runs in <see cref="ButtonStateMode.External"/> and the editor locks state management —
/// the layers inside each state stay the user's.
/// </summary>
public interface ICommandStateMaterializer
{
    /// <summary>
    /// Compares the button's bound command against its states and applies the harmless cases
    /// (create the declared states, mirror the command into them). Never destroys user content:
    /// a removed or replaced owner is reported as <see cref="StateSyncResult.ReleaseRequested"/>
    /// for the caller to resolve through <see cref="Release"/>.
    /// </summary>
    StateSyncResult Reconcile(StatefulButton button);

    /// <summary>
    /// Hands the states back to the user: <paramref name="keepStates"/> leaves them in place as
    /// ordinary editable states, otherwise everything past the first state is dropped. Either way
    /// the button becomes user-managed and <see cref="ButtonStateMode.Local"/> again.
    /// </summary>
    void Release(StatefulButton button, bool keepStates);

    /// <summary>
    /// Hands a command-owned button's states to the user for good while the command stays
    /// assigned: the states and their layers stay, every state may get its own command, and a
    /// press advances to the next state. The button is marked
    /// <see cref="StatefulButton.UserManagedStates"/>, so <see cref="Reconcile"/> leaves it alone.
    /// </summary>
    void Detach(StatefulButton button);

    /// <summary>
    /// The display name of the command that owns <paramref name="button"/>'s states, for the
    /// release prompt. Falls back to the persisted owner key when the command is no longer
    /// registered (its plugin was uninstalled).
    /// </summary>
    string GetOwnerDisplayName(StatefulButton button);
}

public sealed class CommandStateMaterializer(
    ICommandRegistry commandRegistry,
    IAssetService assetService = null,
    DeviceGeometry geometry = null) : ICommandStateMaterializer
{
    public StateSyncResult Reconcile(StatefulButton button)
    {
        if (button?.States == null)
            return StateSyncResult.Unchanged;

        RegisteredCommand command = ResolveDeclaringCommand(button.Command);
        string ownerKey = command == null ? null : OwnerKeyOf(button.Command);

        if (!button.HasCommandOwnedStates)
        {
            // The user took the states over: no command creates its own on this button again.
            if (ownerKey == null || button.UserManagedStates)
                return StateSyncResult.Unchanged;

            Materialize(button, command, ownerKey);
            AddStateLayouts(button, command);
            return StateSyncResult.Materialized;
        }

        // Still the same command, only its parameters may have been edited: the declared states
        // do not depend on them, so keep the states and follow the new command string. Comparing
        // the whole key would ask the user on every keystroke in a parameter field.
        if (ownerKey != null && IsSameCommand(ownerKey, button.StateOwnerCommand))
        {
            button.StateOwnerCommand = ownerKey;
            MirrorCommandToStates(button);
            return StateSyncResult.Unchanged;
        }

        return StateSyncResult.ReleaseRequested;
    }

    public void Release(StatefulButton button, bool keepStates)
    {
        if (button?.States == null)
            return;

        button.IgnoreRefresh = true;
        try
        {
            if (!keepStates && button.States.Count > 1)
            {
                // The first state carries the layers the user built before the command was
                // assigned, so it is the one that survives.
                ButtonState kept = button.States[0];
                while (button.States.Count > 1)
                    button.States.RemoveAt(1);

                button.DefaultStateId = kept.Id;
                ClearDanglingTransitions(button);
                button.SetActiveState(kept.Id);
            }

            button.StateOwnerCommand = null;
            button.Mode = ButtonStateMode.Local;
        }
        finally
        {
            button.IgnoreRefresh = false;
        }

        button.Refresh();
    }

    public void Detach(StatefulButton button)
    {
        if (button?.States == null || !button.HasCommandOwnedStates)
            return;

        button.IgnoreRefresh = true;
        try
        {
            // Generated states never advance on a press; cycling through them is the point of
            // taking them over.
            foreach (ButtonState state in button.States)
            {
                if (state.Transition.Kind == StateTransitionKind.Stay)
                    state.Transition.Kind = StateTransitionKind.Next;
            }

            button.StateOwnerCommand = null;
            button.UserManagedStates = true;
            button.Mode = ButtonStateMode.Local;
        }
        finally
        {
            button.IgnoreRefresh = false;
        }

        button.Refresh();
    }

    public string GetOwnerDisplayName(StatefulButton button)
    {
        if (button == null || !button.HasCommandOwnedStates)
            return string.Empty;

        string name = CommandStringParser.GetName(button.StateOwnerCommand);
        RegisteredCommand command = string.IsNullOrEmpty(name) ? null : commandRegistry.Get(name);
        return command?.Info?.DisplayName ?? button.StateOwnerCommand;
    }

    /// <summary>
    /// Creates the declared states on the button. The state the command was assigned to keeps its
    /// place (and its layers) as the first state; further existing states are reused positionally
    /// so their layers survive too, and surplus states are dropped.
    /// </summary>
    private static void Materialize(StatefulButton button, RegisteredCommand command, string ownerKey)
    {
        List<ButtonState> reusable = [];
        ButtonState owning = button.ActiveState ?? (button.States.Count > 0 ? button.States[0] : null);
        if (owning != null)
            reusable.Add(owning);

        foreach (ButtonState state in button.States)
        {
            if (!ReferenceEquals(state, owning))
                reusable.Add(state);
        }

        button.IgnoreRefresh = true;
        try
        {
            button.States.Clear();

            for (int index = 0; index < command.States.Count; index++)
            {
                ButtonState state = index < reusable.Count ? reusable[index] : new ButtonState();
                state.Name = command.States[index].Name;
                state.Command = button.Command;
                state.Transition.Kind = StateTransitionKind.Stay;
                state.Transition.TargetStateId = null;
                button.States.Add(state);
            }

            button.DefaultStateId = button.States[0].Id;
            button.StateOwnerCommand = ownerKey;
            // The plugin drives the state, so a press must not advance it locally, and a page
            // change must not reset it away from what the plugin reported.
            button.Mode = ButtonStateMode.External;
            button.ResetOnPageChange = false;
            button.SetActiveState(button.States[0].Id);
        }
        finally
        {
            button.IgnoreRefresh = false;
        }

        button.Refresh();
    }

    /// <summary>
    /// Gives the freshly created states of a touch button the layers their declared states bring
    /// along. Only empty states are filled, so whatever the button showed before is kept.
    /// </summary>
    private void AddStateLayouts(StatefulButton button, RegisteredCommand command)
    {
        if (button is not TouchButton touch || command.States.All(state => state.Layout == null))
            return;

        int keySize = (geometry ?? DeviceGeometry.Default).KeySize;
        string symbolId = SymbolLibrary.TryGetByGlyph(command.Info?.Icon, out SymbolDefinition definition)
            ? definition.Id
            : null;

        // Only the states filled now get their placeholders resolved; the others hold the user's text.
        List<ButtonState> filled = touch.States.Where(state => state.Layers.Count == 0).ToList();

        touch.IgnoreRefresh = true;
        try
        {
            ActionAssignment.AddStateLayouts(touch, command.States, command.Info?.DisplayName, symbolId,
                keySize, keySize, assetService);
            ResolveParameterPlaceholders(filled, command, button.Command);
        }
        finally
        {
            touch.IgnoreRefresh = false;
        }

        touch.Refresh();
    }

    /// <summary>
    /// Replaces <c>{ParameterName}</c> in the text layers of <paramref name="states"/> with the
    /// button's value for that parameter, so a declared caption can name the scene or source the
    /// button is for. Resolved once, here: afterwards it is plain text the user can edit.
    /// </summary>
    private static void ResolveParameterPlaceholders(List<ButtonState> states, RegisteredCommand command,
        CommandBinding boundCommand)
    {
        IReadOnlyList<ParameterDescriptor> declared = command.Info?.Parameters;
        if (declared is not { Count: > 0 })
            return;

        string[] values = FirstSegment(boundCommand)?.GetParameters() ?? [];
        foreach (TextLayer layer in states.SelectMany(state => state.Layers).OfType<TextLayer>())
        {
            if (string.IsNullOrEmpty(layer.Text) || !layer.Text.Contains('{'))
                continue;

            string text = layer.Text;
            for (int index = 0; index < declared.Count; index++)
            {
                string value = index < values.Length ? values[index] : declared[index].DefaultValue?.ToString();
                text = text.Replace("{" + declared[index].Name + "}", value ?? string.Empty, StringComparison.Ordinal);
            }

            layer.Text = text;
        }
    }

    /// <summary>Keeps every generated state on the button's current command string.</summary>
    private static void MirrorCommandToStates(StatefulButton button)
    {
        foreach (ButtonState state in button.States)
        {
            if (!Equals(state.Command, button.Command))
                state.Command = button.Command;
        }
    }

    /// <summary>The command bound to the button, if it declares states; null otherwise.</summary>
    private RegisteredCommand ResolveDeclaringCommand(CommandBinding boundCommand)
    {
        string name = FirstSegment(boundCommand)?.Name;
        if (string.IsNullOrEmpty(name))
            return null;

        RegisteredCommand command = commandRegistry.Get(name);
        return command is { DeclaresStates: true } ? command : null;
    }

    /// <summary>
    /// Owner key of the button's command — built from the first segment only, so appending a
    /// second command to the sequence does not look like a different owner.
    /// </summary>
    private static string OwnerKeyOf(CommandBinding boundCommand) => PluginLayerKey.For(FirstSegment(boundCommand)?.ToLegacyString());

    /// <summary>True when both owner keys name the same command, whatever their parameters.</summary>
    private static bool IsSameCommand(string ownerKey, string storedOwnerKey) =>
        string.Equals(PluginLayerKey.ParseCommandName(ownerKey), PluginLayerKey.ParseCommandName(storedOwnerKey),
            StringComparison.Ordinal);

    private static CommandCall FirstSegment(CommandBinding boundCommand) => boundCommand?.First;

    /// <summary>Drops "jump to a specific state" targets that no longer resolve.</summary>
    private static void ClearDanglingTransitions(StatefulButton button)
    {
        foreach (ButtonState state in button.States)
        {
            if (state.Transition?.Kind != StateTransitionKind.Specific)
                continue;

            Guid? target = state.Transition.TargetStateId;
            if (target == null || button.States.All(candidate => candidate.Id != target.Value))
                state.Transition.TargetStateId = null;
        }
    }
}
