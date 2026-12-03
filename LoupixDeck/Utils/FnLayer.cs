namespace LoupixDeck.Utils;

/// <summary>How an empty fn key arms the secondary command.</summary>
public enum FnStyle
{
    /// <summary>On only while at least one empty fn key is held.</summary>
    Hold,

    /// <summary>A press sticks until the next press.</summary>
    Latch
}

/// <summary>
/// The deck-wide fn shift. Either empty fn key drives it. A key that already has its own
/// command is not a modifier. <see cref="Release"/> drops it when the workspace changes,
/// including while a key is still down, so the later key-up cannot turn it back on.
/// </summary>
public sealed class FnLayer
{
    private FnStyle _style;
    private int _held;

    /// <summary>Changing style drops the layer, so a latched shift cannot stay on under Hold.</summary>
    public FnStyle Style
    {
        get => _style;
        set
        {
            if (_style == value) return;
            _style = value;
            Release();
        }
    }

    public bool Active { get; private set; }

    /// <summary>
    /// An fn key went down or up. Returns true when the key is acting as the modifier,
    /// so its own command must not run.
    /// </summary>
    public bool OnKey(bool down, bool keyHasCommand)
    {
        if (keyHasCommand) return false;

        if (_style == FnStyle.Latch)
        {
            if (down) Active = !Active;
            return true;
        }

        if (down) _held++;
        else if (_held > 0) _held--;
        Active = _held > 0;
        return true;
    }

    /// <summary>Drops the shift. A key that is still physically down does not count.</summary>
    public void Release()
    {
        _held = 0;
        Active = false;
    }

    /// <summary>True when the alternate binding should run in place of the normal one.</summary>
    public static bool PreferAlternate(bool active, bool alternateAssigned) =>
        active && alternateAssigned;
}
