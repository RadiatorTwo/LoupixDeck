using Avalonia.Media;
using LoupixDeck.Models;
using LoupixDeck.Models.Layers;
using LoupixDeck.Services.Actions;
using LoupixDeck.Utils;

namespace LoupixDeck.Services.Mcp;

/// <summary>What an agent wants a touch key to look like. Null leaves a part as it is; an empty label
/// or icon removes it.</summary>
public sealed record TouchKeyLook(string Label, string Icon, Color? TextColor, Color? IconColor, Color? BackColor)
{
    /// <summary>The caption of <paramref name="key"/> that is its own, not one a command keeps up to date.</summary>
    public static TextLayer CaptionOf(TouchButton key) =>
        key.Layers?.OfType<TextLayer>().FirstOrDefault(static l => !l.IsCommandOwned);

    public static SymbolLayer IconOf(TouchButton key) =>
        key.Layers?.OfType<SymbolLayer>().FirstOrDefault(static l => !l.IsCommandOwned);

    /// <summary>Changes the active state of <paramref name="key"/>. Other layers stay.</summary>
    public void ApplyTo(TouchButton key, int keySize)
    {
        TextLayer caption = CaptionOf(key);
        SymbolLayer icon = IconOf(key);

        bool sameParts = (Label == null || (Label.Length > 0) == (caption != null))
                         && (Icon == null || (Icon.Length > 0) == (icon != null));
        if (!sameParts)
            (caption, icon) = Rebuild(key, caption, icon, keySize);

        if (caption != null)
        {
            if (Label != null)
                caption.Name = caption.Text = Label;
            if (TextColor is { } textColor)
                caption.TextColor = textColor;
        }

        if (icon != null)
        {
            if (Icon != null && (icon.IsImageIcon || icon.SymbolId != Icon))
            {
                double size = Math.Max(icon.EffectiveScaleX, icon.EffectiveScaleY);
                icon.IconAssetPath = null;
                icon.IconSource = null;
                icon.SymbolId = Icon;
                icon.FitScaleToGlyph(size);
            }

            if (IconColor is { } iconColor)
            {
                icon.UseGradient = false;
                icon.Tint = iconColor;
            }
        }

        if (BackColor is { } backColor)
        {
            key.BackColor = backColor;
            key.BackgroundEnabled = true;
        }
    }

    /// <summary>A caption or icon comes or goes, so both are laid out anew, the way the app does it for
    /// a new command. What stays keeps its content and colour.</summary>
    private (TextLayer, SymbolLayer) Rebuild(TouchButton key, TextLayer caption, SymbolLayer icon, int keySize)
    {
        string label = Label ?? caption?.Text ?? string.Empty;
        string symbolId = Icon ?? icon?.SymbolId ?? string.Empty;

        // An icon from an icon pack has no symbol id to build it from again; it stays as it is.
        bool keepIcon = Icon == null && icon is { IsImageIcon: true };

        List<LayerBase> created = ActionAssignment.CreateLayers(label, keepIcon ? string.Empty : symbolId, keySize, keySize);
        TextLayer newCaption = label.Length > 0 ? created.OfType<TextLayer>().FirstOrDefault() : null;
        SymbolLayer newIcon = keepIcon ? icon : created.OfType<SymbolLayer>().FirstOrDefault();
        if (newCaption != null && caption != null)
            newCaption.TextColor = caption.TextColor;
        if (newIcon != null && icon != null && !keepIcon)
            newIcon.Tint = icon.Tint;
        if (newCaption == null && newIcon != null && !keepIcon)
            newIcon.PositionY = 0;

        if (caption != null)
            key.Layers.Remove(caption);
        if (icon != null && !keepIcon)
            key.Layers.Remove(icon);
        if (newIcon != null && !keepIcon)
            key.Layers.Add(newIcon);
        if (newCaption != null)
            key.Layers.Add(newCaption);
        key.RewireLayerHandlers();
        return (newCaption, newIcon);
    }

    /// <summary>The symbol for an id as an agent writes it.</summary>
    public static bool IsKnownIcon(string id) => SymbolLibrary.TryGet(id, out _);
}
