using LoupixDeck.PluginSdk;
using LoupixDeck.Services.Mouse;
using LoupixDeck.Utils;
using Microsoft.Extensions.DependencyInjection;

namespace LoupixDeck.Services.Plugins;

/// <summary>
/// <see cref="IPluginInput"/> for one plugin. Each call resolves the keyboard and mouse of the
/// device the plugin acts on, because the Windows backends read that device's configuration to
/// pick SendInput or Interception.
/// </summary>
public sealed class PluginInput(string pluginId, Func<IServiceProvider> resolveDevice) : IPluginInput
{
    public bool SendKeyCombination(string combination)
    {
        List<string> keys = KeyNames.SplitCombination(combination);
        if (keys.Count == 0 || !keys.TrueForAll(IsKnownKey))
            return false;

        return WithKeyboard(keyboard => keyboard.SendKeyCombination(keys));
    }

    public bool SendText(string text)
    {
        if (string.IsNullOrEmpty(text))
            return false;

        return WithKeyboard(keyboard => keyboard.SendText(text));
    }

    public bool KeyDown(string key) => IsKnownKey(key) && WithKeyboard(keyboard => keyboard.KeyDown(key));

    public bool KeyUp(string key) => IsKnownKey(key) && WithKeyboard(keyboard => keyboard.KeyUp(key));

    public bool Scroll(int clicks, bool horizontal = false)
    {
        if (clicks == 0)
            return false;

        try
        {
            IVirtualMouse mouse = resolveDevice()?.GetService<IVirtualMouse>();
            if (mouse is not { Connected: true })
                return false;

            if (horizontal)
                mouse.ScrollHorizontal(clicks);
            else
                mouse.Scroll(clicks);

            return true;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"PluginHost[{pluginId}]: Scroll failed: {ex.Message}");
            return false;
        }
    }

    private bool WithKeyboard(Action<IUInputKeyboard> send)
    {
        try
        {
            IUInputKeyboard keyboard = resolveDevice()?.GetService<IUInputKeyboard>();
            if (keyboard is not { Connected: true })
                return false;

            send(keyboard);
            return true;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"PluginHost[{pluginId}]: keyboard input failed: {ex.Message}");
            return false;
        }
    }

    private static bool IsKnownKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
            return false;

        if (KeyNames.TryGetCharacter(key, out _))
            return true;

        if (OperatingSystem.IsLinux())
            return KeyNames.TryGetLinux(key, out _);

        if (OperatingSystem.IsMacOS())
            return KeyNames.TryGetMacOs(key, out _);

        return KeyNames.TryGetWindows(key, out _, out _);
    }
}
