using LoupixDeck.Registry;

namespace LoupixDeck.Services.RemoteDeck;

/// <summary>The grid and the number of dials the user chose for a remote deck.</summary>
public sealed record RemoteDeckShape(int Columns, int Rows, int Dials)
{
    public const int MaxColumns = 8;
    public const int MaxRows = 8;
    public const int MaxDials = 6;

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

    /// <summary>A shape within the limits. Missing values become the default.</summary>
    public static RemoteDeckShape From(int? columns, int? rows, int? dials) => new(
        Math.Clamp(columns ?? Default.Columns, 1, MaxColumns),
        Math.Clamp(rows ?? Default.Rows, 1, MaxRows),
        Math.Clamp(dials ?? Default.Dials, 0, MaxDials));
}
