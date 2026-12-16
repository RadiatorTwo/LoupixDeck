using LoupixDeck.LoupedeckDevice.Device;
using LoupixDeck.Models;
using LoupixDeck.PluginSdk;
using LoupixDeck.Services.RemoteDeck;

namespace LoupixDeck.Controllers;

/// <summary>
/// What a remote deck with layers gets apart from its keys: the page indicator and the direction of a page
/// change. Its background belongs to <see cref="Services.Animation.WallpaperAnimationManager"/>.
/// </summary>
public partial class LoupedeckLiveSController
{
    private RemoteDeckLink _remoteLink;

    /// <summary>Before anything is drawn, because it decides how keys look.</summary>
    private void InitRemoteLayers()
    {
        if (deviceService.Device is not RemoteDeckDevice device)
            return;

        _remoteLink = device.Link;
        _remoteLink.LayersChanged += OnRemoteLayersChanged;
        _remoteLink.DisplayChanged += OnRemoteDisplayChanged;
        _remoteLink.PageTurned += OnRemotePageTurned;
        _remoteLink.Woken += OnRemoteWoken;
        config.WallpaperIsLayer = _remoteLink.Layered;
    }

    private void ShutdownRemoteLayers()
    {
        if (_remoteLink == null)
            return;

        _remoteLink.LayersChanged -= OnRemoteLayersChanged;
        _remoteLink.DisplayChanged -= OnRemoteDisplayChanged;
        _remoteLink.PageTurned -= OnRemotePageTurned;
        _remoteLink.Woken -= OnRemoteWoken;
    }

    /// <summary>Another version of the app connected: all keys get or lose their wallpaper.</summary>
    private void OnRemoteLayersChanged() => Avalonia.Threading.Dispatcher.UIThread.Post(async () =>
    {
        try
        {
            config.WallpaperIsLayer = _remoteLink.Layered;
            InvalidateRenderedTouchButtons();
            wallpaperAnimation.Refresh();
            screensaver.FitToDisplay();
            UpdateRemotePages();
            if (folderNav.IsActive)
                OnFolderStateChanged();
            else if (exclusiveMode.Owns(ExclusiveControlScope.TouchButtons))
                OnExclusiveStateChanged();
            else
                await RedrawCurrentTouchPage();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[RemoteDeck] Redrawing for another client failed: {ex.Message}");
        }
    });

    private void OnRemoteDisplayChanged()
    {
        wallpaperAnimation.Refresh();
        screensaver.FitToDisplay();
    }

    /// <summary>The touch only ends the screensaver, like one on a key.</summary>
    private void OnRemoteWoken() => screensaver.NotifyActivity();

    private void OnRemotePageTurned(int turn) => Avalonia.Threading.Dispatcher.UIThread.Post(async () =>
    {
        try
        {
            if (screensaver.NotifyActivity() || _isDeviceOff || !ShowsOwnKeys)
                return;

            if (config.ActiveWorkspace?.OpenFolder != null)
                await (turn > 0 ? pageManager.NextFolderPage() : pageManager.PreviousFolderPage());
            else if (turn > 0)
                AnimateNextTouchPage();
            else
                AnimatePreviousTouchPage();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[RemoteDeck] Turning the page failed: {ex.Message}");
        }
    });

    /// <summary>Whether the keys are those of a page or custom folder, not of a plugin.</summary>
    private bool ShowsOwnKeys =>
        !folderNav.IsActive && !_fullDisplayActive && !exclusiveMode.Owns(ExclusiveControlScope.TouchButtons);

    /// <summary>Brings the page indicator up to date. Does nothing on other devices.</summary>
    private void UpdateRemotePages()
    {
        if (_remoteLink == null)
            return;

        if (!ShowsOwnKeys)
            _remoteLink.SetPages(0, 0);
        else if (config.ActiveWorkspace?.OpenFolder is { } folder)
            _remoteLink.SetPages(folder.PageCount, folder.CurrentPageIndex);
        else
            _remoteLink.SetPages(config.TouchButtonPages?.Count ?? 0, config.CurrentTouchPageIndex);
    }

    /// <summary>Changes the touch page on a device without a slide of its own in LoupixDeck. A remote deck
    /// with layers gets the direction and slides by itself.</summary>
    /// <param name="targetIndex">The new page.</param>
    /// <param name="direction">-1 for the next page, 1 for the previous one.</param>
    private async Task ApplyTouchPageAtOnce(int targetIndex, int direction)
    {
        if (!TouchSlideWanted() || deviceService.Device is not RemoteDeckDevice { Link.Layered: true } device)
        {
            await pageManager.ApplyTouchPage(targetIndex);
            return;
        }

        device.BeginSlide(-direction);
        try
        {
            await pageManager.ApplyTouchPage(targetIndex);
        }
        finally
        {
            device.EndSlide();
        }
    }
}
