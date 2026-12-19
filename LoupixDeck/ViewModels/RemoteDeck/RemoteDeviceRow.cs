using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using LoupixDeck.Localization;
using LoupixDeck.Services.RemoteDeck;

namespace LoupixDeck.ViewModels.RemoteDeck;

/// <summary>A row of the paired devices list, with the grid and the dials chosen for the device.</summary>
public sealed partial class RemoteDeviceRow : ObservableObject
{
    private static readonly IReadOnlyList<int> PhoneColumns = [.. Enumerable.Range(1, RemoteDeckShape.MaxColumns)];
    private static readonly IReadOnlyList<int> DesktopColumns = [.. Enumerable.Range(1, RemoteDeckShape.MaxDesktopColumns)];

    private RemoteDeckShape _shape;

    public RemoteDeviceRow(RemoteDeviceInfo device)
    {
        Id = device.Id;
        IsDesktop = device.IsDesktop;
        Choose(device.Shape);
        Update(device);
    }

    public IReadOnlyList<int> ColumnChoices => IsDesktop ? DesktopColumns : PhoneColumns;

    /// <summary>The rows that are possible with the chosen columns.</summary>
    public ObservableCollection<int> RowChoices { get; } = [];

    public static IReadOnlyList<int> DialChoices { get; } = [.. Enumerable.Range(0, RemoteDeckShape.MaxDials + 1)];

    public string Id { get; }

    /// <summary>A deck in a window on this computer.</summary>
    public bool IsDesktop { get; }

    /// <summary>The window of a desktop deck stays above other windows.</summary>
    [ObservableProperty]
    public partial bool Topmost { get; set; }

    /// <summary>The hotkey that shows and hides a desktop deck; null for none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHotkey), nameof(HotkeyText))]
    public partial string Hotkey { get; private set; }

    public bool HasHotkey => !string.IsNullOrEmpty(Hotkey);

    public string HotkeyText => HasHotkey ? Hotkey : Loc.Tr("RemoteDecks_HotkeyNone");

    /// <summary>Why the recorded keys were not taken, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHotkeyError))]
    public partial string HotkeyError { get; set; }

    public bool HasHotkeyError => !string.IsNullOrEmpty(HotkeyError);

    [ObservableProperty]
    public partial string Name { get; private set; }

    [ObservableProperty]
    public partial string StatusText { get; private set; }

    [ObservableProperty]
    public partial bool IsConnected { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNewShape))]
    public partial int Columns { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNewShape))]
    public partial int Rows { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNewShape))]
    public partial int Dials { get; set; }

    /// <summary>Keeps the choice of rows within the limit. The list is changed in place and only after the
    /// choice, because a list box loses its selection when its entry or the whole list goes away.</summary>
    partial void OnColumnsChanged(int value)
    {
        int rows = RemoteDeckShape.MaxRowsFor(value, IsDesktop);
        if (Rows > rows)
            Rows = rows;
        while (RowChoices.Count > rows)
            RowChoices.RemoveAt(RowChoices.Count - 1);
        while (RowChoices.Count < rows)
            RowChoices.Add(RowChoices.Count + 1);
    }

    public RemoteDeckShape ChosenShape => new(Columns, Rows, Dials);

    /// <summary>True when the choice differs from what the device has.</summary>
    public bool HasNewShape => ChosenShape != _shape;

    /// <summary>Takes over the state of the device. A choice that was not applied yet stays.</summary>
    public void Update(RemoteDeviceInfo device)
    {
        Name = device.Name;
        IsConnected = device.IsConnected;
        Topmost = device.Topmost;
        Hotkey = device.Hotkey;
        StatusText = device.IsDesktop ? string.Empty
            : device.IsConnected || device.LastSeen == null
            ? Loc.Tr("RemoteDecks_Connected")
            : Loc.Tr("RemoteDecks_LastSeen", device.LastSeen.Value.ToLocalTime().ToString("g", CultureInfo.CurrentCulture));

        bool follows = !HasNewShape;
        _shape = device.Shape;
        if (follows)
            Choose(device.Shape);
        OnPropertyChanged(nameof(HasNewShape));
    }

    private void Choose(RemoteDeckShape shape)
    {
        _shape = shape;
        Columns = shape.Columns;
        Rows = shape.Rows;
        Dials = shape.Dials;
    }
}
