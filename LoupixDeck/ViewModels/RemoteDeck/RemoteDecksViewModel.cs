using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LoupixDeck.Localization;
using LoupixDeck.Services.RemoteDeck;
using LoupixDeck.Utils;
using LoupixDeck.ViewModels.Base;
using QRCoder;

namespace LoupixDeck.ViewModels.RemoteDeck;

/// <summary>A row of the paired devices list.</summary>
public sealed record RemoteDeviceRow(string Id, string Name, string StatusText, bool IsConnected);

/// <summary>Whom a new phone is paired as: a new device (<see cref="Id"/> is null) or a known one.</summary>
public sealed record PairAsOption(string Id, string Text);

/// <summary>
/// The remote decks window. It belongs to the app, not to a device: someone whose only deck is a phone
/// has to reach it while no deck is connected.
/// </summary>
public sealed partial class RemoteDecksViewModel : ViewModelBase, IDisposable
{
    private readonly IRemoteDeckService _service;
    private readonly DispatcherTimer _countdown;
    private PairingOffer _offer;
    private string _saveError;

    public RemoteDecksViewModel(IRemoteDeckService service)
    {
        _service = service;
        _countdown = new DispatcherTimer(TimeSpan.FromMilliseconds(500), DispatcherPriority.Normal, (_, _) => UpdateRemaining());
        _countdown.Stop();
        PortText = service.Port.ToString(CultureInfo.InvariantCulture);
        _service.Changed += OnServiceChanged;
        _service.Paired += OnPaired;
        Refresh();
    }

    // ───────── Server ─────────

    public bool IsAllowed
    {
        get => _service.State != RemoteDeckState.Off;
        set
        {
            if (value != IsAllowed)
                _ = _service.SetEnabledAsync(value);
        }
    }

    public bool IsRunning => _service.State == RemoteDeckState.Running;
    public bool IsFailed => _service.State == RemoteDeckState.Failed;

    public string StateText => Loc.Tr(_service.State switch
    {
        RemoteDeckState.Starting => "RemoteDecks_StateStarting",
        RemoteDeckState.Running => "RemoteDecks_StateRunning",
        RemoteDeckState.Failed => "RemoteDecks_StateFailed",
        _ => "RemoteDecks_StateOff"
    });

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string ErrorText { get; private set; }

    public bool HasError => !string.IsNullOrEmpty(ErrorText);

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplyPortCommand))]
    [NotifyPropertyChangedFor(nameof(IsPortInvalid))]
    public partial string PortText { get; set; }

    public bool IsPortInvalid => !TryGetPort(out _);

    private bool CanApplyPort => TryGetPort(out int port) && port != _service.Port;

    [RelayCommand(CanExecute = nameof(CanApplyPort))]
    private async Task ApplyPort()
    {
        if (!TryGetPort(out int port))
            return;

        // The shown code names the old port.
        if (HasCode)
            CancelCode();
        await _service.SetPortAsync(port);
    }

    private bool TryGetPort(out int port) =>
        int.TryParse(PortText, NumberStyles.None, CultureInfo.InvariantCulture, out port) && port is >= 1024 and <= 65535;

    // ───────── Devices ─────────

    public ObservableCollection<RemoteDeviceRow> Devices { get; } = [];

    public bool HasNoDevices => Devices.Count == 0;

    [RelayCommand]
    private async Task RemoveDevice(RemoteDeviceRow row)
    {
        bool confirmed = await ConfirmDialogHelper.AskYesNoAsync(WindowHelper.GetActiveWindow() ?? WindowHelper.GetMainWindow(),
            Loc.Tr("RemoteDecks_RemoveTitle"), Loc.Tr("RemoteDecks_RemoveMessage", row.Name));
        if (!confirmed)
            return;

        _saveError = null;
        try
        {
            await Task.Run(() => _service.Remove(row.Id));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _saveError = Loc.Tr("RemoteDecks_RemoveNotSaved", ex.Message);
        }

        Refresh();
    }

    // ───────── Pairing ─────────

    public ObservableCollection<PairAsOption> PairAsOptions { get; } = [];

    [ObservableProperty]
    public partial PairAsOption SelectedPairAs { get; set; }

    /// <summary>The QR code, or null while no code is shown.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCode))]
    public partial Bitmap QrCode { get; private set; }

    public bool HasCode => QrCode != null;

    [ObservableProperty]
    public partial string RemainingText { get; private set; }

    /// <summary>Outcome of the last pairing or copy.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPairingStatus))]
    public partial string PairingStatus { get; private set; }

    public bool HasPairingStatus => !string.IsNullOrEmpty(PairingStatus);

    [RelayCommand(CanExecute = nameof(IsRunning))]
    private void ShowCode()
    {
        _offer = _service.CreateOffer(SelectedPairAs?.Id);
        if (_offer == null)
        {
            PairingStatus = Loc.Tr("RemoteDecks_NoNetwork");
            return;
        }

        PairingStatus = null;
        SetQrCode(Render(_offer.Link));
        UpdateRemaining();
        _countdown.Start();
    }

    [RelayCommand]
    private async Task CopyLink()
    {
        if (_offer != null && await ClipboardHelper.SetTextAsync(_offer.Link))
            PairingStatus = Loc.Tr("RemoteDecks_LinkCopied");
    }

    [RelayCommand]
    private void CancelCode()
    {
        _service.CancelOffer();
        HideCode(null);
    }

    private void UpdateRemaining()
    {
        if (_offer == null)
            return;

        TimeSpan remaining = _offer.ExpiresAt - DateTimeOffset.UtcNow;
        if (remaining <= TimeSpan.Zero)
            HideCode(Loc.Tr("RemoteDecks_Expired"));
        else
            RemainingText = Loc.Tr("RemoteDecks_Remaining", remaining.ToString(@"m\:ss", CultureInfo.InvariantCulture));
    }

    private void HideCode(string status)
    {
        _countdown.Stop();
        _offer = null;
        SetQrCode(null);
        PairingStatus = status;
    }

    private void SetQrCode(Bitmap bitmap)
    {
        Bitmap previous = QrCode;
        QrCode = bitmap;
        previous?.Dispose();
    }

    private static Bitmap Render(string link)
    {
        using QRCodeData data = QRCodeGenerator.GenerateQrCode(link, QRCodeGenerator.ECCLevel.L);
        using PngByteQRCode code = new(data);
        using MemoryStream png = new(code.GetGraphic(8));
        return new Bitmap(png);
    }

    // ───────── Updates ─────────

    private void OnServiceChanged() => Dispatcher.UIThread.Post(Refresh);

    private void OnPaired(RemoteDevice device) =>
        Dispatcher.UIThread.Post(() => HideCode(Loc.Tr("RemoteDecks_Paired", device.Name)));

    private void Refresh()
    {
        OnPropertyChanged(nameof(IsAllowed));
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(IsFailed));
        OnPropertyChanged(nameof(StateText));
        ApplyPortCommand.NotifyCanExecuteChanged();
        ShowCodeCommand.NotifyCanExecuteChanged();

        ErrorText = !IsFailed ? _saveError
            : _service.PortInUse ? Loc.Tr("RemoteDecks_PortInUse", _service.Port)
            : Loc.Tr("RemoteDecks_StartFailed", _service.Error);

        // The server went away under an open code.
        if (HasCode && !IsRunning)
            CancelCode();

        IReadOnlyList<RemoteDeviceInfo> devices = _service.Devices;
        Replace(Devices, devices.Where(static d => !d.IsRemoved).Select(ToRow));
        OnPropertyChanged(nameof(HasNoDevices));

        string selected = SelectedPairAs?.Id;
        Replace(PairAsOptions, devices.Select(static d => new PairAsOption(d.Id,
                Loc.Tr(d.IsRemoved ? "RemoteDecks_TakeOverRemoved" : "RemoteDecks_TakeOver", d.Name)))
            .Prepend(new PairAsOption(null, Loc.Tr("RemoteDecks_NewDevice"))));
        SelectedPairAs = PairAsOptions.FirstOrDefault(o => o.Id == selected) ?? PairAsOptions[0];
    }

    private static RemoteDeviceRow ToRow(RemoteDeviceInfo device) => new(device.Id, device.Name,
        device.IsConnected || device.LastSeen == null
            ? Loc.Tr("RemoteDecks_Connected")
            : Loc.Tr("RemoteDecks_LastSeen", device.LastSeen.Value.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)),
        device.IsConnected);

    /// <summary>Leaves an unchanged list alone, so a ping or a click never resets an open menu.</summary>
    private static void Replace<T>(ObservableCollection<T> target, IEnumerable<T> items)
    {
        List<T> next = [.. items];
        if (target.SequenceEqual(next))
            return;

        target.Clear();
        foreach (T item in next)
            target.Add(item);
    }

    /// <summary>Called when the window closes; a code nobody can see any more stops working.</summary>
    public void Dispose()
    {
        _service.Changed -= OnServiceChanged;
        _service.Paired -= OnPaired;
        if (HasCode)
            CancelCode();
    }
}
