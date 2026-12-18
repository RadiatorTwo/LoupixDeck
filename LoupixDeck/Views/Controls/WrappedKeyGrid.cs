using Avalonia;
using Avalonia.Controls;

namespace LoupixDeck.Views.Controls;

/// <summary>
/// Shows the key grid of a deck with square keys, as large as fits. A deck with many columns is cut into
/// groups of <see cref="GroupColumns"/> columns that are stacked, so its keys stay large enough to edit.
/// </summary>
public sealed class WrappedKeyGrid : Panel
{
    /// <summary>The columns of a group.</summary>
    public const int GroupColumns = 8;

    /// <summary>The space between groups of several rows, so each can be told from the next. Groups of one
    /// row read like the lines of a text and need none.</summary>
    private const double GroupSpacing = 16;

    public static readonly StyledProperty<int> ColumnsProperty =
        AvaloniaProperty.Register<WrappedKeyGrid, int>(nameof(Columns), 1);

    static WrappedKeyGrid() => AffectsMeasure<WrappedKeyGrid>(ColumnsProperty);

    /// <summary>The columns of the deck.</summary>
    public int Columns
    {
        get => GetValue(ColumnsProperty);
        set => SetValue(ColumnsProperty, value);
    }

    /// <summary>The cells of the keys, centred in <paramref name="size"/>.</summary>
    /// <param name="count">The number of keys, counted row by row over the whole width of the deck.</param>
    /// <param name="columns">The columns of the deck.</param>
    /// <param name="size">The space for all keys.</param>
    public static Rect[] Cells(int count, int columns, Size size)
    {
        if (count <= 0)
            return [];

        columns = Math.Max(columns, 1);
        int rows = ((count - 1) / columns) + 1;

        // Wrapping only pays when it makes the keys larger, which it does not for many rows.
        int groupColumns = columns;
        double keySize = KeySize(columns, columns, rows, size);
        if (columns > GroupColumns && KeySize(GroupColumns, columns, rows, size) is double wrapped && wrapped > keySize)
        {
            groupColumns = GroupColumns;
            keySize = wrapped;
        }

        int groups = Groups(columns, groupColumns);
        double groupHeight = (keySize * rows) + Spacing(rows);
        double left = (size.Width - (keySize * groupColumns)) / 2;
        double top = (size.Height - (groupHeight * groups) + Spacing(rows)) / 2;

        Rect[] cells = new Rect[count];
        for (int i = 0; i < count; i++)
        {
            int column = i % columns;
            cells[i] = new Rect(
                left + (column % groupColumns * keySize),
                top + (column / groupColumns * groupHeight) + (i / columns * keySize),
                keySize,
                keySize);
        }

        return cells;
    }

    private static double KeySize(int groupColumns, int columns, int rows, Size size)
    {
        int groups = Groups(columns, groupColumns);
        double height = size.Height - ((groups - 1) * Spacing(rows));
        return Math.Max(Math.Min(size.Width / groupColumns, height / (groups * rows)), 0);
    }

    private static int Groups(int columns, int groupColumns) => ((columns - 1) / groupColumns) + 1;

    private static double Spacing(int rows) => rows > 1 ? GroupSpacing : 0;

    protected override Size MeasureOverride(Size availableSize)
    {
        // Without a limit there is nothing to fit the keys into.
        Size size = new(
            double.IsFinite(availableSize.Width) ? availableSize.Width : 0,
            double.IsFinite(availableSize.Height) ? availableSize.Height : 0);
        Rect[] cells = Cells(Children.Count, Columns, size);
        for (int i = 0; i < cells.Length; i++)
            Children[i].Measure(cells[i].Size);
        return size;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Rect[] cells = Cells(Children.Count, Columns, finalSize);
        for (int i = 0; i < cells.Length; i++)
            Children[i].Arrange(cells[i]);
        return finalSize;
    }
}
