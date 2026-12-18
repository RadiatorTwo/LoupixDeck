using Avalonia;
using Avalonia.Controls;

namespace LoupixDeck.Views.Controls;

/// <summary>
/// Shows the key grid of a deck with square keys, as large as fits. A long deck is cut into groups of
/// <see cref="GroupLength"/> columns that are stacked, or of as many rows that stand side by side, so its
/// keys stay large enough to edit.
/// </summary>
public sealed class WrappedKeyGrid : Panel
{
    /// <summary>The columns of a stacked group, or the rows of one beside others.</summary>
    public const int GroupLength = 8;

    /// <summary>The space between groups, so each can be told from the next. Stacked groups of one row read
    /// like the lines of a text and need none.</summary>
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

        // Cutting only pays when it makes the keys larger, which it does not for a nearly square grid.
        Layout layout = Layout.For(columns, rows, columns, rows, size);
        if (columns > GroupLength && Layout.For(columns, rows, GroupLength, rows, size) is var stacked && stacked.KeySize > layout.KeySize)
            layout = stacked;
        if (rows > GroupLength && Layout.For(columns, rows, columns, GroupLength, size) is var beside && beside.KeySize > layout.KeySize)
            layout = beside;

        double left = (size.Width - layout.Width) / 2;
        double top = (size.Height - layout.Height) / 2;

        Rect[] cells = new Rect[count];
        for (int i = 0; i < count; i++)
        {
            int column = i % columns;
            int row = i / columns;
            cells[i] = new Rect(
                left + (column % layout.GroupColumns * layout.KeySize) + (row / layout.GroupRows * layout.StepX),
                top + (row % layout.GroupRows * layout.KeySize) + (column / layout.GroupColumns * layout.StepY),
                layout.KeySize,
                layout.KeySize);
        }

        return cells;
    }

    /// <summary>The grid cut into groups: those of further columns are below, those of further rows beside.</summary>
    private readonly record struct Layout(int GroupColumns, int GroupRows, int Across, int Down, double SpacingY, double KeySize)
    {
        /// <summary>From the left of a group to the left of the next one.</summary>
        public double StepX => (GroupColumns * KeySize) + GroupSpacing;

        /// <summary>From the top of a group to the top of the next one.</summary>
        public double StepY => (GroupRows * KeySize) + SpacingY;

        public double Width => (Across * StepX) - GroupSpacing;

        public double Height => (Down * StepY) - SpacingY;

        public static Layout For(int columns, int rows, int groupColumns, int groupRows, Size size)
        {
            int across = ((rows - 1) / groupRows) + 1;
            int down = ((columns - 1) / groupColumns) + 1;
            double spacingY = groupRows > 1 ? GroupSpacing : 0;
            double width = (size.Width - ((across - 1) * GroupSpacing)) / (across * groupColumns);
            double height = (size.Height - ((down - 1) * spacingY)) / (down * groupRows);
            return new Layout(groupColumns, groupRows, across, down, spacingY, Math.Max(Math.Min(width, height), 0));
        }
    }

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
