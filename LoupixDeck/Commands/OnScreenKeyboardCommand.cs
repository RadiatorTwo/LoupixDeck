using LoupixDeck.Commands.Base;
using LoupixDeck.Services.SystemKeyboard;

namespace LoupixDeck.Commands;

[Command("System.OnScreenKeyboard", "On-screen keyboard", "Device Control",
    Icon = "\U000F030C",
    Description = "Show or hide the desktop's on-screen keyboard")]
public class OnScreenKeyboardCommand : IExecutableCommand
{
    public Task Execute(string[] parameters)
    {
        DesktopKeyboard.Toggle();
        return Task.CompletedTask;
    }
}
