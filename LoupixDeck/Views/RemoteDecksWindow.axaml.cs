using Avalonia.Controls;
using LoupixDeck.ViewModels.RemoteDeck;

namespace LoupixDeck.Views;

public partial class RemoteDecksWindow : Window
{
    public RemoteDecksWindow()
    {
        InitializeComponent();
        Closed += (_, _) => (DataContext as RemoteDecksViewModel)?.Dispose();
    }
}
