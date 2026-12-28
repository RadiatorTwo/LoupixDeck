using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text.Json.Serialization;
using Avalonia.Media;
using LoupixDeck.Models;
using LoupixDeck.Models.Layers;
using LoupixDeck.Registry;
using LoupixDeck.Services.Actions;
using LoupixDeck.Utils;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace LoupixDeck.Services.Mcp;

/// <summary>The single layers of a key or a side strip, for what set_button does not reach, such as pictures.</summary>
public sealed partial class DeckTools
{
    [McpServerTool(Name = "edit_layer", Destructive = true, OpenWorld = false)]
    [Description("Adds, changes, reorders or deletes one layer of a touch key, or of a side strip that shows tap zones, and saves it. " +
                 "The command stays. Use it for pictures and for keys with several icons or texts. Layers are drawn from number 1 up. " +
                 "Returns the layers of the state.")]
    public Task<IReadOnlyList<LayerSummary>> EditLayer(
        [Description("Add, Change, Move or Delete.")] LayerOperation operation,
        [Description("Key number, from 1. Omit for a strip.")] int? key = null,
        [Description("Left or Right strip, instead of key.")] DeckSide? strip = null,
        [Description("Number of the layer. For Add, where to put it; omit for the top.")] int? layer = null,
        [Description("For Move: the new number of the layer.")] int? to = null,
        [Description("Full path of an image on the computer LoupixDeck runs on. It is copied. Add takes one of image, icon and text.")] string image = null,
        [Description("Icon id from search_icons.")] string icon = null,
        [Description("Text of a text layer.")] string text = null,
        [Description("Colour of an icon or text.")] string color = null,
        [Description("Longer side in percent of the key; for a text the font size in pixels.")] int? size = null,
        [Description("Pixels right of the centre; negative is left.")] int? x = null,
        [Description("Pixels below the centre; negative is above.")] int? y = null,
        [Description("Rotation in degrees.")] double? rotation = null,
        [Description("False hides the layer without deleting it.")] bool? visible = null,
        [Description("Page number, for a strip the dial page. Omit for the page shown.")] int? page = null,
        [Description("Folder of a key, by name or id.")] string folder = null,
        [Description("Name of the state to edit, when there are several. Omit for the state shown.")] string state = null,
        [Description(WorkspaceHint)] string workspace = null,
        [Description("Device id from list_devices. Omit for the main deck.")] string device = null) => OnUi<IReadOnlyList<LayerSummary>>(async () =>
    {
        Deck deck = OpenForEditing(device, workspace);
        DeviceHost host = deck.Host;
        if ((key == null) == (strip == null))
            throw new McpException("Give either key or strip.");

        DeviceGeometry geometry = host.Controller.Config.Geometry;
        TouchButton target = strip is { } side
            ? FindStripPage(deck, side, page).StripCanvas ?? throw new McpException("This strip has no drawing yet. Use set_strip_mode TapZones first.")
            : FindKey(deck, FindPage(deck, page, folder), key.Value);
        int width = strip != null ? geometry.StripWidth : geometry.KeySize;
        int height = strip != null ? geometry.PanelHeight : geometry.KeySize;
        ButtonState edited = StateOf(target, state);
        ObservableCollection<LayerBase> layers = edited.Layers;

        bool styles = image != null || icon != null || text != null || color != null || size != null || x != null || y != null
                      || rotation != null || visible != null;
        if (operation is LayerOperation.Move or LayerOperation.Delete ? styles : !styles)
            throw new McpException(styles ? $"{operation} does not take a new look." : "Nothing to change was given.");
        if (operation != LayerOperation.Move && to != null)
            throw new McpException("to is only for Move.");
        EnsureRange(layer, 1, operation == LayerOperation.Add ? layers.Count + 1 : layers.Count, "layer");
        if (operation != LayerOperation.Add && layer == null)
            throw new McpException("Give the number of the layer. See get_layout.");

        LayerBase chosen = operation == LayerOperation.Add ? null : layers[layer.Value - 1];
        switch (operation)
        {
            case LayerOperation.Add:
                if ((image != null ? 1 : 0) + (icon != null ? 1 : 0) + (text != null ? 1 : 0) != 1)
                    throw new McpException("Give one of image, icon and text.");
                chosen = image != null ? new ImageLayer() : icon != null ? new SymbolLayer() : new TextLayer { BoxWidth = width };
                CheckLook(chosen);
                switch (chosen)
                {
                    case SymbolLayer symbol:
                        symbol.SymbolId = icon;
                        symbol.FitScaleToGlyph(1);
                        LayerDefaults.ApplyToNewIcon(symbol, width, height);
                        break;
                    case TextLayer caption:
                        LayerDefaults.ApplyToNewText(caption, width, height);
                        break;
                    default:
                        LayerDefaults.ApplyToNewIcon(chosen, width, height);
                        break;
                }

                chosen.Name = ButtonTemplateService.UniqueLayerName(layers, image != null ? Path.GetFileNameWithoutExtension(image) : icon ?? text);
                ApplyLook(chosen);
                layers.Insert((layer ?? layers.Count + 1) - 1, chosen);
                break;
            case LayerOperation.Change:
                CheckLook(chosen);
                ApplyLook(chosen);
                // The old name tells what the old picture was.
                if (image != null)
                    chosen.Name = ButtonTemplateService.UniqueLayerName([.. layers.Where(l => l != chosen)], Path.GetFileNameWithoutExtension(image));
                break;
            case LayerOperation.Move:
                EnsureRange(to ?? throw new McpException("Give to, the new number."), 1, layers.Count, "to");
                layers.Move(layer.Value - 1, to.Value - 1);
                break;
            default:
                if (chosen.IsOwnedBy(edited.Command))
                    throw new McpException("The command of this key draws this layer and would bring it back. Hide it with Change and visible false.");
                layers.Remove(chosen);
                break;
        }

        edited.RewireLayerHandlers();
        await Save(deck);
        return DescribeLayers(edited);

        // Everything is checked before the first change.
        void CheckLook(LayerBase subject)
        {
            if (image != null && subject is not ImageLayer || icon != null && subject is not SymbolLayer || text != null && subject is not TextLayer)
                throw new McpException($"This is a layer of the kind '{subject.LayerKind}'. Delete it and add a new one instead.");
            if (color != null && subject is not (SymbolLayer { IsTintable: true } or TextLayer))
                throw new McpException("Only icons and texts have a colour.");
            ParseColor(color);
            if (icon != null && !TouchKeyLook.IsKnownIcon(icon))
                throw new McpException($"There is no icon '{icon}'. Use search_icons.");
            if (subject is TextLayer)
                EnsureRange(size, TouchKeyLook.MinTextSize, height, "size");
            else
                EnsureRange(size, TouchKeyLook.MinIconSize, MaxLayerSize, "size");
            EnsureRange(x, -width, width, "x");
            EnsureRange(y, -height, height, "y");
            EnsureRange(rotation, -360, 360, "rotation");
            if (image != null)
                EnsureImage(image);
        }

        void ApplyLook(LayerBase subject)
        {
            switch (subject)
            {
                case ImageLayer picture when image != null:
                    IAssetService assets = host.Provider.GetRequiredService<IAssetService>();
                    string asset = assets.Import(image);
                    if (string.IsNullOrEmpty(asset))
                        throw new McpException("The image could not be copied.");
                    picture.AnimatedAssetPath = null;
                    picture.SourceRect = SerializableRect.Empty;
                    picture.AssetRelativePath = asset;
                    picture.CachedImage = assets.Load(asset);
                    break;
                case SymbolLayer symbol:
                    if (icon != null)
                    {
                        double before = Math.Max(symbol.EffectiveScaleX, symbol.EffectiveScaleY);
                        (symbol.IconAssetPath, symbol.IconSource, symbol.SymbolId) = (null, null, icon);
                        symbol.FitScaleToGlyph(before);
                    }

                    if (ParseColor(color) is { } tint)
                        (symbol.UseGradient, symbol.Tint) = (false, tint);
                    break;
                case TextLayer caption:
                    if (text != null)
                        (caption.TextSource, caption.Text) = (TextSource.Static, text);
                    caption.TextColor = ParseColor(color) ?? caption.TextColor;
                    if (size is { } fontSize)
                    {
                        caption.TextSize = fontSize;
                        if (caption.BoxHeight > 0)
                            caption.BoxHeight = Math.Max(caption.BoxHeight, (int)Math.Ceiling(fontSize * TouchKeyLook.LineHeight));
                    }

                    break;
            }

            if (size is { } percent && subject is not TextLayer)
            {
                double factor = percent / 100.0 / Math.Max(subject.EffectiveScaleX, subject.EffectiveScaleY);
                (subject.Scale, subject.ScaleY) = (subject.EffectiveScaleX * factor, subject.EffectiveScaleY * factor);
            }

            subject.PositionX = x ?? subject.PositionX;
            subject.PositionY = y ?? subject.PositionY;
            subject.Rotation = rotation ?? subject.Rotation;
            subject.Visible = visible ?? subject.Visible;
        }
    });

    private const int MaxLayerSize = 500;

    private static IReadOnlyList<LayerSummary> DescribeLayers(ButtonState button) =>
    [
        .. (button?.Layers ?? []).Select((l, i) => new LayerSummary(i + 1, l.LayerKind, l.Name, (l as TextLayer)?.Text,
            l is SymbolLayer { IsImageIcon: false } symbol ? symbol.SymbolId : null,
            l switch
            {
                TextLayer caption => caption.TextColor.ToString(),
                SymbolLayer { IsTintable: true } tinted => tinted.Tint.ToString(),
                _ => null
            },
            l is TextLayer sized ? sized.TextSize : (int)Math.Round(100 * Math.Max(l.EffectiveScaleX, l.EffectiveScaleY)),
            l.PositionX, l.PositionY, l.Rotation, l.Visible, l.IsOwnedBy(button.Command)))
    ];

    /// <summary>The layers of a state, or null when its label and icon already tell everything.</summary>
    private static IReadOnlyList<LayerSummary> DescribeOtherLayers(ButtonState key)
    {
        LayerBase label = TouchKeyLook.CaptionOf(key);
        LayerBase icon = TouchKeyLook.IconOf(key);
        return key.Layers?.Any(l => !l.Visible || (l != label && l != icon)) == true ? DescribeLayers(key) : null;
    }
}

[JsonConverter(typeof(JsonStringEnumConverter<LayerOperation>))]
public enum LayerOperation
{
    Add,
    Change,
    Move,
    Delete
}

/// <summary>Size in percent of the key, for a text the font size in pixels; X and Y in pixels from the centre.
/// FromCommand marks a layer the command of the key draws.</summary>
public sealed record LayerSummary(int Layer, string Kind, string Name, string Text, string Icon, string Color, int Size, int X, int Y,
    double Rotation, bool Visible, bool FromCommand);
