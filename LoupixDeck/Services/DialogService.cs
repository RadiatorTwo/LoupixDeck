using Avalonia.Controls;
using LoupixDeck.Models;
using LoupixDeck.Utils;
using LoupixDeck.ViewModels.Base;
using Microsoft.Extensions.DependencyInjection;

namespace LoupixDeck.Services;

public interface IDialogService
{
    Task<DialogResult> ShowDialogAsync<TViewModel, TResult>(Action<TViewModel> initializer = null)
        where TViewModel : IDialogViewModel;

    void Register<TViewModel, TWindow>()
        where TWindow : Window;
}

public class DialogService(IServiceProvider serviceProvider) : IDialogService
{
    private readonly Dictionary<Type, Type> _viewModelToWindowMap = new();

    public void Register<TViewModel, TWindow>()
        where TWindow : Window
    {
        _viewModelToWindowMap[typeof(TViewModel)] = typeof(TWindow);
    }

    public async Task<DialogResult> ShowDialogAsync<TViewModel, TResult>(Action<TViewModel> initializer = null)
        where TViewModel : IDialogViewModel
    {
        var viewModel = serviceProvider.GetRequiredService<TViewModel>();
        initializer?.Invoke(viewModel);

        if (!_viewModelToWindowMap.TryGetValue(typeof(TViewModel), out var windowType))
            throw new InvalidOperationException($"No window registered for {typeof(TViewModel).Name}");

        // Prefer a (ViewModel) ctor so the window can set DataContext *before*
        // InitializeComponent runs — that prevents spurious binding warnings on
        // $parent[Window].DataContext.X during the first XAML evaluation pass.
        Window window;
        var ctorWithVm = windowType.GetConstructor(new[] { typeof(TViewModel) });
        if (ctorWithVm != null)
        {
            window = (Window)ctorWithVm.Invoke(new object[] { viewModel })!;
        }
        else
        {
            window = (Window)Activator.CreateInstance(windowType)!;
            window.DataContext = viewModel;
        }
        window.WindowStartupLocation = WindowStartupLocation.CenterOwner;

        if (viewModel is IAsyncInitViewModel asyncInit)
        {
            // Kick off async init without blocking. The sync prefix of
            // InitializeAsync (before its first await) runs immediately so
            // bindings that read initial collection references stay valid.
            _ = asyncInit.InitializeAsync();
        }

        // A dialog opened from another dialog must be its child. Parented to the main window, it
        // is a sibling of the open dialog, and GNOME stacks it behind that dialog, where it
        // cannot be reached (issue #762).
        Window owner = ResolveOwner();
        OpenDialogs.Add(window);
        try
        {
            await window.ShowDialog(owner);
        }
        finally
        {
            OpenDialogs.Remove(window);
        }

        // The window is gone, so nothing can set the result any more. A dialog closed by
        // the title bar's X — or one that simply closes without confirming, like About —
        // never called Confirm/Cancel, and awaiting its task below would then hang
        // forever: the caller's AsyncRelayCommand stays "running", which leaves the menu
        // entry that opened it permanently disabled (issue #201). Treat any such close as
        // a cancel; a result the view model already set wins (TrySetResult).
        viewModel.DialogResult.TrySetResult(Models.DialogResult.Cancel());

        return await viewModel.DialogResult.Task;
    }

    /// <summary>
    /// The dialogs this service has open, innermost last. Shared by every device's service, since
    /// all of them parent to the same windows.
    /// </summary>
    private static readonly List<Window> OpenDialogs = [];

    /// <summary>
    /// The owner for a new dialog: the innermost open dialog, else the main window. An open dialog
    /// is modal, so the new one can only have come from it.
    /// </summary>
    private static Window ResolveOwner() =>
        OpenDialogs.LastOrDefault(w => w.IsVisible) ?? WindowHelper.GetMainWindow();
}