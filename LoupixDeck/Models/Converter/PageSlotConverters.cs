using Avalonia.Data.Converters;
using LoupixDeck.ViewModels;

namespace LoupixDeck.Models.Converter;

/// <summary>
/// Visibility of the page items in a page-name field's context menu, from the field's
/// <see cref="PageSlot"/> tag (issues #621, #663, #758).
/// </summary>
public static class PageSlotConverters
{
    /// <summary>True on a pager whose pages can be copied and pasted whole: every pager but the wheel's.</summary>
    public static readonly IValueConverter CopiesPages =
        new FuncValueConverter<object, bool>(static tag => tag is PageSlot and not PageSlot.Wheel);

    /// <summary>True on a pager whose pages have a background: the touch pages and the CT wheel modes.</summary>
    public static readonly IValueConverter HasBackground =
        new FuncValueConverter<object, bool>(static tag => tag is PageSlot.Touch or PageSlot.Wheel);
}
