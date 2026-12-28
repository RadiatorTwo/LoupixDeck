using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LoupixDeck.Services.RemoteDeck;
using LoupixDeck.ViewModels.Base;

namespace LoupixDeck.ViewModels.RemoteDeck;

/// <summary>One key of a desktop deck.</summary>
public sealed partial class DesktopKeyViewModel(int index) : ObservableObject
{
    public int Index { get; } = index;

    [ObservableProperty]
    public partial Bitmap Image { get; set; }
}

/// <summary>One dial of a desktop deck.</summary>
public sealed partial class DesktopDialViewModel(int index) : ObservableObject
{
    public int Index { get; } = index;

    [ObservableProperty]
    public partial string Label { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Text { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasValue))]
    public partial double? Value { get; set; }

    public bool HasValue => Value.HasValue;
}

/// <summary>One dot of the page indicator of a desktop deck.</summary>
public sealed partial class DesktopPageDotViewModel(int index) : ObservableObject
{
    public int Index { get; } = index;

    [ObservableProperty]
    public partial bool IsCurrent { get; set; }
}

/// <summary>
/// The window of a desktop deck: shows what its <see cref="DesktopDeckClient"/> holds and passes presses
/// and turns to it. Changes of the client arrive on its worker and are applied on the UI thread.
/// </summary>
public sealed partial class DesktopDeckViewModel : ViewModelBase, IDisposable
{
    private readonly IRemoteDeckService _service;
    private DesktopDeckClient _client;
    private readonly LatestOnly _refreshes;

    // Owned by the refresh worker, of which only one runs at a time: the client and the encoded image
    // per key and per layer it decoded last.
    private DesktopDeckClient _decodedFor;
    private byte[][] _decodedSources = [];
    private readonly byte[][] _decodedLayers = new byte[3][];
    private bool _disposed;
    private bool _loaded;
    private readonly bool _dockIsOnTop;

    /// <summary>A key with its margin in the window, before it is scaled.</summary>
    private const double KeyCellSize = 192;

    // UI thread: the size the window reported last, and the last page change it slid.
    private (int Width, int Height)? _screen;
    private long _seenSlide;

    /// <param name="service">The remote deck service.</param>
    /// <param name="id">The id of the deck.</param>
    /// <param name="client">What the deck shows.</param>
    /// <param name="canDock">Whether windows can be docked to an edge of the screen here. Otherwise the deck
    /// is free, and what is stored stays for a session in which they can.</param>
    /// <param name="canReserve">Whether a docked window can make room for itself here. Otherwise it lies over
    /// other windows, and what is stored stays, too.</param>
    /// <param name="dockIsOnTop">Whether a docked window is above the others without asking for it, and must not
    /// ask for it.</param>
    public DesktopDeckViewModel(IRemoteDeckService service, string id, DesktopDeckClient client, bool canDock, bool canReserve,
        bool dockIsOnTop)
    {
        _dockIsOnTop = dockIsOnTop;
        CanDock = canDock;
        CanReserve = canReserve;
        _service = service;
        _refreshes = new LatestOnly(DecodeChanged);
        Id = id;
        Title = service.Desktop.NameOf(id) ?? string.Empty;
        DesktopWindowState window = service.Desktop.WindowOf(id);
        Topmost = window.Topmost;
        Frameless = window.Frameless;
        Dock = canDock ? window.DockEdge : DeckDock.None;
        DockReserves = canReserve && window is { DockOverlay: false, DockAutoHide: false };
        DockAutoHide = window.DockAutoHide;
        _loaded = true;
        _service.Changed += OnServiceChanged;
        Attach(client);
    }

    /// <summary>The window should close.</summary>
    public event Action CloseRequested;

    public string Id { get; }

    public string Title { get; }

    public ObservableCollection<DesktopKeyViewModel> Keys { get; } = [];

    public ObservableCollection<DesktopDialViewModel> Dials { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FooterWidth))]
    public partial int Columns { get; set; } = 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FooterWidth))]
    public partial int Rows { get; set; } = 1;

    /// <summary>The space for the page dots and the dials below the keys. Below a tall deck they wrap at the
    /// width of its keys, because a single line would make the keys smaller.</summary>
    public double FooterWidth => Rows >= Columns * 2 ? Columns * KeyCellSize : double.PositiveInfinity;

    [ObservableProperty]
    public partial bool HasDials { get; set; }

    /// <summary>Opacity of the black layer over the deck: 0 at full brightness.</summary>
    [ObservableProperty]
    public partial double Dim { get; set; }

    /// <summary>Whether the deck is to stay above other windows.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWindowTopmost))]
    public partial bool Topmost { get; set; }

    /// <summary>Whether the window has to ask for that.</summary>
    public bool IsWindowTopmost => Topmost && !(IsDocked && _dockIsOnTop);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Decorations))]
    public partial bool Frameless { get; set; }

    /// <summary>Not <see cref="WindowDecorations.BorderOnly"/>, which leaves a grey bar at the top on Windows.
    /// The window resizes itself at its edges instead. A docked window never has a frame.</summary>
    public WindowDecorations Decorations => Frameless || IsDocked ? WindowDecorations.None : WindowDecorations.Full;

    public bool CanDock { get; }

    public bool CanReserve { get; }

    /// <summary>The edge of the screen the window is docked to.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDocked), nameof(IsWindowTopmost), nameof(Decorations), nameof(DockOff), nameof(DockTop), nameof(DockBottom),
        nameof(DockLeft), nameof(DockRight))]
    public partial DeckDock Dock { get; set; }

    public bool IsDocked => Dock != DeckDock.None;

    /// <summary>The docked window makes room for itself, so other windows end at it. Excludes
    /// <see cref="DockAutoHide"/>: choosing one ends the other. With neither, it lies over other windows.</summary>
    [ObservableProperty]
    public partial bool DockReserves { get; set; }

    /// <summary>The docked window hides until the pointer is at the edge of the screen.</summary>
    [ObservableProperty]
    public partial bool DockAutoHide { get; set; }

    // One per entry of the menu. An entry that loses its mark says nothing: another one got it.
    public bool DockOff { get => Dock == DeckDock.None; set => SetDock(DeckDock.None, value); }

    public bool DockTop { get => Dock == DeckDock.Top; set => SetDock(DeckDock.Top, value); }

    public bool DockBottom { get => Dock == DeckDock.Bottom; set => SetDock(DeckDock.Bottom, value); }

    public bool DockLeft { get => Dock == DeckDock.Left; set => SetDock(DeckDock.Left, value); }

    public bool DockRight { get => Dock == DeckDock.Right; set => SetDock(DeckDock.Right, value); }

    /// <summary>The picture behind everything, made by LoupixDeck in the size of the window.</summary>
    [ObservableProperty]
    public partial Bitmap Wallpaper { get; set; }

    /// <summary>Moving content over the wallpaper and behind the keys.</summary>
    [ObservableProperty]
    public partial Bitmap BackgroundFrame { get; set; }

    /// <summary>Moving content over everything, such as the screensaver.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCover))]
    public partial Bitmap Cover { get; set; }

    public bool HasCover => Cover != null;

    public ObservableCollection<DesktopPageDotViewModel> Pages { get; } = [];

    [ObservableProperty]
    public partial bool HasPages { get; set; }

    /// <summary>The keys about to be shown belong to another page: 1 for the next one, -1 for the
    /// previous one. Raised on the UI thread before the new keys are set.</summary>
    public event Action<int> SlideStarting;

    /// <summary>Shows another client, after the grid of the deck changed.</summary>
    public void Attach(DesktopDeckClient client)
    {
        if (_client != null)
            _client.Changed -= QueueRefresh;
        _client = client;
        _seenSlide = client.Slide.Number;
        _client.Changed += QueueRefresh;
        // A new client has told the host nothing yet, and gets no wallpaper before it does.
        if (_screen is { } screen)
            client.ReportScreen(screen.Width, screen.Height);
        QueueRefresh();
    }

    /// <summary>The window has this many pixels now.</summary>
    public void ReportScreen(int width, int height)
    {
        _screen = (width, height);
        _client.ReportScreen(width, height);
    }

    public void TurnPage(int turn) => _client.TurnPage(turn);

    /// <summary>Goes one page towards a dot of the page indicator.</summary>
    public void ShowPage(int index)
    {
        int current = Pages.FirstOrDefault(static dot => dot.IsCurrent)?.Index ?? index;
        if (index != current)
            _client.TurnPage(index > current ? 1 : -1);
    }

    public void Wake() => _client.Wake();

    public void Press(int key, bool down) => _client.Press(key, down);

    public void Turn(int dial, int steps)
    {
        if (steps != 0)
            _client.Turn(dial, steps);
    }

    public void PressDial(int dial, bool down) => _client.PressDial(dial, down);

    /// <summary>Stores where the window is, keeping how it behaves.</summary>
    public void SaveWindow(double x, double y, double width, double height) =>
        _service.SetDesktopWindow(Id, _service.Desktop.WindowOf(Id) with { X = x, Y = y, Width = width, Height = height });

    /// <summary>Stores how thick the docked window is, in screen pixels.</summary>
    public void SaveDockThickness(double thickness)
    {
        DesktopWindowState window = _service.Desktop.WindowOf(Id);
        _service.SetDesktopWindow(Id, Dock is DeckDock.Top or DeckDock.Bottom
            ? window with { DockHeight = thickness }
            : window with { DockWidth = thickness });
    }

    private void SetDock(DeckDock edge, bool chosen)
    {
        if (chosen)
            Dock = edge;
    }

    [RelayCommand]
    private void Close() => CloseRequested?.Invoke();

    partial void OnTopmostChanged(bool value)
    {
        if (_loaded)
            _service.SetDesktopWindow(Id, _service.Desktop.WindowOf(Id) with { Topmost = value });
    }

    partial void OnFramelessChanged(bool value)
    {
        if (_loaded)
            _service.SetDesktopWindow(Id, _service.Desktop.WindowOf(Id) with { Frameless = value });
    }

    partial void OnDockChanged(DeckDock value)
    {
        if (_loaded)
            _service.SetDesktopWindow(Id, _service.Desktop.WindowOf(Id) with { DockEdge = value });
    }

    partial void OnDockReservesChanged(bool value)
    {
        if (!_loaded)
            return;

        _service.SetDesktopWindow(Id, _service.Desktop.WindowOf(Id) with { DockOverlay = !value });
        if (value)
            DockAutoHide = false;
    }

    partial void OnDockAutoHideChanged(bool value)
    {
        if (!_loaded)
            return;

        DesktopWindowState window = _service.Desktop.WindowOf(Id) with { DockAutoHide = value };
        _service.SetDesktopWindow(Id, CanReserve ? window with { DockOverlay = !DockReserves } : window);
        if (value)
            DockReserves = false;
    }

    /// <summary>Follows a change made elsewhere, such as in the remote decks window.</summary>
    private void OnServiceChanged() => Dispatcher.UIThread.Post(() =>
    {
        if (_disposed)
            return;

        DesktopWindowState window = _service.Desktop.WindowOf(Id);
        _loaded = false;
        Topmost = window.Topmost;
        Frameless = window.Frameless;
        Dock = CanDock ? window.DockEdge : DeckDock.None;
        DockReserves = CanReserve && window is { DockOverlay: false, DockAutoHide: false };
        DockAutoHide = window.DockAutoHide;
        _loaded = true;
    });

    public void Dispose()
    {
        _disposed = true;
        _service.Changed -= OnServiceChanged;
        _client.Changed -= QueueRefresh;
        foreach (DesktopKeyViewModel key in Keys)
            key.Image?.Dispose();
        Wallpaper?.Dispose();
        BackgroundFrame?.Dispose();
        Cover?.Dispose();
    }

    /// <summary>One refresh at a time: it decodes the changed keys and layers on a worker, then shows them
    /// on the UI thread. A change during a refresh leads to one more, so the last change is never lost
    /// (a lost one could leave a cover up that takes all input).</summary>
    private void QueueRefresh() => _refreshes.Request();

    private Task DecodeChanged()
    {
        DesktopDeckClient client = _client;
        List<(int Index, Bitmap Image)> decoded = [];
        List<(int Layer, Bitmap Image)> layers = [];
        try
        {
            if (!ReferenceEquals(client, _decodedFor))
            {
                // Layers the new client has not got yet are empty, so they are cleared too.
                Array.Clear(_decodedLayers);
                for (int layer = 0; layer < _decodedLayers.Length; layer++)
                    layers.Add((layer, null));
            }

            byte[][] layerSources = [client.Wallpaper, client.FrameOf(FrameLayer.Background), client.FrameOf(FrameLayer.Cover)];
            for (int layer = 0; layer < layerSources.Length; layer++)
            {
                if (ReferenceEquals(layerSources[layer], _decodedLayers[layer]))
                    continue;

                _decodedLayers[layer] = layerSources[layer];
                layers.RemoveAll(entry => entry.Layer == layer);
                layers.Add((layer, Decode(layerSources[layer])));
            }

            int count = client.Columns * client.Rows;
            if (!ReferenceEquals(client, _decodedFor) || _decodedSources.Length != count)
            {
                _decodedFor = client;
                _decodedSources = new byte[count][];
                // Keys that were never drawn are empty too, so a new layout clears them all.
                for (int i = 0; i < count; i++)
                    decoded.Add((i, null));
            }

            for (int i = 0; i < count; i++)
            {
                byte[] source = client.ImageOf(i);
                if (ReferenceEquals(source, _decodedSources[i]))
                    continue;

                _decodedSources[i] = source;
                decoded.RemoveAll(entry => entry.Index == i);
                decoded.Add((i, Decode(source)));
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[DesktopDeck] Preparing the keys failed: {ex.Message}");
        }

        // The run ends only once the result is on the screen.
        return Dispatcher.UIThread.InvokeAsync(() => Refresh(client, decoded, layers)).GetTask();
    }

    private void Refresh(DesktopDeckClient client, List<(int Index, Bitmap Image)> decoded, List<(int Layer, Bitmap Image)> layers)
    {
        if (_disposed || !ReferenceEquals(client, _client))
        {
            foreach ((int _, Bitmap image) in decoded.Concat(layers))
                image?.Dispose();
            // Another client was attached meanwhile; it needs a refresh of its own.
            if (!_disposed)
                QueueRefresh();
            return;
        }

        if (client.Columns > 0 && client.Rows > 0 && (client.Columns != Columns || client.Rows != Rows || client.Columns * client.Rows != Keys.Count))
        {
            foreach (DesktopKeyViewModel key in Keys)
                key.Image?.Dispose();
            Keys.Clear();
            Columns = client.Columns;
            Rows = client.Rows;
            for (int i = 0; i < Columns * Rows; i++)
                Keys.Add(new DesktopKeyViewModel(i));
        }

        if (client.Dials != Dials.Count)
        {
            Dials.Clear();
            for (int i = 0; i < client.Dials; i++)
                Dials.Add(new DesktopDialViewModel(i));
            HasDials = Dials.Count > 0;
        }

        (long slide, int direction) = client.Slide;
        if (slide != _seenSlide)
        {
            _seenSlide = slide;
            SlideStarting?.Invoke(direction);
        }

        foreach ((int index, Bitmap image) in decoded)
        {
            if (index >= Keys.Count)
            {
                image?.Dispose();
                continue;
            }

            Bitmap old = Keys[index].Image;
            Keys[index].Image = image;
            old?.Dispose();
        }

        foreach (DesktopDialViewModel dial in Dials)
        {
            DialValue value = client.DialOf(dial.Index);
            dial.Label = value?.Label ?? string.Empty;
            dial.Text = value?.Text ?? string.Empty;
            dial.Value = value?.Value;
        }

        foreach ((int layer, Bitmap image) in layers)
        {
            Bitmap old = layer switch { 0 => Wallpaper, 1 => BackgroundFrame, _ => Cover };
            switch (layer)
            {
                case 0:
                    Wallpaper = image;
                    break;
                case 1:
                    BackgroundFrame = image;
                    break;
                default:
                    Cover = image;
                    break;
            }

            old?.Dispose();
        }

        RefreshPages(client.PageCount, client.CurrentPage);
        Dim = 1 - client.Brightness;
    }

    /// <summary>The indicator is hidden with less than two pages.</summary>
    private void RefreshPages(int count, int current)
    {
        if (count < 2)
            count = 0;
        while (Pages.Count > count)
            Pages.RemoveAt(Pages.Count - 1);
        while (Pages.Count < count)
            Pages.Add(new DesktopPageDotViewModel(Pages.Count));
        foreach (DesktopPageDotViewModel dot in Pages)
            dot.IsCurrent = dot.Index == current;
        HasPages = count > 0;
    }

    private static Bitmap Decode(byte[] webp)
    {
        if (webp == null)
            return null;

        try
        {
            using MemoryStream stream = new(webp);
            return new Bitmap(stream);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[DesktopDeck] A key image could not be decoded: {ex.Message}");
            return null;
        }
    }
}
