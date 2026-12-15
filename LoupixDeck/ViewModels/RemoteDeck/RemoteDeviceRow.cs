using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using LoupixDeck.Localization;
using LoupixDeck.Services.RemoteDeck;

namespace LoupixDeck.ViewModels.RemoteDeck;

/// <summary>A row of the paired devices list, with the grid and the dials chosen for the device.</summary>
public sealed partial class RemoteDeviceRow : ObservableObject
{
    private RemoteDeckShape _shape;

    public RemoteDeviceRow(RemoteDeviceInfo device)
    {
        Id = device.Id;
        Choose(device.Shape);
        Update(device);
    }

    public static IReadOnlyList<int> ColumnChoices { get; } = [.. Enumerable.Range(1, RemoteDeckShape.MaxColumns)];
    public static IReadOnlyList<int> RowChoices { get; } = [.. Enumerable.Range(1, RemoteDeckShape.MaxRows)];
    public static IReadOnlyList<int> DialChoices { get; } = [.. Enumerable.Range(0, RemoteDeckShape.MaxDials + 1)];

    public string Id { get; }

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

    public RemoteDeckShape ChosenShape => new(Columns, Rows, Dials);

    /// <summary>True when the choice differs from what the device has.</summary>
    public bool HasNewShape => ChosenShape != _shape;

    /// <summary>Takes over the state of the device. A choice that was not applied yet stays.</summary>
    public void Update(RemoteDeviceInfo device)
    {
        Name = device.Name;
        IsConnected = device.IsConnected;
        StatusText = device.IsConnected || device.LastSeen == null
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
