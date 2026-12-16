using Avalonia.Controls;
using Avalonia.Interactivity;
using LoupixDeck.ViewModels;

namespace LoupixDeck.Views;

/// <summary>
/// Edits the variables all macros share (#794). Opened from the macro editor and bound to its
/// view model, so changes are saved and undone together with the macros.
/// </summary>
public partial class GlobalVariablesDialog : Window
{
    public GlobalVariablesDialog() : this(null)
    {
    }

    public GlobalVariablesDialog(MacroEditorViewModel vm)
    {
        if (vm != null)
            DataContext = vm;

        InitializeComponent();
    }

    /// <summary>
    /// Keeps the dialog open while a name is invalid: nothing is saved in that state, and the
    /// message is only visible here.
    /// </summary>
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (e.CloseReason == WindowCloseReason.WindowClosing &&
            DataContext is MacroEditorViewModel { HasGlobalVariableMessage: true })
        {
            e.Cancel = true;
        }

        base.OnClosing(e);
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
