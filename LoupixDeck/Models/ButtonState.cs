using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using LoupixDeck.Models.Layers;
using LoupixDeck.Utils;
using Newtonsoft.Json;

namespace LoupixDeck.Models;

/// <summary>
/// One named state of a stateful button. Owns all per-state data: the command sequence,
/// background color, haptic feedback, LED color, the ordered layer stack and the transition
/// applied after the command runs (Local mode). A button with a single state behaves exactly
/// like a pre-stateful button — the migration wraps every old button into one "Default" state.
/// </summary>
public partial class ButtonState : ObservableObject
{
    public ButtonState()
    {
        Id = Guid.NewGuid();
        _layers = new ObservableCollection<LayerBase>();
        AttachLayerHandlers(_layers);
        Transition = new StateTransition();
    }

    [ObservableProperty]
    public partial Guid Id { get; set; }

    [ObservableProperty]
    public partial string Name { get; set; } = "State";

    /// <summary>The &amp;&amp;-joined command sequence run when the button is pressed in this state.</summary>
    [ObservableProperty]
    public partial CommandBinding Command { get; set; }

    /// <summary>
    /// Command sequence run instead of <see cref="Command"/> while the fn layer is on.
    /// Null keeps the normal command. Omitted when null, so older buttons load unchanged.
    /// </summary>
    [ObservableProperty]
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    public partial CommandBinding FnCommand { get; set; }

    /// <summary>LED color for LED-capable buttons (SimpleButton). Ignored by touch buttons.</summary>
    [ObservableProperty]
    public partial Color LedColor { get; set; } = Colors.Black;

    // A LED color change is an appearance change for LED-capable buttons (SimpleButton), so bubble
    // it through Changed exactly like Layers/BackColor do for touch buttons.
    partial void OnLedColorChanged(Color value) => RaiseChanged();

    [ObservableProperty]
    public partial bool VibrationEnabled { get; set; }

    private byte _vibrationPattern;

    public byte VibrationPattern
    {
        get => _vibrationPattern == 0
            ? LoupedeckDevice.Constants.VibrationPattern.ShortLower
            : _vibrationPattern;
        set
        {
            if (value == _vibrationPattern) return;
            _vibrationPattern = value;
            OnPropertyChanged(nameof(VibrationPattern));
        }
    }

    [ObservableProperty]
    public partial StateTransition Transition { get; set; }

    /// <summary>Editor-only: 1-based position shown in the States list. Maintained by the editor.</summary>
    [JsonIgnore]
    [ObservableProperty]
    public partial int DisplayIndex { get; set; }

    /// <summary>Editor-only: whether this is the button's default state. Maintained by the editor.</summary>
    [JsonIgnore]
    [ObservableProperty]
    public partial bool IsDefault { get; set; }

    private Color _backColor = Colors.Black;

    public Color BackColor
    {
        get => _backColor;
        set
        {
            if (Equals(value, _backColor)) return;
            _backColor = value;
            OnPropertyChanged(nameof(BackColor));
            RaiseChanged();
        }
    }

    private bool _backgroundEnabled;

    /// <summary>
    /// Whether <see cref="BackColor"/> is painted. When on, the color covers everything below the
    /// layers — including the page wallpaper, which used to win unconditionally. Off leaves the key
    /// bare: the wallpaper shows through, or plain black when the page has none.
    /// Defaults to off, which is how every button behaved before this existed.
    /// </summary>
    public bool BackgroundEnabled
    {
        get => _backgroundEnabled;
        set
        {
            if (_backgroundEnabled == value) return;
            _backgroundEnabled = value;
            OnPropertyChanged(nameof(BackgroundEnabled));
            RaiseChanged();
        }
    }

    private ObservableCollection<LayerBase> _layers;

    public ObservableCollection<LayerBase> Layers
    {
        get => _layers;
        set
        {
            if (ReferenceEquals(_layers, value)) return;
            DetachLayerHandlers(_layers);
            _layers = value ?? new ObservableCollection<LayerBase>();
            AttachLayerHandlers(_layers);
            OnPropertyChanged(nameof(Layers));
            RaiseChanged();
        }
    }

    /// <summary>
    /// Raised whenever this state's rendered appearance changes (a layer was added/removed,
    /// a layer property changed, or the background color changed). The owning button subscribes
    /// to the active state's <see cref="Changed"/> to re-emit its own refresh.
    /// </summary>
    public event EventHandler Changed;

    private void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);

    // The layers Layer_PropertyChanged is attached to. Kept apart from the collection because a
    // Clear() reports no removed items, so the handlers on the cleared layers could not be found
    // from the change event, and those layers kept repainting the button.
    private readonly HashSet<LayerBase> _wiredLayers = new(ReferenceEqualityComparer.Instance);

    private void AttachLayerHandlers(ObservableCollection<LayerBase> layers)
    {
        if (layers == null) return;
        layers.CollectionChanged += Layers_CollectionChanged;
        SyncLayerHandlers();
    }

    private void DetachLayerHandlers(ObservableCollection<LayerBase> layers)
    {
        if (layers == null) return;
        layers.CollectionChanged -= Layers_CollectionChanged;
        foreach (var layer in _wiredLayers)
            layer.PropertyChanged -= Layer_PropertyChanged;
        _wiredLayers.Clear();
    }

    private void Layers_CollectionChanged(object sender, NotifyCollectionChangedEventArgs e)
    {
        SyncLayerHandlers();
        RaiseChanged();
    }

    /// <summary>Attaches Layer_PropertyChanged exactly once to every layer in the collection and
    /// detaches it from every layer that left it.</summary>
    private void SyncLayerHandlers()
    {
        var current = new HashSet<LayerBase>(ReferenceEqualityComparer.Instance);
        if (_layers != null)
        {
            foreach (var layer in _layers)
            {
                if (layer != null) current.Add(layer);
            }
        }

        foreach (var layer in _wiredLayers.Where(l => !current.Contains(l)).ToList())
        {
            layer.PropertyChanged -= Layer_PropertyChanged;
            _wiredLayers.Remove(layer);
        }

        foreach (var layer in current)
        {
            if (_wiredLayers.Add(layer))
                layer.PropertyChanged += Layer_PropertyChanged;
        }
    }

    /// <summary>
    /// Layer properties that never change how the layer is drawn on their own: projections
    /// raised alongside the property they derive from (which triggers the redraw itself),
    /// or editor-only values. Forwarding them would redraw the key once per notification,
    /// e.g. five times for a single <see cref="LayerBase.Scale"/> change.
    /// </summary>
    private static readonly HashSet<string> NonRenderLayerProperties =
    [
        nameof(LayerBase.Name),
        nameof(LayerBase.IsCommandOwned),
        nameof(LayerBase.EffectiveScaleX),
        nameof(LayerBase.EffectiveScaleY),
        nameof(LayerBase.DisplayWidth),
        nameof(LayerBase.DisplayHeight),
        nameof(ImageLayer.IsAnimated),
        nameof(SymbolLayer.Glyph),
        nameof(SymbolLayer.IsImageIcon),
        nameof(SymbolLayer.IsTintable),
        nameof(SymbolLayer.IconPreview),
        nameof(TextLayer.IsDynamicText),
        nameof(TextLayer.IsCommandText),
    ];

    private void Layer_PropertyChanged(object sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != null && NonRenderLayerProperties.Contains(e.PropertyName)) return;
        RaiseChanged();
    }

    /// <summary>
    /// Re-attaches per-layer PropertyChanged handlers after JSON deserialization, since the
    /// layers are constructed by <see cref="LayerJsonConverter"/> and bypass the collection setter.
    /// </summary>
    public void RewireLayerHandlers() => SyncLayerHandlers();

    /// <summary>
    /// Returns the plugin-managed <see cref="PluginLayer"/> bound to <paramref name="ownerKey"/>,
    /// creating one (appended on top) if none exists.
    /// </summary>
    public PluginLayer GetOrCreatePluginLayer(string ownerKey, string commandName)
    {
        foreach (var layer in Layers)
        {
            if (layer is PluginLayer plugin &&
                string.Equals(plugin.OwnerKey, ownerKey, StringComparison.Ordinal))
            {
                return plugin;
            }
        }

        var created = new PluginLayer
        {
            Name = string.IsNullOrEmpty(commandName) ? "Plugin" : commandName,
            OwnerKey = ownerKey,
            CommandName = commandName,
            OwnerCreated = true
        };
        Layers.Add(created);
        return created;
    }

    /// <summary>
    /// Returns the command-owned <see cref="TextLayer"/> bound to <paramref name="ownerKey"/>,
    /// adopting the existing primary text layer or creating one if the state has none.
    /// </summary>
    public TextLayer GetOrAdoptOwnedTextLayer(string ownerKey, string commandName)
    {
        TextLayer firstUntagged = null;
        foreach (var layer in Layers)
        {
            if (layer is not TextLayer text) continue;
            if (string.Equals(text.OwnerKey, ownerKey, StringComparison.Ordinal))
                return text;
            firstUntagged ??= string.IsNullOrEmpty(text.OwnerKey) ? text : null;
        }

        if (firstUntagged != null)
        {
            firstUntagged.OwnerKey = ownerKey;
            firstUntagged.CommandName = commandName;
            return firstUntagged;
        }

        var created = new TextLayer
        {
            FontFamily = TextFontSettings.DefaultFamily,
            Name = string.IsNullOrEmpty(commandName) ? "Text" : commandName,
            // 0 means "fill the device's key", which is what a fixed 90 used to mean.
            BoxWidth = 0,
            BoxHeight = 0,
            OwnerCreated = true,
            OwnerKey = ownerKey,
            CommandName = commandName
        };
        Layers.Add(created);
        return created;
    }
}
