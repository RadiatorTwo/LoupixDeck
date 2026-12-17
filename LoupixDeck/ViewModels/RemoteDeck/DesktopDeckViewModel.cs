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

/// <summary>
/// The window of a desktop deck: shows what its <see cref="DesktopDeckClient"/> holds and passes presses
/// and turns to it. Changes of the client arrive on its worker and are applied on the UI thread.
/// </summary>
public sealed partial class DesktopDeckViewModel : ViewModelBase, IDisposable
{
    private readonly IRemoteDeckService _service;
    private DesktopDeckClient _client;
    private int _refreshQueued;

    // Owned by the refresh worker, of which only one runs at a time: the client and the encoded image
    // per key it decoded last.
    private DesktopDeckClient _decodedFor;
    private byte[][] _decodedSources = [];
    private bool _disposed;
    private bool _loaded;

    public DesktopDeckViewModel(IRemoteDeckService service, string id, DesktopDeckClient client)
    {
        _service = service;
        Id = id;
        Title = service.Desktop.NameOf(id) ?? string.Empty;
        DesktopWindowState window = service.Desktop.WindowOf(id);
        Topmost = window.Topmost;
        Frameless = window.Frameless;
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
    public partial int Columns { get; set; } = 1;

    [ObservableProperty]
    public partial int Rows { get; set; } = 1;

    [ObservableProperty]
    public partial bool HasDials { get; set; }

    /// <summary>Opacity of the black layer over the deck: 0 at full brightness.</summary>
    [ObservableProperty]
    public partial double Dim { get; set; }

    [ObservableProperty]
    public partial bool Topmost { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Decorations))]
    public partial bool Frameless { get; set; }

    /// <summary>Without a frame the window keeps a border, so it can still be resized.</summary>
    public WindowDecorations Decorations => Frameless ? WindowDecorations.BorderOnly : WindowDecorations.Full;

    /// <summary>Shows another client, after the grid of the deck changed.</summary>
    public void Attach(DesktopDeckClient client)
    {
        if (_client != null)
            _client.Changed -= QueueRefresh;
        _client = client;
        _client.Changed += QueueRefresh;
        QueueRefresh();
    }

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

    /// <summary>Follows a change made elsewhere, such as in the remote decks window.</summary>
    private void OnServiceChanged() => Dispatcher.UIThread.Post(() =>
    {
        if (_disposed)
            return;

        DesktopWindowState window = _service.Desktop.WindowOf(Id);
        _loaded = false;
        Topmost = window.Topmost;
        Frameless = window.Frameless;
        _loaded = true;
    });

    public void Dispose()
    {
        _disposed = true;
        _service.Changed -= OnServiceChanged;
        _client.Changed -= QueueRefresh;
        foreach (DesktopKeyViewModel key in Keys)
            key.Image?.Dispose();
    }

    /// <summary>One refresh at a time: it decodes the changed keys on a worker, then shows them on the UI
    /// thread, and takes everything changed until then.</summary>
    private void QueueRefresh()
    {
        if (Interlocked.Exchange(ref _refreshQueued, 1) == 0)
            _ = Task.Run(DecodeChanged);
    }

    private void DecodeChanged()
    {
        DesktopDeckClient client = _client;
        List<(int Index, Bitmap Image)> decoded = [];
        try
        {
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

        Dispatcher.UIThread.Post(() => Refresh(client, decoded));
    }

    private void Refresh(DesktopDeckClient client, List<(int Index, Bitmap Image)> decoded)
    {
        Volatile.Write(ref _refreshQueued, 0);
        if (_disposed || !ReferenceEquals(client, _client))
        {
            foreach ((int _, Bitmap image) in decoded)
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

        Dim = 1 - client.Brightness;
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
