using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using LoupixDeck.Models;
using LoupixDeck.ViewModels;

namespace LoupixDeck.Utils;

/// <summary>
/// Tooltip on the touch tiles, LED buttons and dials of a device layout, naming the assigned
/// commands (issues #306, #685). The text is resolved just before the tooltip opens, so command
/// edits and plugin reloads are always current without a binding per button. Each hooked button
/// gets a placeholder <c>ToolTip.Tip</c>, because Avalonia only raises <c>ToolTipOpening</c> while
/// a tip is set. While fn is on, a control with an fn binding shows that one (#821), also when fn
/// changes under an open tooltip.
/// </summary>
public static class DeviceButtonToolTip
{
    private const string Placeholder = " ";

    /// <summary>Hooks every touch tile (<c>Tag="Touch"</c>), LED button (<c>Tag="Led"</c>) and dial
    /// (<c>Dial</c> / <c>Knob</c> class) of <paramref name="layout"/>. A button that declares its own
    /// tooltip, such as the CT's centre wheel, keeps it.</summary>
    public static void Attach(Control layout)
    {
        foreach (Button button in layout.GetLogicalDescendants().OfType<Button>())
        {
            bool isDeviceButton = Equals(button.Tag, "Touch") || Equals(button.Tag, "Led") ||
                                  button.Classes.Contains("Dial") || button.Classes.Contains("Knob");
            if (isDeviceButton && ToolTip.GetTip(button) is (null or Placeholder))
                Attach(button);
        }
    }

    /// <summary>Hooks a single button, for a layout that creates its buttons from a template. Hooking it
    /// again changes nothing.</summary>
    public static void Attach(Button button)
    {
        ToolTip.SetTip(button, Placeholder);
        ToolTip.RemoveToolTipOpeningHandler(button, OnToolTipOpening);
        ToolTip.AddToolTipOpeningHandler(button, OnToolTipOpening);
    }

    private static void OnToolTipOpening(object sender, CancelRoutedEventArgs e)
    {
        if (sender is not Button button)
            return;

        string text = Describe(button);
        if (text == null)
        {
            e.Cancel = true;
            return;
        }

        ToolTip.SetTip(button, text);
        FollowFn(button);
    }

    /// <summary>Keeps the open tooltip of <paramref name="button"/> current while fn is pressed or
    /// released. Ends when the tooltip closes.</summary>
    private static void FollowFn(Button button)
    {
        if (button.CommandParameter is not LoupedeckButton model)
            return;

        model.PropertyChanged += OnModelChanged;
        // Not the closing event: it is not raised when the button leaves the window.
        button.PropertyChanged += OnButtonChanged;

        // The controller sets this on the UI thread.
        void OnModelChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(LoupedeckButton.ShowFnFace))
                return;

            // Null for a control that has only an fn binding, once fn is released.
            if (Describe(button) is { } text)
                ToolTip.SetTip(button, text);
            else
                ToolTip.SetIsOpen(button, false);
        }

        void OnButtonChanged(object sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property != ToolTip.IsOpenProperty || ToolTip.GetIsOpen(button))
                return;

            model.PropertyChanged -= OnModelChanged;
            button.PropertyChanged -= OnButtonChanged;
        }
    }

    /// <summary>The tooltip text of <paramref name="button"/>, or null when it has nothing to show.</summary>
    private static string Describe(Button button)
    {
        // A button from a template has its key as data context, the layout around it the view model.
        MainWindowViewModel viewModel = button.GetSelfAndLogicalAncestors()
            .OfType<Control>().Select(control => control.DataContext).OfType<MainWindowViewModel>().FirstOrDefault();
        if (viewModel == null)
            return null;

        return button.CommandParameter switch
        {
            TouchButton { IsFolderNavTile: true } => null,
            RotaryButton dial => viewModel.DescribeRotary(dial),
            StatefulButton { ShowFnFace: true } shifted => viewModel.DescribeCommand(shifted.ActiveState?.FnCommand),
            LoupedeckButton other => viewModel.DescribeCommand(other.Command),
            _ => null
        };
    }
}
