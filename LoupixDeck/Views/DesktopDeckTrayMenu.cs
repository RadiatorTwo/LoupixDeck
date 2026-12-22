using Avalonia.Controls;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using LoupixDeck.Services.RemoteDeck;

namespace LoupixDeck.Views;

/// <summary>
/// The desktop decks in the menu of the tray icon: one entry per deck, which shows or hides it and has a
/// mark while the deck is visible. Lives as long as the app.
/// </summary>
public sealed class DesktopDeckTrayMenu
{
    private readonly NativeMenu _menu;
    private readonly int _index;
    private readonly IDesktopDeckSwitch _decks;
    private readonly NativeMenuItemSeparator _separator = new();
    private readonly List<(string Id, NativeMenuItem Item)> _entries = [];

    /// <param name="menu">The menu of the tray icon.</param>
    /// <param name="index">Where the entries go. A separator is put above them.</param>
    /// <param name="service">Tells when the decks change.</param>
    /// <param name="decks">The decks.</param>
    public DesktopDeckTrayMenu(NativeMenu menu, int index, IRemoteDeckService service, IDesktopDeckSwitch decks)
    {
        _menu = menu;
        _index = index;
        _decks = decks;
        // Raised on any thread.
        service.Changed += () => Dispatcher.UIThread.Post(Update);
        DesktopDeckWindow.ShownChanged += Update;
        Update();
    }

    private void Update()
    {
        IReadOnlyList<RemoteDeviceInfo> decks = _decks.Decks;

        // The service also reports every move of a window, so the menu is only built anew for other decks.
        if (!decks.Select(static d => d.Id).SequenceEqual(_entries.Select(static e => e.Id)))
            Rebuild(decks);

        for (int i = 0; i < decks.Count; i++)
        {
            // An underscore would mark an access key.
            _entries[i].Item.Header = decks[i].Name.Replace("_", "__");
            _entries[i].Item.IsChecked = DesktopDeckWindow.IsShown(decks[i].Id);
        }
    }

    private void Rebuild(IReadOnlyList<RemoteDeviceInfo> decks)
    {
        _menu.Items.Remove(_separator);
        foreach ((string _, NativeMenuItem item) in _entries)
            _menu.Items.Remove(item);
        _entries.Clear();
        if (decks.Count == 0)
            return;

        _menu.Items.Insert(_index, _separator);
        foreach (RemoteDeviceInfo deck in decks)
        {
            string id = deck.Id;
            NativeMenuItem item = new()
            {
                ToggleType = MenuItemToggleType.CheckBox,
                Command = new RelayCommand(() => _decks.Toggle(id))
            };
            _entries.Add((id, item));
            _menu.Items.Insert(_index + _entries.Count, item);
        }
    }
}
