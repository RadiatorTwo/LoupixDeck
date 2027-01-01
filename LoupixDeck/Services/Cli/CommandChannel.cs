using Microsoft.Extensions.DependencyInjection;
using LoupixDeck.Utils;

namespace LoupixDeck.Services.Cli;

/// <summary>
/// Maps a raw CLI string to a System.* command and dispatches it via
/// ICommandService on the UI thread. Returns a short status reply to the
/// client (printed by the CLI invocation).
/// </summary>
internal static class CommandChannel
{
    public static string Dispatch(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "ERROR: empty command";
        Console.WriteLine($"[CLI] received: {raw}");

        // Optional device selector (issue #116 phase 3b): "--device <serialOrSlug> <command…>"
        // routes the command to that device's own ICommandService; without it the
        // primary device is targeted. Quit/window toggle stay global regardless.
        var target = Program.AppServices;
        var selToken = raw.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        if (selToken.Length >= 2 &&
            (selToken[0].Equals("--device", StringComparison.OrdinalIgnoreCase) ||
             selToken[0].Equals("-d", StringComparison.OrdinalIgnoreCase)))
        {
            var selector = selToken[1];
            var host = Program.AppServices?.GetService<IDeviceHostRegistry>()?.Find(selector);
            if (host == null) return $"ERROR: no device matching '{selector}'";
            target = host.Provider;
            raw = selToken.Length >= 3 ? selToken[2].Trim() : string.Empty;
            if (string.IsNullOrWhiteSpace(raw)) return "ERROR: no command after --device";
            Console.WriteLine($"[CLI] routed to device {host.Device.ScopeKey}");
        }

        var head = raw.Split(' ', 2)[0];
        var lower = head.ToLowerInvariant();
        string command;

        // page<N> / rotarypage<N>
        if (lower.StartsWith("page") && int.TryParse(lower.AsSpan(4), out var tp))
        {
            command = $"System.GotoPage({tp})";
        }
        else if (lower.StartsWith("rotarypage") && int.TryParse(lower.AsSpan(10), out var rp))
        {
            command = $"System.GotoRotaryPage({rp})";
        }
        // Fork-CLI compat: `updatebutton 6 text=Hi backColor=Red` →
        // `System.UpdateButton(6,text=Hi,backColor=Red)`.
        else if (lower == "updatebutton" && raw.Length > head.Length)
        {
            var rest = raw.Substring(head.Length).Trim();
            command = $"System.UpdateButton({rest.Replace(' ', ',')})";
        }
        // Fork-CLI compat: `removelayer 6 MyImage` → `System.RemoveLayer(6,MyImage)`.
        else if (lower == "removelayer" && raw.Length > head.Length)
        {
            var rest = raw.Substring(head.Length).Trim();
            command = $"System.RemoveLayer({rest.Replace(' ', ',')})";
        }
        else
        {
            command = lower switch
            {
                "off"                => "System.DeviceOff",
                "on"                 => "System.DeviceOn",
                "toggle-device" or "on-off" => "System.DeviceToggle",
                "wakeup"             => "System.DeviceWakeup",
                "nextpage"           => "System.NextPage",
                "previouspage"       => "System.PreviousPage",
                "nextrotarypage"     => "System.NextRotaryPage",
                "previousrotarypage" => "System.PreviousRotaryPage",
                "show" or "hide" or "toggle" => "System.ToggleWindow",
                "quit"               => "__quit__",
                _ => raw // assume the user already passed a full System.* command
            };
        }

        if (command == "__quit__")
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (WindowHelper.GetMainWindow() is Views.MainWindow mw) mw.QuitApplication();
                else Environment.Exit(0);
            });
            return "OK: quitting";
        }

        var svc = target?.GetService<ICommandService>();
        if (svc == null) return "ERROR: app not ready yet";

        // Fire on the UI thread so we don't block the listener thread.
        Avalonia.Threading.Dispatcher.UIThread.Post(async () =>
        {
            try { await svc.ExecuteCommand(command, LoupixDeck.PluginSdk.ButtonTargets.None); }
            catch (Exception ex) { Console.WriteLine($"[CLI] dispatch failed: {ex.Message}"); }
        });
        return $"OK: {command}";
    }
}