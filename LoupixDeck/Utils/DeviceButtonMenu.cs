using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using LoupixDeck.Localization;
using LoupixDeck.Models;
using LoupixDeck.Models.Converter;
using LoupixDeck.Services.Actions;
using LoupixDeck.ViewModels;

namespace LoupixDeck.Utils;

/// <summary>
/// Shared right-click context menu for the device buttons (issue #166). Attached via a single
/// <c>ContextRequested</c> handler on each layout root; the event bubbles up from the button, so
/// no per-button wiring is needed. Right-clicking a button selects it first, then opens a
/// Copy / Cut / Paste / Clear menu that acts on the current selection.
///
/// A dial gets the quick menu above those entries: its three gestures, the presets, and a way into
/// the full editor. Those items are built by <see cref="DialQuickMenu"/> — this stays the one place
/// a device button's menu is composed, and each kind of button contributes its own section.
/// A grid touch button gets the layout templates (issue #370) the same way, and a side strip its
/// mode (issue #736).
/// </summary>
public static class DeviceButtonMenu
{
    public static void HandleContextRequested(ContextRequestedEventArgs e, MainWindowViewModel vm)
    {
        if (vm == null) return;

        // A dial label has a menu of its own; it is a Button carrying the key below it, so it is
        // recognised by its class before the walk below would find that key.
        if ((e.Source as Visual)?.GetSelfAndVisualAncestors().OfType<Button>()
                .FirstOrDefault(b => b.Classes.Contains("DialLabel")) is { Tag: string tag } labelButton &&
            int.TryParse(tag, out int labelDial))
        {
            ShowDialLabelMenu(labelButton, labelDial, vm);
            e.Handled = true;
            return;
        }

        // Walk up from the clicked element to the nearest interactive device button (one whose
        // CommandParameter is a LoupedeckButton). Anything else (chrome, pagers, empty body)
        // clears the selection and shows no menu.
        Button button = (e.Source as Visual)?
            .GetSelfAndVisualAncestors()
            .OfType<Button>()
            .FirstOrDefault(b => b.CommandParameter is LoupedeckButton);

        if (button?.CommandParameter is not LoupedeckButton target)
        {
            vm.SelectButton(null);
            return;
        }

        // The automatic Back tile of a custom folder has nothing to copy, paste or clear.
        if (target is TouchButton { IsFolderNavTile: true })
        {
            vm.SelectButton(null);
            e.Handled = true;
            return;
        }

        vm.SelectButton(target);

        MenuFlyout menu = new();

        if (target is RotaryButton dial)
        {
            foreach (Control item in DialQuickMenu.BuildItems(dial, vm))
                menu.Items.Add(item);

            menu.Items.Add(new Separator());
        }

        if (vm.StripPageOf(target) is { } stripPage)
        {
            menu.Items.Add(BuildStripModeItem(target, stripPage, vm));
            menu.Items.Add(new Separator());
        }

        if (vm.IsTemplateTarget(target))
        {
            menu.Items.Add(BuildTemplateItem(vm));
            menu.Items.Add(new Separator());
        }

        menu.Items.Add(MakeItem(Loc.Tr("ButtonMenu_Copy"), vm.CopySelectedCommand, vm.CanCopySelected()));
        menu.Items.Add(MakeItem(Loc.Tr("ButtonMenu_Cut"), vm.CutSelectedCommand, vm.CanClearSelected() && vm.CanCopySelected()));
        menu.Items.Add(MakeItem(Loc.Tr("ButtonMenu_Paste"), vm.PasteSelectedCommand, vm.CanPasteSelected()));
        menu.Items.Add(new Separator());
        menu.Items.Add(MakeItem(Loc.Tr("ButtonMenu_Clear"), vm.ClearSelectedCommand, vm.CanClearSelected(),
            new KeyGesture(Key.Delete)));

        menu.ShowAt(button, showAtPointer: true);
        e.Handled = true;
    }

    /// <summary>Edit, copy, cut, paste and clear of the label of dial <paramref name="dial"/>.</summary>
    private static void ShowDialLabelMenu(Button anchor, int dial, MainWindowViewModel vm)
    {
        bool hasLabel = vm.HasDialLabel(dial);
        MenuFlyout menu = new();
        menu.Items.Add(new MenuItem
        {
            Header = Loc.Tr("DialLabel_Edit"), Command = vm.EditDialLabelCommand, CommandParameter = dial
        });
        menu.Items.Add(new Separator());
        menu.Items.Add(MakeDialLabelItem("ButtonMenu_Copy", vm.CopyDialLabelCommand, dial, hasLabel));
        menu.Items.Add(MakeDialLabelItem("ButtonMenu_Cut", vm.CutDialLabelCommand, dial, hasLabel));
        menu.Items.Add(MakeDialLabelItem("ButtonMenu_Paste", vm.PasteDialLabelCommand, dial, vm.CanPasteDialLabel(dial)));
        menu.Items.Add(new Separator());
        menu.Items.Add(MakeDialLabelItem("ButtonMenu_Clear", vm.ClearDialLabelCommand, dial, hasLabel));
        menu.ShowAt(anchor, showAtPointer: true);
    }

    private static MenuItem MakeDialLabelItem(string headerKey, ICommand command, int dial, bool enabled)
        => new() { Header = Loc.Tr(headerKey), Command = command, CommandParameter = dial, IsEnabled = enabled };

    /// <summary>
    /// The "Strip mode" submenu of a side strip: Dial labels, Tap zones, and Plugin override with one
    /// entry per plugin that provides a strip. The current mode is checked.
    /// </summary>
    private static MenuItem BuildStripModeItem(LoupedeckButton strip, RotaryButtonPage page, MainWindowViewModel vm)
    {
        MenuItem item = new() { Header = Loc.Tr("StripMenu_Mode") };
        item.Items.Add(MakeStripModeItem(strip, StripMode.Segmented, page.StripMode == StripMode.Segmented, vm));
        item.Items.Add(MakeStripModeItem(strip, StripMode.FreeDraw, page.StripMode == StripMode.FreeDraw, vm));

        IReadOnlyList<PluginSdk.ISideStripProvider> providers = vm.StripProviders;
        MenuItem plugin = new()
        {
            Header = StripModeLabelConverter.Label(StripMode.PluginOverride),
            IsEnabled = providers.Count > 0
        };
        if (providers.Count == 0)
        {
            ToolTip.SetTip(plugin, Loc.Tr("StripMenu_NoPluginStrip"));
            ToolTip.SetShowOnDisabled(plugin, true);
        }

        foreach (PluginSdk.ISideStripProvider provider in providers)
        {
            string id = provider.Id;
            MenuItem entry = new()
            {
                Header = provider.Title,
                ToggleType = MenuItemToggleType.Radio,
                IsChecked = page.StripMode == StripMode.PluginOverride &&
                            string.Equals(page.StripPluginId, id, StringComparison.OrdinalIgnoreCase)
            };
            entry.Click += async (_, _) => await vm.SetStripModeAsync(strip, StripMode.PluginOverride, id);
            plugin.Items.Add(entry);
        }

        item.Items.Add(plugin);
        return item;
    }

    private static MenuItem MakeStripModeItem(LoupedeckButton strip, StripMode mode, bool isCurrent,
        MainWindowViewModel vm)
    {
        MenuItem item = new()
        {
            Header = StripModeLabelConverter.Label(mode),
            ToggleType = MenuItemToggleType.Radio,
            IsChecked = isCurrent
        };
        item.Click += async (_, _) => await vm.SetStripModeAsync(strip, mode);
        return item;
    }

    /// <summary>
    /// The "Layout template" submenu: the four templates the button editor offers for the clicked key,
    /// then the same four for every key of the page. It stays open on an empty key, because the page
    /// entries do not depend on the key that was clicked.
    /// </summary>
    private static MenuItem BuildTemplateItem(MainWindowViewModel vm)
    {
        MenuItem item = new() { Header = Loc.Tr("TouchButton_LayoutTemplate") };
        AddTemplateItems(item, vm.ApplyTemplateToSelectedCommand, vm.CanApplyTemplateToSelected());

        item.Items.Add(new Separator());

        MenuItem page = new()
        {
            Header = Loc.Tr("TouchButton_TemplateWholePage"),
            IsEnabled = vm.CanApplyTemplateToPage()
        };
        AddTemplateItems(page, vm.ApplyTemplateToPageCommand, enabled: true);
        item.Items.Add(page);

        return item;
    }

    private static void AddTemplateItems(MenuItem parent, ICommand command, bool enabled)
    {
        parent.Items.Add(MakeTemplateItem("TouchButton_Template_IconTextBottom", ButtonTemplate.IconCaptionBottom, command, enabled));
        parent.Items.Add(MakeTemplateItem("TouchButton_Template_IconTextTop", ButtonTemplate.IconCaptionTop, command, enabled));
        parent.Items.Add(MakeTemplateItem("TouchButton_Template_IconOnly", ButtonTemplate.IconOnly, command, enabled));
        parent.Items.Add(MakeTemplateItem("TouchButton_Template_TextOnly", ButtonTemplate.TextOnly, command, enabled));
    }

    private static MenuItem MakeTemplateItem(string headerKey, ButtonTemplate template, ICommand command,
        bool enabled)
        => new() { Header = Loc.Tr(headerKey), Command = command, CommandParameter = template, IsEnabled = enabled };

    private static MenuItem MakeItem(string header, ICommand command, bool enabled, KeyGesture gesture = null)
        => new() { Header = header, Command = command, IsEnabled = enabled, InputGesture = gesture };
}
