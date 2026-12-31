using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text.Json.Serialization;
using Avalonia.Media;
using LoupixDeck.Models;
using LoupixDeck.Models.Layers;
using LoupixDeck.Registry;
using LoupixDeck.Services.Actions;
using LoupixDeck.Services.Animation;
using LoupixDeck.Utils;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Newtonsoft.Json.Linq;
using SkiaSharp;

namespace LoupixDeck.Services.Mcp;

/// <summary>The single layers of a key or a side strip, for what set_button does not reach, such as pictures.</summary>
public sealed partial class DeckTools
{
    [McpServerTool(Name = "edit_layer", Destructive = true, OpenWorld = false)]
    [Description("Adds, changes, reorders or deletes one layer of a touch key, or of a side strip that shows tap zones, and saves it. " +
                 "The command stays. Use it for pictures, animations, fonts, outlines, gradients, shadows and keys with several icons or texts. Layers are drawn from " +
                 "number 1 up. Returns the layers of the state. For several edits use edit_layers.")]
    public Task<IReadOnlyList<LayerSummary>> EditLayer(
        [Description("Add, Change, Move or Delete.")] LayerOperation operation,
        [Description("Key number, from 1. Omit for a strip.")] int? key = null,
        [Description("Left or Right strip, instead of key.")] DeckSide? strip = null,
        [Description("Number of the layer. For Add, where to put it; omit for the top.")] int? layer = null,
        [Description("Id of the layer, instead of its number. It stays the same when layers move.")] string layerId = null,
        [Description("For Move: the new number of the layer.")] int? to = null,
        [Description("Full path of an image on the computer LoupixDeck runs on. It is copied. Add takes one of image, animation, icon and text.")] string image = null,
        [Description("Full path of a GIF, an animated WebP or a video on the computer LoupixDeck runs on, for a picture that moves. It is copied. Of a video the first 10 seconds are kept, and it needs ffmpeg.")] string animation = null,
        [Description("Icon id from search_icons.")] string icon = null,
        [Description("Text of a text layer.")] string text = null,
        [Description("Colour of an icon or text.")] string color = null,
        [Description("Colour of the outline of an icon or text. Empty removes it.")] string outline = null,
        [Description("Width of the outline of an icon in pixels, 0.5 to 20.")] double? outlineWidth = null,
        [Description("Second colour of an icon, which then runs from color to this one. Empty removes the gradient.")] string gradientTo = null,
        [Description("Direction of the gradient in degrees: 0 runs left to right, 90 top to bottom.")] double? gradientAngle = null,
        [Description("Colour of the shadow of an icon. Empty removes it. With shadowX and shadowY 0 it is a glow.")] string shadow = null,
        [Description("How soft the shadow is, 0 to 20. 0 is sharp.")] double? shadowBlur = null,
        [Description("Pixels the shadow lies to the right, -20 to 20.")] int? shadowX = null,
        [Description("Pixels the shadow lies below, -20 to 20.")] int? shadowY = null,
        [Description("Font of a text, as installed on the computer LoupixDeck runs on. Empty for the default.")] string font = null,
        [Description("Bold text.")] bool? bold = null,
        [Description("Italic text.")] bool? italic = null,
        [Description("False puts a text at the top left of its box instead of the middle; x and y then count from the top left corner.")] bool? centered = null,
        [Description("Width in pixels of the box a text is laid out in and wrapped at, 10 to 400.")] int? boxWidth = null,
        [Description("Height of that box in pixels, 10 to 400.")] int? boxHeight = null,
        [Description("Longer side in percent of the key; for a text the font size in pixels.")] int? size = null,
        [Description("Pixels right of the centre; negative is left.")] int? x = null,
        [Description("Pixels below the centre; negative is above.")] int? y = null,
        [Description("Rotation in degrees.")] double? rotation = null,
        [Description("False hides the layer without deleting it.")] bool? visible = null,
        [Description("Name of the layer in the editor. Omit to have it named after its content.")] string name = null,
        [Description("For an animated image on a key: play it only after a touch, and show its first frame otherwise. False plays it all the time.")] bool? playOnTouch = null,
        [Description("How often a touch plays the animation, 1 to 999.")] int? loops = null,
        [Description("Where a text comes from: Static for its own text, DialValue for the value the command of the key or of the dial beside the strip reports, ValueDetail for the second line of that value, on a strip also DialLabel for the name of the dial. Anything but Static shows nothing while there is no value.")] string textSource = null,
        [Description("Page number, for a strip the dial page. Omit for the page shown.")] int? page = null,
        [Description("Folder of a key, by name or id.")] string folder = null,
        [Description("Name of the state to edit, when there are several. Omit for the state shown; * for all.")] string state = null,
        [Description(WorkspaceHint)] string workspace = null,
        [Description("Device id from list_devices. Omit for the main deck.")] string device = null) => OnUi<IReadOnlyList<LayerSummary>>(async () =>
    {
        Deck deck = OpenForEditing(device, workspace);
        LayerEdit edit = new()
        {
            Operation = operation, Key = key, Strip = strip, Layer = layer, LayerId = layerId, To = to, Image = image, Animation = animation,
            Icon = icon, Text = text,
            Color = color, Outline = outline, Font = font, Bold = bold, Italic = italic, Size = size, X = x, Y = y, Rotation = rotation,
            Visible = visible, State = state, OutlineWidth = outlineWidth, GradientTo = gradientTo, GradientAngle = gradientAngle,
            Shadow = shadow, ShadowBlur = shadowBlur, ShadowX = shadowX, ShadowY = shadowY, Name = name,
            PlayOnTouch = playOnTouch, Loops = loops, TextSource = textSource, Centered = centered, BoxWidth = boxWidth, BoxHeight = boxHeight
        };
        List<EditedLayer> edited = ApplyLayerEdits(deck, [edit], strip == null ? page : null, folder, strip == null ? null : page,
            await ImportAnimations(deck, [edit]));
        await Save(deck);
        return DescribeLayers(edited[0].State);
    });

    [McpServerTool(Name = "edit_layers", Destructive = true, OpenWorld = false)]
    [Description("Makes several edits like edit_layer, on keys of one page and on side strips, saved together as one undo step. They are made in " +
                 "the given order, so prefer layerId over numbers. If one is refused, none is made. Returns the added and changed layers.")]
    public Task<IReadOnlyList<LayerEditResult>> EditLayers(
        [Description("The edits, in order.")] IReadOnlyList<LayerEdit> edits,
        [Description("Page number of the keys. Omit for the page shown.")] int? page = null,
        [Description("Folder of the keys, by name or id.")] string folder = null,
        [Description("Dial page of the strips. Omit for the one shown.")] int? dialPage = null,
        [Description(WorkspaceHint)] string workspace = null,
        [Description("Device id from list_devices. Omit for the main deck.")] string device = null) => OnUi<IReadOnlyList<LayerEditResult>>(async () =>
    {
        if (edits is not { Count: > 0 } || edits.Any(static e => e == null))
            throw new McpException("Give at least one edit.");

        Deck deck = OpenForEditing(device, workspace);
        List<EditedLayer> edited = ApplyLayerEdits(deck, edits, page, folder, dialPage, await ImportAnimations(deck, edits));
        await Save(deck);
        return
        [
            .. edited.GroupBy(static e => e.State).Select(g => new LayerEditResult(g.First().Edit.Key, g.First().Edit.Strip?.ToString(),
                g.First().Target.States.Count > 1 ? g.Key.Name : null,
                [.. DescribeLayers(g.Key).Where((_, i) => g.Any(e => ReferenceEquals(e.Layer, g.Key.Layers[i])))]))
        ];
    });

    [McpServerTool(Name = "copy_look", Destructive = true, OpenWorld = false)]
    [Description("Gives touch keys the look of another key: its layers and background. Their commands and what those draw stay, their other " +
                 "layers are replaced. Also copies between the states of one key. Saved as one undo step.")]
    public Task<string> CopyLook(
        [Description("Number of the key to copy from.")] int key,
        [Description("Numbers of the keys to change. May include the key itself, for its other states.")] IReadOnlyList<int> toKeys,
        [Description("State to copy from. Omit for the state shown.")] string state = null,
        [Description("State to change. Omit for the state shown; * for all.")] string toState = null,
        [Description("Page number. Omit for the page shown.")] int? page = null,
        [Description("Page of the keys to change. Omit for the same page.")] int? toPage = null,
        [Description("Folder of the key to copy from, by name or id.")] string folder = null,
        [Description("Folder of the keys to change. Omit for the same folder; empty for a touch page.")] string toFolder = null,
        [Description(WorkspaceHint)] string workspace = null,
        [Description(ToWorkspaceHint)] string toWorkspace = null,
        [Description("Device id from list_devices. Omit for the main deck.")] string device = null) => OnUi(async () =>
    {
        if (toKeys is not { Count: > 0 })
            throw new McpException("Give at least one key to change.");

        Deck from = OpenForEditing(device, workspace);
        Deck deck = OpenTarget(from, device, toWorkspace);
        TouchButtonPage fromPage = FindPage(from, page, folder, forEditing: false);
        TouchButtonPage otherPage = deck != from ? FindPage(deck, toPage, toFolder)
            : toPage == null && toFolder == null && folder == null ? fromPage : FindPage(deck, toPage ?? (toFolder == null ? page : null), toFolder ?? folder);
        ButtonState source = StateOf(FindKey(from, fromPage, key), state);
        List<ButtonState> targets = [.. toKeys.Distinct().SelectMany(k => StatesOf(FindKey(deck, otherPage, k), toState)).Where(s => s != source)];
        if (targets.Count == 0)
            throw new McpException("The key would only get its own look.");

        List<string> own = [.. source.Layers.Where(static l => !l.IsCommandOwned).Select(static l => JObject.FromObject(l, ButtonSnapshot.Serializer).ToString())];
        foreach (ButtonState target in targets)
        {
            List<LayerBase> old = [.. target.Layers.Where(static l => !l.IsCommandOwned)];
            int at = old.Count > 0 ? target.Layers.IndexOf(old[0]) : 0;
            foreach (LayerBase layer in old)
                target.Layers.Remove(layer);
            foreach (string json in own)
            {
                LayerBase copy = JObject.Parse(json).ToObject<LayerBase>(ButtonSnapshot.Serializer);
                copy.Id = Guid.NewGuid();
                target.Layers.Insert(at++, copy);
            }

            (target.BackColor, target.BackgroundEnabled) = (source.BackColor, source.BackgroundEnabled);
            target.RewireLayerHandlers();
        }

        await Save(deck);
        return $"Copied to {targets.Count} {(targets.Count == 1 ? "state" : "states")} of {toKeys.Distinct().Count()} {(toKeys.Distinct().Count() == 1 ? "key" : "keys")}.";
    });

    // ───────── Helpers ─────────

    private const int MaxLayerSize = 500;

    /// <summary>An animation in the asset store, and its first frame for a layer that does not play yet.</summary>
    private sealed record AnimationClip(string Asset, SKBitmap FirstFrame);

    /// <summary>One layer after an edit; Layer is null for a deleted one.</summary>
    private sealed record EditedLayer(LayerEdit Edit, TouchButton Target, ButtonState State, LayerBase Layer);

    /// <summary>Makes all edits or none.</summary>
    private static List<EditedLayer> ApplyLayerEdits(Deck deck, IReadOnlyList<LayerEdit> edits, int? page, string folder, int? dialPage,
        Dictionary<LayerEdit, AnimationClip> clips)
    {
        DeviceGeometry geometry = deck.Host.Controller.Config.Geometry;
        TouchButtonPage keys = edits.Any(static e => e.Key != null) ? FindPage(deck, page, folder) : null;
        Dictionary<TouchButton, string> before = [];
        List<EditedLayer> edited = [];
        int number = 0;
        try
        {
            foreach (LayerEdit edit in edits)
            {
                number++;
                if ((edit.Key == null) == (edit.Strip == null))
                    throw new McpException("Give either key or strip.");
                TouchButton target = edit.Strip is { } side
                    ? FindStripPage(deck, side, dialPage).StripCanvas ?? throw new McpException("This strip has no drawing yet. Use set_strip_mode TapZones first.")
                    : FindKey(deck, keys, edit.Key.Value);
                IReadOnlyList<ButtonState> states = StatesOf(target, edit.State);
                if (edit.LayerId != null && states.Count > 1)
                    throw new McpException("A layerId is for one state. Give the number for all states, or copy a finished state with copy_look.");
                if (edits.Count > 1 || states.Count > 1)
                    before.TryAdd(target, ButtonSnapshot.Capture(target));

                foreach (ButtonState state in states)
                {
                    edited.Add(new EditedLayer(edit, target, state, ApplyLayerEdit(deck.Host, edit, state,
                        edit.Strip != null ? geometry.StripWidth : geometry.KeySize, edit.Strip != null ? geometry.PanelHeight : geometry.KeySize,
                        clips.GetValueOrDefault(edit))));
                    state.RewireLayerHandlers();
                }
            }
        }
        catch (Exception ex)
        {
            foreach ((TouchButton target, string content) in before)
            {
                Guid shown = target.ActiveStateId;
                ButtonSnapshot.Apply(content, target);
                target.SetActiveState(shown);
            }

            if (before.Count > 0)
                deck.Host.Provider.GetRequiredService<IDynamicTextManager>().Rescan();
            if (edits.Count > 1 && ex is McpException)
                throw new McpException($"Edit {number}: {ex.Message} Nothing was changed.");
            throw;
        }

        return edited;
    }

    /// <summary>
    /// Copies the animations of the edits into the asset store before any edit is made: converting a video takes
    /// a while, and meanwhile the user may change the deck.
    /// </summary>
    private async Task<Dictionary<LayerEdit, AnimationClip>> ImportAnimations(Deck deck, IReadOnlyList<LayerEdit> edits)
    {
        Dictionary<LayerEdit, AnimationClip> clips = new(ReferenceEqualityComparer.Instance);
        List<LayerEdit> moving = [.. edits.Where(static e => e.Animation != null && e.Operation is LayerOperation.Add or LayerOperation.Change)];
        if (moving.Count == 0)
            return clips;

        IAnimatedImageImporter importer = deck.Host.Provider.GetRequiredService<IAnimatedImageImporter>();
        IAnimatedImageCache cache = deck.Host.Provider.GetRequiredService<IAnimatedImageCache>();
        foreach (LayerEdit edit in moving)
            EnsureAnimation(importer, edit.Animation);

        DeviceGeometry geometry = deck.Host.Controller.Config.Geometry;
        Dictionary<(string Path, bool Strip), AnimationClip> imported = [];
        foreach (LayerEdit edit in moving)
        {
            // A video is fitted to the screen it is for; a strip keeps its full height.
            (string Path, bool Strip) source = (edit.Animation, edit.Strip != null);
            if (!imported.TryGetValue(source, out AnimationClip clip))
            {
                (int width, int height) = source.Strip ? (geometry.StripWidth, geometry.PanelHeight) : (geometry.KeySize, geometry.KeySize);
                string asset = await Task.Run(() => importer.ImportAsync(source.Path, width, height, source.Strip));
                McpCalls.Cancellation.ThrowIfCancellationRequested();
                DecodedAnimation decoded = string.IsNullOrEmpty(asset) ? null : await Task.Run(() => cache.Get(asset));
                if (decoded == null)
                    throw new McpException($"The animation '{Path.GetFileName(source.Path)}' could not be read. Nothing was changed.");
                if (decoded.Frames.Length < 2)
                    throw new McpException($"'{Path.GetFileName(source.Path)}' holds a single picture. Give it as image. Nothing was changed.");
                imported[source] = clip = new AnimationClip(asset, decoded.Frames[0]);
            }

            clips[edit] = clip;
        }

        EnsureNoDialog();
        EnsureRunning(deck.Host);
        if (!deck.Exists)
            throw new McpException("The workspace is gone. Nothing was changed.");
        return clips;
    }

    private static void EnsureAnimation(IAnimatedImageImporter importer, string path)
    {
        EnsureLocalPath(path);
        string extension = Path.GetExtension(path);
        bool video = importer.VideoExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(path) || (!video && !importer.AnimatedImageExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase)))
            throw new McpException("There is no such animation file. It has to be one of: " +
                                   $"{string.Join(' ', importer.AnimatedImageExtensions.Concat(importer.VideoExtensions))}.");
        if (!video)
            return;

        // Linux allows it in names, but the path goes to ffmpeg in quotes.
        if (path.Contains('"'))
            throw new McpException("The path of a video must not contain quotation marks.");
        if (!importer.IsVideoImportAvailable)
            throw new McpException("Videos need ffmpeg. The user can install it in LoupixDeck under Settings, Screensaver.");
    }

    private static LayerBase ApplyLayerEdit(DeviceHost host, LayerEdit edit, ButtonState edited, int width, int height, AnimationClip clip)
    {
        ObservableCollection<LayerBase> layers = edited.Layers;
        bool styles = edit.Image != null || edit.Animation != null || edit.Icon != null || edit.Text != null || edit.Color != null || edit.Outline != null || edit.Font != null
                      || edit.Bold != null || edit.Italic != null || edit.Size != null || edit.X != null || edit.Y != null
                      || edit.Rotation != null || edit.Visible != null || edit.OutlineWidth != null || edit.GradientTo != null
                      || edit.GradientAngle != null || edit.Shadow != null || edit.ShadowBlur != null || edit.ShadowX != null || edit.ShadowY != null
                      || edit.Name != null || edit.PlayOnTouch != null || edit.Loops != null || edit.TextSource != null
                      || edit.Centered != null || edit.BoxWidth != null || edit.BoxHeight != null;
        if (edit.Operation is LayerOperation.Move or LayerOperation.Delete ? styles : !styles)
            throw new McpException(styles ? $"{edit.Operation} does not take a new look." : "Nothing to change was given.");
        if (edit.Operation != LayerOperation.Move && edit.To != null)
            throw new McpException("to is only for Move.");

        int? layer = edit.Layer;
        if (edit.LayerId != null)
        {
            if (layer != null || edit.Operation == LayerOperation.Add)
                throw new McpException(layer != null ? "Give either layer or layerId." : "Add takes layer, the number of the new layer.");
            layer = layers.ToList().FindIndex(l => IdOf(l).Equals(edit.LayerId.Trim(), StringComparison.OrdinalIgnoreCase)) + 1;
            if (layer == 0)
                throw new McpException($"There is no layer '{edit.LayerId}' in this state. See get_layout.");
        }

        EnsureRange(layer, 1, edit.Operation == LayerOperation.Add ? layers.Count + 1 : layers.Count, "layer");
        if (edit.Operation != LayerOperation.Add && layer == null)
            throw new McpException("Give layerId or the number of the layer. See get_layout.");

        LayerBase chosen = edit.Operation == LayerOperation.Add ? null : layers[layer.Value - 1];
        switch (edit.Operation)
        {
            case LayerOperation.Add:
                if ((edit.Image != null ? 1 : 0) + (edit.Animation != null ? 1 : 0) + (edit.Icon != null ? 1 : 0) + (edit.Text != null ? 1 : 0) != 1)
                    throw new McpException("Give one of image, animation, icon and text.");
                chosen = (edit.Image ?? edit.Animation) != null ? new ImageLayer() : edit.Icon != null ? new SymbolLayer()
                    : new TextLayer { BoxWidth = width, FontFamily = TextFontSettings.DefaultFamily };
                // The defaults may turn on the gradient, shadow or outline that the edit only adjusts.
                LayerDefaults.ApplyIconStyle(chosen as SymbolLayer);
                CheckLook(chosen);
                switch (chosen)
                {
                    case SymbolLayer symbol:
                        symbol.SymbolId = edit.Icon;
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

                chosen.Name = ButtonTemplateService.UniqueLayerName(layers,
                    (edit.Image ?? edit.Animation) is { } file ? Path.GetFileNameWithoutExtension(file) : edit.Icon ?? edit.Text);
                if (!string.IsNullOrWhiteSpace(edit.Name))
                    chosen.Name = edit.Name.Trim();
                ApplyLook(chosen);
                // A clip for a strip is stored at the height of the strip and fills it; the strip cuts off what is too wide.
                if (clip != null && edit.Strip != null && edit.Size == null && chosen is ImageLayer tall)
                    FillHeight(tall, clip.FirstFrame, width, height);
                layers.Insert((layer ?? layers.Count + 1) - 1, chosen);
                return chosen;
            case LayerOperation.Change:
                CheckLook(chosen);
                ApplyLook(chosen);
                // The old name tells what the old picture was.
                if ((edit.Image ?? edit.Animation) is { } changed)
                    chosen.Name = ButtonTemplateService.UniqueLayerName([.. layers.Where(l => l != chosen)], Path.GetFileNameWithoutExtension(changed));
                if (!string.IsNullOrWhiteSpace(edit.Name))
                    chosen.Name = edit.Name.Trim();
                return chosen;
            case LayerOperation.Move:
                EnsureRange(edit.To ?? throw new McpException("Give to, the new number."), 1, layers.Count, "to");
                layers.Move(layer.Value - 1, edit.To.Value - 1);
                return chosen;
            default:
                if (chosen.IsOwnedBy(edited.Command))
                    throw new McpException("The command of this key draws this layer and would bring it back. Hide it with Change and visible false.");
                layers.Remove(chosen);
                return null;
        }

        // Everything is checked before the first change.
        void CheckLook(LayerBase subject)
        {
            if (edit.Image != null && edit.Animation != null)
                throw new McpException("Give either image or animation.");
            if ((edit.Image ?? edit.Animation) != null && subject is not ImageLayer || edit.Icon != null && subject is not SymbolLayer || edit.Text != null && subject is not TextLayer)
                throw new McpException($"This is a layer of the kind '{subject.LayerKind}'. Delete it and add a new one instead.");
            if (edit.Color != null && subject is not (SymbolLayer { IsTintable: true } or TextLayer))
                throw new McpException("Only icons and texts have a colour.");
            if (edit.Outline != null && subject is not (SymbolLayer or TextLayer))
                throw new McpException("Only icons and texts have an outline.");
            if ((edit.Font != null || edit.Bold != null || edit.Italic != null) && subject is not TextLayer)
                throw new McpException("Only texts have a font.");
            if ((edit.GradientTo != null || edit.GradientAngle != null) && subject is not SymbolLayer { IsTintable: true })
                throw new McpException("Only icons have a gradient.");
            if ((edit.Shadow != null || edit.ShadowBlur != null || edit.ShadowX != null || edit.ShadowY != null) && subject is not SymbolLayer)
                throw new McpException("Only icons have a shadow.");
            if (edit.OutlineWidth != null && subject is not SymbolLayer)
                throw new McpException("Only the outline of an icon has a width.");
            if (subject is SymbolLayer icon)
            {
                if (edit.GradientAngle != null && string.IsNullOrEmpty(edit.GradientTo) && (edit.GradientTo != null || edit.Color != null || !icon.UseGradient))
                    throw new McpException("This icon has no gradient. Give gradientTo.");
                if ((edit.ShadowBlur ?? edit.ShadowX ?? edit.ShadowY) != null && string.IsNullOrEmpty(edit.Shadow) && (edit.Shadow != null || !icon.Shadow))
                    throw new McpException("This icon has no shadow. Give shadow, its colour.");
                if (edit.OutlineWidth != null && string.IsNullOrEmpty(edit.Outline) && (edit.Outline != null || !icon.Outlined))
                    throw new McpException("This icon has no outline. Give outline, its colour.");
            }

            ParseColor(edit.Color);
            if (!string.IsNullOrEmpty(edit.Outline))
                ParseColor(edit.Outline);
            if (!string.IsNullOrEmpty(edit.GradientTo))
                ParseColor(edit.GradientTo);
            if (!string.IsNullOrEmpty(edit.Shadow))
                ParseColor(edit.Shadow);
            if ((edit.PlayOnTouch != null || edit.Loops != null) && edit.Animation == null && (subject is not ImageLayer { IsAnimated: true } || edit.Image != null))
                throw new McpException("Only animated images play on a touch.");
            if (edit.Loops != null && !(edit.PlayOnTouch ?? (subject as ImageLayer)?.PlayOnTouch == true))
                throw new McpException("loops is for an image that plays on a touch. Give playOnTouch.");
            EnsureRange(edit.Loops, 1, 999, "loops");
            if (edit.TextSource != null && subject is not TextLayer)
                throw new McpException("Only texts have a textSource.");
            if ((edit.Centered != null || edit.BoxWidth != null || edit.BoxHeight != null) && subject is not TextLayer)
                throw new McpException("Only texts have a box.");
            EnsureRange(edit.BoxWidth, 10, 400, "boxWidth");
            EnsureRange(edit.BoxHeight, 10, 400, "boxHeight");
            if (edit.TextSource != null)
            {
                TextSource source = Parse<TextSource>(edit.TextSource, "textSource");
                // A command as the source is put there by the command of the key.
                if (source == TextSource.Command)
                    throw new McpException("Command cannot be set. Put a command of the group Dynamic Text on the key instead; see list_commands.");
                if (source == TextSource.DialLabel && edit.Strip == null)
                    throw new McpException("DialLabel is for a strip. A key has no dial.");
            }
            EnsureRange(edit.OutlineWidth, 0.5, 20, "outlineWidth");
            EnsureRange(edit.GradientAngle, 0, 360, "gradientAngle");
            EnsureRange(edit.ShadowBlur, 0, 20, "shadowBlur");
            EnsureRange(edit.ShadowX, -20, 20, "shadowX");
            EnsureRange(edit.ShadowY, -20, 20, "shadowY");
            EnsureFont(edit.Font);
            if (edit.Icon != null && !TouchKeyLook.IsKnownIcon(edit.Icon))
                throw new McpException($"There is no icon '{edit.Icon}'. Use search_icons.");
            if (subject is TextLayer)
                EnsureRange(edit.Size, TouchKeyLook.MinTextSize, height, "size");
            else
                EnsureRange(edit.Size, TouchKeyLook.MinIconSize, MaxLayerSize, "size");
            EnsureRange(edit.X, -width, width, "x");
            EnsureRange(edit.Y, -height, height, "y");
            EnsureRange(edit.Rotation, -360, 360, "rotation");
            if (edit.Image != null)
                EnsureImage(edit.Image);
        }

        void ApplyLook(LayerBase subject)
        {
            switch (subject)
            {
                case ImageLayer picture when clip != null:
                    picture.AssetRelativePath = null;
                    picture.SourceRect = SerializableRect.Empty;
                    picture.AnimatedAssetPath = clip.Asset;
                    picture.CachedImage = clip.FirstFrame;
                    break;
                case ImageLayer picture when edit.Image != null:
                    IAssetService assets = host.Provider.GetRequiredService<IAssetService>();
                    string asset = assets.Import(edit.Image);
                    if (string.IsNullOrEmpty(asset))
                        throw new McpException("The image could not be copied.");
                    picture.AnimatedAssetPath = null;
                    picture.SourceRect = SerializableRect.Empty;
                    picture.AssetRelativePath = asset;
                    picture.CachedImage = assets.Load(asset);
                    break;
                case SymbolLayer symbol:
                    if (edit.Icon != null)
                    {
                        double before = Math.Max(symbol.EffectiveScaleX, symbol.EffectiveScaleY);
                        if (string.IsNullOrEmpty(symbol.Name) || symbol.Name == symbol.SymbolId)
                            symbol.Name = edit.Icon;
                        (symbol.IconAssetPath, symbol.IconSource, symbol.SymbolId) = (null, null, edit.Icon);
                        symbol.FitScaleToGlyph(before);
                    }

                    // The colour the icon has now is where a new gradient starts.
                    Color start = symbol.UseGradient ? symbol.GradientStartColor : symbol.Tint;
                    if (ParseColor(edit.Color) is { } tint)
                        (symbol.UseGradient, symbol.Tint, start) = (false, tint, tint);
                    if (edit.GradientTo is { Length: > 0 })
                        (symbol.UseGradient, symbol.GradientStartColor, symbol.GradientEndColor) = (true, start, ParseColor(edit.GradientTo).Value);
                    else if (edit.GradientTo != null)
                        (symbol.UseGradient, symbol.Tint) = (false, start);
                    symbol.GradientAngle = edit.GradientAngle ?? symbol.GradientAngle;
                    if (edit.Outline != null)
                        (symbol.Outlined, symbol.OutlineColor) = (edit.Outline.Length > 0, edit.Outline.Length > 0 ? ParseColor(edit.Outline).Value : symbol.OutlineColor);
                    symbol.OutlineWidth = edit.OutlineWidth ?? symbol.OutlineWidth;
                    if (edit.Shadow != null)
                        (symbol.Shadow, symbol.ShadowColor) = (edit.Shadow.Length > 0, edit.Shadow.Length > 0 ? ParseColor(edit.Shadow).Value : symbol.ShadowColor);
                    symbol.ShadowBlur = edit.ShadowBlur ?? symbol.ShadowBlur;
                    symbol.ShadowOffsetX = edit.ShadowX ?? symbol.ShadowOffsetX;
                    symbol.ShadowOffsetY = edit.ShadowY ?? symbol.ShadowOffsetY;
                    break;
                case TextLayer caption:
                    if (edit.Text != null)
                        (caption.TextSource, caption.Text) = (TextSource.Static, edit.Text);
                    if (edit.TextSource != null)
                        caption.TextSource = Parse<TextSource>(edit.TextSource, "textSource");
                    caption.TextColor = ParseColor(edit.Color) ?? caption.TextColor;
                    if (edit.Outline != null)
                        (caption.Outlined, caption.OutlineColor) = (edit.Outline.Length > 0, edit.Outline.Length > 0 ? ParseColor(edit.Outline).Value : caption.OutlineColor);
                    if (edit.Font != null)
                        caption.FontFamily = InstalledFonts.Find(edit.Font.Trim()).Family;
                    caption.Bold = edit.Bold ?? caption.Bold;
                    caption.Italic = edit.Italic ?? caption.Italic;
                    if (edit.Size is { } fontSize)
                    {
                        caption.TextSize = fontSize;
                        if (caption.BoxHeight > 0)
                            caption.BoxHeight = Math.Max(caption.BoxHeight, (int)Math.Ceiling(fontSize * TouchKeyLook.LineHeight));
                    }

                    caption.Centered = edit.Centered ?? caption.Centered;
                    caption.BoxWidth = edit.BoxWidth ?? caption.BoxWidth;
                    caption.BoxHeight = edit.BoxHeight ?? caption.BoxHeight;

                    break;
            }

            if (edit.Size is { } percent && subject is not TextLayer)
            {
                double factor = percent / 100.0 / Math.Max(subject.EffectiveScaleX, subject.EffectiveScaleY);
                (subject.Scale, subject.ScaleY) = (subject.EffectiveScaleX * factor, subject.EffectiveScaleY * factor);
            }

            if (subject is ImageLayer moving)
                (moving.PlayOnTouch, moving.TouchLoopCount) = (edit.PlayOnTouch ?? moving.PlayOnTouch, edit.Loops ?? moving.TouchLoopCount);

            subject.PositionX = edit.X ?? subject.PositionX;
            subject.PositionY = edit.Y ?? subject.PositionY;
            subject.Rotation = edit.Rotation ?? subject.Rotation;
            subject.Visible = edit.Visible ?? subject.Visible;
        }
    }

    /// <summary>Scales a picture that is fitted into a screen so that it is as high as the screen.</summary>
    private static void FillHeight(ImageLayer picture, SKBitmap frame, int width, int height)
    {
        SKSizeI source = BitmapHelper.SourceSizeOf(frame);
        if (source.Width <= 0 || source.Height <= 0)
            return;

        double fitted = source.Height * Math.Min((double)width / source.Width, (double)height / source.Height);
        if (fitted < height)
            (picture.Scale, picture.ScaleY) = (height / fitted, 0);
    }

    /// <summary>An unknown font would be drawn as another one without a word.</summary>
    private static void EnsureFont(string font)
    {
        if (string.IsNullOrWhiteSpace(font) || InstalledFonts.Choices.Any(c => string.Equals(c.Family, font.Trim(), StringComparison.OrdinalIgnoreCase)))
            return;

        string word = font.Trim().Split(' ')[0];
        List<string> installed = [.. InstalledFonts.Choices.Select(static c => c.Family).Where(static f => f != null)];
        List<string> similar = [.. installed.Where(f => f.Contains(word, StringComparison.OrdinalIgnoreCase))];
        throw new McpException($"The font '{font}' is not installed. {(similar.Count > 0 ? "Similar" : "Some that are")}: " +
                               $"{string.Join(", ", (similar.Count > 0 ? similar : installed).Take(30))}.");
    }

    /// <summary>Short, as it is only looked up within one state.</summary>
    private static string IdOf(LayerBase layer) => layer.Id.ToString("N")[..8];

    private static string FontOf(LayerBase layer) => layer is TextLayer { FontFamily.Length: > 0 } text ? text.FontFamily : null;

    private static string OutlineOf(LayerBase layer) => layer switch
    {
        TextLayer { Outlined: true } text => text.OutlineColor.ToString(),
        SymbolLayer { Outlined: true, OutlineWidth: > 0 } icon => icon.OutlineColor.ToString(),
        _ => null
    };

    private static IReadOnlyList<LayerSummary> DescribeLayers(ButtonState button) =>
    [
        .. (button?.Layers ?? []).Select((l, i) => new LayerSummary(i + 1, IdOf(l), l.LayerKind, l.Name, (l as TextLayer)?.Text,
            l is SymbolLayer { IsImageIcon: false } symbol ? symbol.SymbolId : null,
            l switch
            {
                TextLayer caption => caption.TextColor.ToString(),
                SymbolLayer { IsTintable: true } tinted => (tinted.UseGradient ? tinted.GradientStartColor : tinted.Tint).ToString(),
                _ => null
            },
            l is TextLayer sized ? sized.TextSize : (int)Math.Round(100 * Math.Max(l.EffectiveScaleX, l.EffectiveScaleY)),
            l.PositionX, l.PositionY, l.Rotation, l.Visible, l.IsOwnedBy(button.Command), FontOf(l), l is TextLayer { Bold: true } ? true : null,
            l is TextLayer { Italic: true } ? true : null, OutlineOf(l))
        {
            OutlineWidth = l is SymbolLayer { Outlined: true, OutlineWidth: > 0 } outlined ? outlined.OutlineWidth : null,
            GradientTo = l is SymbolLayer { IsTintable: true, UseGradient: true } shaded ? shaded.GradientEndColor.ToString() : null,
            GradientAngle = l is SymbolLayer { IsTintable: true, UseGradient: true } turned ? turned.GradientAngle : null,
            Shadow = l is SymbolLayer { Shadow: true } lit ? lit.ShadowColor.ToString() : null,
            ShadowBlur = l is SymbolLayer { Shadow: true } soft ? soft.ShadowBlur : null,
            ShadowX = l is SymbolLayer { Shadow: true } right ? right.ShadowOffsetX : null,
            ShadowY = l is SymbolLayer { Shadow: true } below ? below.ShadowOffsetY : null,
            TextSource = l is TextLayer { TextSource: not TextSource.Static } live ? live.TextSource.ToString() : null,
            Centered = l is TextLayer { Centered: false } ? false : null,
            BoxWidth = l is TextLayer { BoxWidth: > 0 } wide ? wide.BoxWidth : null,
            BoxHeight = l is TextLayer { BoxHeight: > 0 } high ? high.BoxHeight : null,
            Animated = l is ImageLayer { IsAnimated: true } ? true : null,
            PlayOnTouch = l is ImageLayer { IsAnimated: true, PlayOnTouch: true } ? true : null,
            Loops = l is ImageLayer { IsAnimated: true, PlayOnTouch: true } played ? played.TouchLoopCount : null
        })
    ];

    /// <summary>The layers of a state, or null when its label and icon already tell everything. A gradient or shadow
    /// of the icon is only told with its layer.</summary>
    private static IReadOnlyList<LayerSummary> DescribeOtherLayers(ButtonState key)
    {
        LayerBase label = TouchKeyLook.CaptionOf(key);
        LayerBase icon = TouchKeyLook.IconOf(key);
        return key.Layers?.Any(l => !l.Visible || (l != label && l != icon)
                                    || l is SymbolLayer { Shadow: true } or SymbolLayer { IsTintable: true, UseGradient: true }) == true
            ? DescribeLayers(key)
            : null;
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

/// <summary>One edit of an <c>edit_layers</c> call; the same options as <c>edit_layer</c>.</summary>
public sealed record LayerEdit
{
    [Description("Add, Change, Move or Delete.")]
    public required LayerOperation Operation { get; init; }

    [Description("Key number, from 1. Omit for a strip.")]
    public int? Key { get; init; }

    [Description("Left or Right strip, instead of key.")]
    public DeckSide? Strip { get; init; }

    [Description("Name of the state to edit, when there are several. Omit for the state shown; * for all.")]
    public string State { get; init; }

    [Description("Number of the layer. For Add, where to put it; omit for the top.")]
    public int? Layer { get; init; }

    [Description("Id of the layer, instead of its number.")]
    public string LayerId { get; init; }

    [Description("For Move: the new number of the layer.")]
    public int? To { get; init; }

    [Description("Full path of an image on the computer LoupixDeck runs on. Add takes one of image, animation, icon and text.")]
    public string Image { get; init; }

    [Description("Full path of a GIF, an animated WebP or a video on the computer LoupixDeck runs on, for a picture that moves. It is copied. Of a video the first 10 seconds are kept, and it needs ffmpeg.")]
    public string Animation { get; init; }

    [Description("Icon id from search_icons.")]
    public string Icon { get; init; }

    [Description("Text of a text layer.")]
    public string Text { get; init; }

    [Description("Colour of an icon or text.")]
    public string Color { get; init; }

    [Description("Colour of the outline of an icon or text. Empty removes it.")]
    public string Outline { get; init; }

    [Description("Width of the outline of an icon in pixels, 0.5 to 20.")]
    public double? OutlineWidth { get; init; }

    [Description("Second colour of an icon, which then runs from color to this one. Empty removes the gradient.")]
    public string GradientTo { get; init; }

    [Description("Direction of the gradient in degrees: 0 runs left to right, 90 top to bottom.")]
    public double? GradientAngle { get; init; }

    [Description("Colour of the shadow of an icon. Empty removes it. With shadowX and shadowY 0 it is a glow.")]
    public string Shadow { get; init; }

    [Description("How soft the shadow is, 0 to 20. 0 is sharp.")]
    public double? ShadowBlur { get; init; }

    [Description("Pixels the shadow lies to the right, -20 to 20.")]
    public int? ShadowX { get; init; }

    [Description("Pixels the shadow lies below, -20 to 20.")]
    public int? ShadowY { get; init; }

    [Description("Installed font of a text. Empty for the default.")]
    public string Font { get; init; }

    [Description("Bold text.")]
    public bool? Bold { get; init; }

    [Description("Italic text.")]
    public bool? Italic { get; init; }

    [Description("False puts a text at the top left of its box instead of the middle; x and y then count from the top left corner.")]
    public bool? Centered { get; init; }

    [Description("Width in pixels of the box a text is laid out in and wrapped at, 10 to 400.")]
    public int? BoxWidth { get; init; }

    [Description("Height of that box in pixels, 10 to 400.")]
    public int? BoxHeight { get; init; }

    [Description("Longer side in percent of the key; for a text the font size in pixels.")]
    public int? Size { get; init; }

    [Description("Pixels right of the centre; negative is left.")]
    public int? X { get; init; }

    [Description("Pixels below the centre; negative is above.")]
    public int? Y { get; init; }

    [Description("Rotation in degrees.")]
    public double? Rotation { get; init; }

    [Description("False hides the layer without deleting it.")]
    public bool? Visible { get; init; }

    [Description("Name of the layer in the editor. Omit to have it named after its content.")]
    public string Name { get; init; }

    [Description("For an animated image on a key: play it only after a touch, and show its first frame otherwise. False plays it all the time.")]
    public bool? PlayOnTouch { get; init; }

    [Description("How often a touch plays the animation, 1 to 999.")]
    public int? Loops { get; init; }

    [Description("Where a text comes from: Static for its own text, DialValue for the value the command of the key or of the dial beside the strip reports, ValueDetail for the second line of that value, on a strip also DialLabel for the name of the dial. Anything but Static shows nothing while there is no value.")]
    public string TextSource { get; init; }
}

/// <summary>The layers of one key or strip that were added or changed.</summary>
public sealed record LayerEditResult(int? Key, string Strip, string State, IReadOnlyList<LayerSummary> Layers);

/// <summary>Size in percent of the key, for a text the font size in pixels; X and Y in pixels from the centre.
/// Id stays the same when layers move. FromCommand marks a layer the command of the key draws. An icon with GradientTo
/// runs from Color to that colour. A text with a TextSource shows a live value instead of Text. A text is laid out in a box of BoxWidth and BoxHeight
/// pixels, or of the size of the key without them; with Centered false, X and Y are the top left corner of that box, counted from the top left of the key.
/// An Animated image plays all the time, or with PlayOnTouch after a touch, Loops times.</summary>
public sealed record LayerSummary(int Layer, string Id, string Kind, string Name, string Text, string Icon, string Color, int Size, int X, int Y,
    double Rotation, bool Visible, bool FromCommand, string Font = null, bool? Bold = null, bool? Italic = null, string Outline = null)
{
    public double? OutlineWidth { get; init; }
    public string GradientTo { get; init; }
    public double? GradientAngle { get; init; }
    public string Shadow { get; init; }
    public double? ShadowBlur { get; init; }
    public int? ShadowX { get; init; }
    public int? ShadowY { get; init; }
    public string TextSource { get; init; }
    public bool? Centered { get; init; }
    public int? BoxWidth { get; init; }
    public int? BoxHeight { get; init; }
    public bool? Animated { get; init; }
    public bool? PlayOnTouch { get; init; }
    public int? Loops { get; init; }
}
