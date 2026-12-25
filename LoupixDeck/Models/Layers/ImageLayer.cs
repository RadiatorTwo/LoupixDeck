using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using LoupixDeck.Utils;
using Newtonsoft.Json;
using SkiaSharp;

namespace LoupixDeck.Models.Layers;

/// <summary>
/// A layer that renders an image from the asset folder. The asset is referenced
/// by relative path; the actual bitmap is loaded lazily via the asset service
/// and cached in <see cref="CachedImage"/>.
/// </summary>
public partial class ImageLayer : LayerBase
{
    public const string Kind = "image";

    private SKBitmap _cachedImage;

    public string AssetRelativePath
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
            {
                _cachedImage = null;
                OnPropertyChanged(nameof(CachedImage));
            }
        }
    }

    /// <summary>
    /// Relative asset path of an animated source (GIF / animated WebP, or a video transcoded once at
    /// import) for this layer. <c>null</c> ⇒ a plain static image — so configs written before issue
    /// #121 deserialize unchanged and keep behaving exactly as before. When set, the central
    /// animation engine drives the layer by swapping the current frame into <see cref="CachedImage"/>,
    /// which the existing image draw path renders without any further change.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CachedImage))]
    [NotifyPropertyChangedFor(nameof(IsAnimated))]
    public partial string AnimatedAssetPath { get; set; }

    // The frame source changed: drop the cached frame and let the animation engine
    // (or the editor preview) repopulate it.
    partial void OnAnimatedAssetPathChanged(string value) => _cachedImage = null;


    /// <summary>True when this layer is driven by an animated source rather than a static image.</summary>
    [JsonIgnore]
    public bool IsAnimated => !string.IsNullOrEmpty(AnimatedAssetPath);

    /// <summary>
    /// Plays the animation only after a touch on the key that holds the layer, for
    /// <see cref="TouchLoopCount"/> loops; until then and afterwards the key shows the first frame.
    /// Off (the default, also for configs written before this existed) plays it all the time.
    /// Only touch keys honor it: on a side strip or the wheel the animation always runs.
    /// </summary>
    [ObservableProperty]
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public partial bool PlayOnTouch { get; set; }

    /// <summary>How many times a touch plays the animation when <see cref="PlayOnTouch"/> is set.</summary>
    [ObservableProperty]
    [DefaultValue(1)]
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public partial int TouchLoopCount { get; set; } = 1;

    /// <summary>
    /// Swaps the currently displayed animation frame into the backing field WITHOUT raising
    /// <see cref="LayerBase.OnPropertyChanged"/>. The animation engine renders and pushes the button
    /// itself, so firing the change here would double-push and churn the editor binding at frame rate.
    /// Frames are owned by <see cref="IAnimatedImageCache"/> (shared, reused across loops), so the
    /// layer only references them and never disposes them.
    /// </summary>
    public void SetAnimationFrame(SKBitmap frame)
    {
        _cachedImage = frame;
    }

    /// <summary>
    /// Crop window on the original image. <see cref="SerializableRect.Empty"/>
    /// means "use the full image".
    /// </summary>
    public SerializableRect SourceRect
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
                OnDisplaySizeChanged();
        }
    } = SerializableRect.Empty;

    [JsonIgnore]
    public SKBitmap CachedImage
    {
        get => _cachedImage;
        set
        {
            if (!SetProperty(ref _cachedImage, value)) return;
            OnDisplaySizeChanged();
        }
    }

    /// <summary>
    /// Stores the image a render resolved from <see cref="AssetRelativePath"/> after a load left
    /// <see cref="CachedImage"/> empty. The layer's content did not change — the render is drawing
    /// it right now — so unlike the setter this raises no <see cref="CachedImage"/> change, which
    /// re-entered the render and redrew and resent the key several more times (#456). Only the
    /// display size is reported, which the editor's size fields read and which never redraws.
    /// </summary>
    public void SetResolvedImage(SKBitmap image)
    {
        if (ReferenceEquals(_cachedImage, image)) return;
        _cachedImage = image;
        OnDisplaySizeChanged();
    }

    /// <summary>
    /// Source dimensions used for fitting: the crop window if set, otherwise the
    /// full cached bitmap. Null when neither is available yet.
    /// </summary>
    private (double Width, double Height)? GetSourceDimensions()
    {
        if (!SourceRect.IsEmpty && SourceRect.Width > 0 && SourceRect.Height > 0)
            return (SourceRect.Width, SourceRect.Height);

        if (CachedImage is { Width: > 0, Height: > 0 })
        {
            SKSizeI source = BitmapHelper.SourceSizeOf(CachedImage);
            return (source.Width, source.Height);
        }

        return null;
    }

    [JsonIgnore]
    public override double DisplayWidth
    {
        get
        {
            if (GetSourceDimensions() is not { } src) return 0;
            var fit = Math.Min(DeviceBaseSize / src.Width, DeviceBaseSize / src.Height);
            return src.Width * fit * EffectiveScaleX;
        }
        set
        {
            if (value <= 0 || GetSourceDimensions() is not { } src) return;
            var fit = Math.Min(DeviceBaseSize / src.Width, DeviceBaseSize / src.Height);
            var baseW = src.Width * fit;
            if (baseW <= 0) return;
            // Lock the current height first so editing width keeps height fixed.
            if (ScaleY <= 0) ScaleY = EffectiveScaleY;
            Scale = value / baseW;
        }
    }

    [JsonIgnore]
    public override double DisplayHeight
    {
        get
        {
            if (GetSourceDimensions() is not { } src) return 0;
            var fit = Math.Min(DeviceBaseSize / src.Width, DeviceBaseSize / src.Height);
            return src.Height * fit * EffectiveScaleY;
        }
        set
        {
            if (value <= 0 || GetSourceDimensions() is not { } src) return;
            var fit = Math.Min(DeviceBaseSize / src.Width, DeviceBaseSize / src.Height);
            var baseH = src.Height * fit;
            if (baseH <= 0) return;
            ScaleY = value / baseH;
        }
    }

    public override string LayerKind => Kind;
}
