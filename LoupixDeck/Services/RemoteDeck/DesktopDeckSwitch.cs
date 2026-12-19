using Avalonia.Threading;
using LoupixDeck.Views;
using Microsoft.Extensions.DependencyInjection;

namespace LoupixDeck.Services.RemoteDeck;

/// <summary>Shows and hides desktop decks from the commands of any device and from their hotkeys.</summary>
public interface IDesktopDeckSwitch
{
    /// <summary>The desktop decks that can be shown, open or not.</summary>
    IReadOnlyList<RemoteDeviceInfo> Decks { get; }

    /// <summary>Hides the window of a deck, or shows it when it is hidden, minimized or closed. A hidden
    /// deck keeps running. Any thread.</summary>
    void Toggle(string id);
}

/// <param name="root">The remote deck service is taken from it when it is needed: it cannot be created when
/// its file is unreadable, and that must not keep a device from starting.</param>
public sealed class DesktopDeckSwitch(IServiceProvider root) : IDesktopDeckSwitch
{
    public IReadOnlyList<RemoteDeviceInfo> Decks =>
        [.. (Service?.Devices ?? []).Where(static d => d is { IsDesktop: true, IsRemoved: false })];

    private IRemoteDeckService Service
    {
        get
        {
            try
            {
                return root.GetRequiredService<IRemoteDeckService>();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Console.WriteLine($"[RemoteDeck] Unavailable: {ex.Message}");
                return null;
            }
        }
    }

    public void Toggle(string id)
    {
        if (Decks.All(d => d.Id != id))
        {
            Console.WriteLine($"[DesktopDeck] There is no desktop deck '{id}'.");
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                DesktopDeckWindow.Toggle(Service, id);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[DesktopDeck] Could not show or hide '{id}': {ex}");
            }
        });
    }
}
