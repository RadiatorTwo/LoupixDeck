using LoupixDeck.Registry;

namespace LoupixDeck.Services.RemoteDeck;

/// <summary>The grid and the number of dials the user chose for a remote deck.</summary>
public sealed record RemoteDeckShape(int Columns, int Rows, int Dials)
{
    public const int MaxColumns = 8;
    public const int MaxRows = 8;
    public const int MaxDials = 6;

    /// <summary>The most columns of a desktop deck. A window can be as wide as the screen, unlike a phone.</summary>
    public const int MaxDesktopColumns = 40;

    /// <summary>The most rows of a desktop deck. Fewer than columns, because a screen is less high than wide:
    /// this way the keys of the longest row and of the longest column are about the same size.</summary>
    public const int MaxDesktopRows = 24;

    /// <summary>The most keys of any deck. Long desktop decks are narrow, so they are no more work to draw
    /// than the largest phone.</summary>
    public const int MaxKeys = MaxColumns * MaxRows;

    /// <summary>Twice the key of the Loupedeck family, so layers made for those scale evenly.</summary>
    private const int KeySize = 180;

    /// <summary>The shape of a new deck, and of every deck paired before the shape could be chosen.</summary>
    public static RemoteDeckShape Default { get; } = new(4, 3, 2);

    public DeviceGeometry Geometry => new()
    {
        KeySize = KeySize,
        PanelWidth = Columns * KeySize,
        PanelHeight = Rows * KeySize,
        StripWidth = 0,
        Columns = Columns,
        Rows = Rows,
        PhysicalKeys = true,
        HasVibration = true,
        HasLedButtons = false,
        HasOrientations = true
    };

    /// <summary>The most rows a deck with this many columns can have.</summary>
    /// <param name="columns">The columns of the deck.</param>
    /// <param name="desktop">Whether it is a desktop deck.</param>
    public static int MaxRowsFor(int columns, bool desktop) =>
        Math.Clamp(MaxKeys / Math.Max(columns, 1), 1, desktop ? MaxDesktopRows : MaxRows);

    /// <summary>A shape within the limits. Missing values become the default.</summary>
    /// <param name="columns">The columns. They win over the rows when there would be too many keys.</param>
    /// <param name="rows">The rows.</param>
    /// <param name="dials">The number of dials.</param>
    /// <param name="desktop">Whether it is for a desktop deck, which can be longer than others.</param>
    public static RemoteDeckShape From(int? columns, int? rows, int? dials, bool desktop = false)
    {
        int width = Math.Clamp(columns ?? Default.Columns, 1, desktop ? MaxDesktopColumns : MaxColumns);
        return new RemoteDeckShape(
            width,
            Math.Clamp(rows ?? Default.Rows, 1, MaxRowsFor(width, desktop)),
            Math.Clamp(dials ?? Default.Dials, 0, MaxDials));
    }
}
