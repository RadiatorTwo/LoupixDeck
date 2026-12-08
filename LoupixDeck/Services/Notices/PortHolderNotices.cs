using CommunityToolkit.Mvvm.Input;
using LoupixDeck.Localization;
using LoupixDeck.LoupedeckDevice.Serial;

namespace LoupixDeck.Services.Notices;

/// <summary>
/// Tells the user in the main window's notice strip when a deck's port is held by another
/// program (issue #764). Without it the deck stays dark, the app shows "No device connected" and
/// only the log says why.
///
/// Windows only: there a denied open means another program has the port, because COM ports open
/// exclusively. On Linux the same failure is usually a permission problem, which the Device Doctor
/// reports with the real owner. The notice clears itself once the port opens or the deck is gone,
/// so it offers no dismiss button. When the holder is one the port can be taken from, the notice
/// offers that as its action (see <see cref="PortTakeover"/>).
/// </summary>
public sealed class PortHolderNotices
{
    private const string NoticeIdPrefix = "port-held:";

    private readonly INoticeService _notices;

    public PortHolderNotices(INoticeService notices)
    {
        _notices = notices;

        if (OperatingSystem.IsWindows())
            SerialConnectionDiagnostics.AttemptRecorded += OnAttemptRecorded;
    }

    private void OnAttemptRecorded(SerialAttempt attempt)
    {
        string id = NoticeIdPrefix + attempt.Port;

        if (attempt.Outcome != SerialAttemptOutcome.Denied)
        {
            _notices.Remove(id);
            return;
        }

        string port = attempt.Port;
        bool canTakeOver = (attempt.LikelyHolder != null) && PortTakeover.CanTakeFrom(attempt.LikelyHolder);

        _notices.Post(new Notice
        {
            Id = id,
            // mdi-usb
            Icon = char.ConvertFromUtf32(0xF0553),
            Message = attempt.LikelyHolder != null
                ? Loc.Tr("PortHeld_ByKnownFmt", attempt.Port, attempt.LikelyHolder.DisplayName)
                : Loc.Tr("PortHeld_ByUnknownFmt", attempt.Port),
            ActionText = canTakeOver ? Loc.Tr("PortHeld_TakeOver") : null,
            ActionCommand = canTakeOver ? new RelayCommand(() => PortTakeover.Request(port)) : null
        });
    }
}
