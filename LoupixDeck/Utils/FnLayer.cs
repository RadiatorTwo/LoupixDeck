namespace LoupixDeck.Utils;

/// <summary>How an empty fn key arms the secondary command.</summary>
public enum FnStyle
{
    /// <summary>On only while at least one empty fn key is held.</summary>
    Hold,

    /// <summary>A press sticks until the next press.</summary>
    Latch
}

/// <summary>Which of the two fn keys an event came from. Only the chord lock needs to know.</summary>
public enum FnKey
{
    Unknown,
    Left,
    Right
}

/// <summary>
/// The deck-wide fn shift. Either empty fn key drives it. A key that already has its own
/// command is not a modifier. <see cref="Release"/> drops it when the workspace changes,
/// including while a key is still down, so the later key-up cannot turn it back on.
/// With <see cref="ChordLock"/> set, pressing both empty fn keys together locks the shift on
/// until they are pressed together again (#782), like the stock Loupedeck CT.
/// </summary>
public sealed class FnLayer
{
    private FnStyle _style;
    private int _held;
    private bool _latched;
    private bool _leftDown;
    private bool _rightDown;
    private bool _chord;
    private bool _chordLock;

    /// <summary>Changing style drops the layer, so a latched shift cannot stay on under Hold.</summary>
    public FnStyle Style
    {
        get => _style;
        set
        {
            if (_style == value) return;
            _style = value;
            Locked = false;
            Release();
        }
    }

    /// <summary>When true, both empty fn keys pressed together toggle <see cref="Locked"/>.
    /// Turning it off drops the lock.</summary>
    public bool ChordLock
    {
        get => _chordLock;
        set
        {
            if (_chordLock == value) return;
            _chordLock = value;
            if (!value && Locked)
            {
                Locked = false;
                UpdateActive();
            }
        }
    }

    public bool Active { get; private set; }

    /// <summary>True while the shift is locked by the two-key chord. Implies <see cref="Active"/>.</summary>
    public bool Locked { get; private set; }

    /// <summary>
    /// An fn key went down or up. Returns true when the key is acting as the modifier,
    /// so its own command must not run.
    /// </summary>
    public bool OnKey(bool down, bool keyHasCommand) => OnKey(FnKey.Unknown, down, keyHasCommand);

    /// <inheritdoc cref="OnKey(bool, bool)"/>
    public bool OnKey(FnKey key, bool down, bool keyHasCommand)
    {
        if (keyHasCommand) return false;

        bool otherDown = key switch
        {
            FnKey.Left => _rightDown,
            FnKey.Right => _leftDown,
            _ => false
        };
        if (key == FnKey.Left) _leftDown = down;
        else if (key == FnKey.Right) _rightDown = down;

        if (down && otherDown && _chordLock)
        {
            // The chord replaces what the first key's press did on its own, so a latch it
            // toggled is dropped. Unlocking therefore leaves the layer off.
            Locked = !Locked;
            _latched = false;
            _chord = true;
        }
        else if (_style == FnStyle.Latch && down && !_chord && !Locked)
        {
            _latched = !_latched;
        }

        if (_style == FnStyle.Hold)
        {
            if (down) _held++;
            else if (_held > 0) _held--;
        }

        if (!_leftDown && !_rightDown)
            _chord = false;

        UpdateActive();
        return true;
    }

    /// <summary>
    /// Drops the shift. A key that is still physically down does not count. A chord lock stays:
    /// it is meant to survive a workspace change until the keys are pressed together again.
    /// </summary>
    public void Release()
    {
        _held = 0;
        _latched = false;
        _leftDown = false;
        _rightDown = false;
        _chord = false;
        UpdateActive();
    }

    private void UpdateActive() => Active = Locked || _latched || _held > 0;

    /// <summary>True when the alternate binding should run in place of the normal one.</summary>
    public static bool PreferAlternate(bool active, bool alternateAssigned) =>
        active && alternateAssigned;
}
