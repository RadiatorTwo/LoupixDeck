using Avalonia.Media;
using LoupixDeck.Models;
using LoupixDeck.Models.Layers;
using LoupixDeck.Services.Actions;
using LoupixDeck.Utils;

namespace LoupixDeck.Services.Mcp;

/// <summary>What an agent wants a touch key to look like. Null leaves a part as it is; an empty label
/// or icon removes it.</summary>
public sealed record TouchKeyLook
{
    public const int MinIconSize = 5;
    public const int MaxIconSize = 200;
    public const int MinTextSize = 6;
    public const double LineHeight = 1.4;

    public string Label { get; init; }
    public string Icon { get; init; }
    public Color? TextColor { get; init; }
    public Color? IconColor { get; init; }
    public Color? BackColor { get; init; }

    /// <summary>Longer side of the icon in percent of the key.</summary>
    public int? IconSize { get; init; }

    /// <summary>Distance of the icon from the centre of the key in pixels.</summary>
    public int? IconX { get; init; }
    public int? IconY { get; init; }

    /// <summary>Font size in pixels.</summary>
    public int? TextSize { get; init; }

    /// <summary>Distance of the label from the centre of the key in pixels.</summary>
    public int? TextX { get; init; }
    public int? TextY { get; init; }

    /// <summary>What is wrong with the sizes and positions on a key of <paramref name="keySize"/>, or null.</summary>
    public string FindError(int keySize)
    {
        if (IconSize is < MinIconSize or > MaxIconSize)
            return $"iconSize has to be between {MinIconSize} and {MaxIconSize} percent.";
        if (TextSize is { } textSize && (textSize < MinTextSize || textSize > keySize))
            return $"textSize has to be between {MinTextSize} and {keySize} pixels.";
        if (((int?[])[IconX, IconY, TextX, TextY]).Any(v => v < -keySize || v > keySize))
            return $"Positions have to be between {-keySize} and {keySize} pixels from the centre.";
        return null;
    }

    /// <summary>The part this wants to style although <paramref name="key"/> has none, or null.</summary>
    public string FindMissingPart(ButtonState key)
    {
        if ((IconColor != null || IconSize != null || IconX != null || IconY != null)
            && string.IsNullOrEmpty(Icon) && (Icon != null || IconOf(key) == null))
            return "icon";
        if ((TextColor != null || TextSize != null || TextX != null || TextY != null)
            && string.IsNullOrEmpty(Label) && (Label != null || CaptionOf(key) == null))
            return "label";
        return null;
    }

    /// <summary>Longer side of <paramref name="icon"/> in percent of the key.</summary>
    public static int SizeOf(SymbolLayer icon) =>
        (int)Math.Round(100 * Math.Max(icon.EffectiveScaleX, icon.EffectiveScaleY));

    /// <summary>The caption of <paramref name="key"/> that is its own, not one a command keeps up to date.</summary>
    public static TextLayer CaptionOf(ButtonState key) =>
        key.Layers?.OfType<TextLayer>().FirstOrDefault(static l => !l.IsCommandOwned);

    public static SymbolLayer IconOf(ButtonState key) =>
        key.Layers?.OfType<SymbolLayer>().FirstOrDefault(static l => !l.IsCommandOwned);

    /// <summary>Changes one state of a key. Other layers stay.</summary>
    public void ApplyTo(ButtonState key, int keySize)
    {
        TextLayer caption = CaptionOf(key);
        SymbolLayer icon = IconOf(key);

        // An icon is named after the label, or after its symbol without one. Any other name was given on
        // purpose, for instance with a copied look, and stays.
        bool ownName = icon != null && !string.IsNullOrEmpty(icon.Name) && icon.Name != icon.SymbolId
                       && icon.Name != caption?.Text && icon.Name != caption?.Name;

        // Taking a part away leaves the other one where it is.
        if (Label is { Length: 0 } && caption != null)
        {
            key.Layers.Remove(caption);
            caption = null;
        }

        if (Icon is { Length: 0 } && icon != null)
        {
            key.Layers.Remove(icon);
            icon = null;
        }

        bool sameParts = (Label == null || (Label.Length > 0) == (caption != null))
                         && (Icon == null || (Icon.Length > 0) == (icon != null));
        if (!sameParts)
            (caption, icon) = Rebuild(key, caption, icon, keySize);

        if (caption != null)
        {
            if (Label != null)
            {
                caption.Name = caption.Text = Label;
                // A layer that shows a live value or the text of a command would go on drawing that instead.
                if (caption.TextSource != TextSource.Static)
                    caption.TextSource = TextSource.Static;
            }
            if (TextColor is { } textColor)
                caption.TextColor = textColor;
            if (TextSize is { } textSize)
            {
                caption.TextSize = textSize;
                // The box cuts off what does not fit. Zero means the whole key.
                if (caption.BoxHeight > 0)
                    caption.BoxHeight = Math.Max(caption.BoxHeight, (int)Math.Ceiling(textSize * LineHeight));
            }

            caption.PositionX = TextX ?? caption.PositionX;
            caption.PositionY = TextY ?? caption.PositionY;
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

            // An icon from an icon pack has no symbol to be named after.
            if (!ownName && (!icon.IsImageIcon || caption is { Text.Length: > 0 }))
                icon.Name = caption is { Text.Length: > 0 } ? caption.Text : icon.SymbolId;

            if (IconColor is { } iconColor)
            {
                icon.UseGradient = false;
                icon.Tint = iconColor;
            }

            if (IconSize is { } iconSize)
            {
                double factor = iconSize / 100.0 / Math.Max(icon.EffectiveScaleX, icon.EffectiveScaleY);
                (icon.Scale, icon.ScaleY) = (icon.EffectiveScaleX * factor, icon.EffectiveScaleY * factor);
            }

            icon.PositionX = IconX ?? icon.PositionX;
            icon.PositionY = IconY ?? icon.PositionY;
        }

        if (BackColor is { } backColor)
        {
            key.BackColor = backColor;
            key.BackgroundEnabled = true;
        }
    }

    /// <summary>A caption or icon comes or goes, so both are laid out anew, the way the app does it for
    /// a new command. What stays keeps its content and colour; an icon that stays keeps its layer, and
    /// with it the gradient, shadow and rotation.</summary>
    private (TextLayer, SymbolLayer) Rebuild(ButtonState key, TextLayer caption, SymbolLayer icon, int keySize)
    {
        string label = Label ?? caption?.Text ?? string.Empty;
        string symbolId = Icon ?? icon?.SymbolId ?? string.Empty;

        // An icon from an icon pack has no symbol id to build it from again; it stays as it is.
        bool keepIcon = Icon == null && icon is { IsImageIcon: true };

        List<LayerBase> created = ActionAssignment.CreateLayers(label, keepIcon ? string.Empty : symbolId, keySize, keySize);
        TextLayer newCaption = label.Length > 0 ? created.OfType<TextLayer>().FirstOrDefault() : null;
        SymbolLayer newIcon = keepIcon ? icon : created.OfType<SymbolLayer>().FirstOrDefault();
        if (newCaption != null && caption != null)
        {
            (newCaption.Id, newCaption.TextColor, newCaption.FontFamily) = (caption.Id, caption.TextColor, caption.FontFamily);
            (newCaption.Bold, newCaption.Italic) = (caption.Bold, caption.Italic);
            (newCaption.Outlined, newCaption.OutlineColor) = (caption.Outlined, caption.OutlineColor);
            // A caption that shows a live value goes on showing it.
            (newCaption.TextSource, newCaption.TextCommand, newCaption.LiveText) = (caption.TextSource, caption.TextCommand, caption.LiveText);
        }

        if (newCaption == null && newIcon != null && !keepIcon)
            newIcon.PositionY = 0;

        // Only the place of an icon that stays is new. ApplyTo gives it another symbol.
        if (newIcon != null && icon != null && !keepIcon)
        {
            (icon.Scale, icon.ScaleY) = (newIcon.Scale, newIcon.ScaleY);
            (icon.PositionX, icon.PositionY) = (newIcon.PositionX, newIcon.PositionY);
            newIcon = icon;
            keepIcon = true;
        }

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
