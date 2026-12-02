using LoupixDeck.Commands.Base;
using LoupixDeck.Services.SystemKeyboard;

namespace LoupixDeck.Commands;

[Command("System.OnScreenKeyboard", "On-screen keyboard", "Device Control",
    Icon = "\U000F030C",
    Description = "Show or hide the desktop's on-screen keyboard")]
public sealed class OnScreenKeyboardCommand : IExecutableCommand
{
    // A KDE toggle can wait on several dbus-send calls, so it must not hold the device input thread.
    public Task Execute(string[] parameters) => Task.Run(DesktopKeyboard.Toggle);
}
