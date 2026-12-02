using LoupixDeck.Utils;

namespace LoupixDeck.DesktopShortcuts.Tests;

public class DesktopShortcutCatalogTests
{
    [Fact]
    public void Readers_keep_a_chord_the_keyboard_can_send_and_drop_the_rest()
    {
        Assert.Contains(DesktopShortcutCatalog.Common, item =>
            item.LabelKey == "ShortcutPreset_Copy" && item.Combo == "CtrlOrCmd+C");
        Assert.Contains(DesktopShortcutCatalog.Common, item => item.Combo == "CtrlOrCmd+Shift+Z");

        const string kde =
            "[ksmserver]\n" +
            "Lock Session=Screensaver\\tMeta+L,Screensaver\\tMeta+L,Lock Session\n" +
            "nothing=none,none,Nothing\n" +
            "[kwin]\n" +
            "Show Desktop=Meta+D,Meta+D,Show Desktop\n" +
            "again=Meta+L,Meta+L,Again\n" +
            "weird=NotAKey,NotAKey,Weird\n" +
            "view_zoom_in=Meta++\\tMeta+=,Meta++\\tMeta+=,Zoom In\n" +
            "[kmix]\n" +
            "mute=Volume Mute,Volume Mute,Mute\n";

        List<DesktopShortcut> parsed = DesktopShortcutCatalog.ReadKde(kde);
        Assert.Equal("Win+L", SingleCombo(parsed, "ksmserver: Lock Session"));
        Assert.Equal("Win+D", SingleCombo(parsed, "kwin: Show Desktop"));
        Assert.Equal("Mute", SingleCombo(parsed, "kmix: Mute"));
        Assert.Equal("Win++", SingleCombo(parsed, "kwin: Zoom In"));
        Assert.Single(parsed, item => item.Combo == "Win+L");
        Assert.DoesNotContain(parsed, item => item.Label.Contains("Nothing") || item.Label.Contains("Weird"));

        byte[] lnk = new byte[76];
        lnk[0] = 76;
        lnk[64] = 0x41;
        lnk[65] = 0x06;
        Assert.Equal("Ctrl+Alt+A", DesktopShortcutCatalog.WindowsHotkeyCombo(lnk));

        byte[] unset = new byte[76];
        unset[0] = 76;
        Assert.Null(DesktopShortcutCatalog.WindowsHotkeyCombo(unset));
        Assert.Null(DesktopShortcutCatalog.WindowsHotkeyCombo(new byte[10]));

        const string mac = """
            <key>NSUserKeyEquivalents</key>
            <dict>
              <key>Hide Others</key>
              <string>@$h</string>
              <key>Nope</key>
              <string></string>
            </dict>
            """;

        DesktopShortcut hide = Assert.Single(DesktopShortcutCatalog.ReadMacUserKeyEquivalents(mac));
        Assert.Equal("Hide Others", hide.Label);
        Assert.Equal("Shift+Win+H", hide.Combo);
    }

    private static string SingleCombo(List<DesktopShortcut> shortcuts, string label) =>
        Assert.Single(shortcuts, item => item.Label == label).Combo;
}
