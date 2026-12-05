using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LoupixDeck.Localization;
using LoupixDeck.Services.Ffmpeg;
using LoupixDeck.Utils;

namespace LoupixDeck.ViewModels;

/// <summary>
/// Shared state behind the "ffmpeg missing" hint (issue #737): whether ffmpeg was found, the
/// Install button and its status line, and the optional path to an ffmpeg chosen by hand. Used by
/// the screensaver settings and the wallpaper settings.
/// </summary>
public sealed partial class FfmpegSetupViewModel : ObservableObject
{
    public FfmpegSetupViewModel()
    {
        CustomPath = UiSettingsStore.GetString(FfmpegDetector.CustomPathKey) ?? string.Empty;

        // The first probe can block briefly; keep it off the UI thread.
        _ = Task.Run(() =>
        {
            string path = FfmpegDetector.ResolvedPath;
            Dispatcher.UIThread.Post(() => ApplyProbe(path));
        });
    }

    /// <summary>Whether ffmpeg was found. Assumed true until the probe answers, so the hint only shows once we're sure.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMissing))]
    [NotifyPropertyChangedFor(nameof(ResolvedPathText))]
    public partial bool IsAvailable { get; set; } = true;

    public bool IsMissing => !IsAvailable;

    /// <summary>The ffmpeg in use, for the settings row. Empty while none is found.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ResolvedPathText))]
    public partial string ResolvedPath { get; set; } = string.Empty;

    /// <summary>Which ffmpeg is in use, or that none was found. Empty until the probe answers.</summary>
    public string ResolvedPathText => IsAvailable
        ? (string.IsNullOrEmpty(ResolvedPath) ? string.Empty : Loc.Tr("Ffmpeg_InUse", ResolvedPath))
        : Loc.Tr("Ffmpeg_NotFound");

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InstallCommand))]
    [NotifyCanExecuteChangedFor(nameof(BrowseCommand))]
    public partial bool IsBusy { get; set; }

    /// <summary>Progress or result of the last install, shown under the button.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    public partial string StatusText { get; set; } = string.Empty;

    public bool HasStatus => !string.IsNullOrEmpty(StatusText);

    /// <summary>Download progress in percent, for the progress bar.</summary>
    [ObservableProperty]
    public partial double ProgressPercent { get; set; }

    /// <summary>True while a download reports its size; the bar runs indeterminate otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsProgressUnknown))]
    public partial bool IsProgressKnown { get; set; }

    public bool IsProgressUnknown => !IsProgressKnown;

    /// <summary>
    /// Path to an ffmpeg executable (or its folder) set by hand. Empty means automatic. Stored in
    /// <c>ui-settings.json</c>, since it belongs to the machine and not to a device.
    /// </summary>
    [ObservableProperty]
    public partial string CustomPath { get; set; }

    partial void OnCustomPathChanged(string value)
    {
        string trimmed = value?.Trim() ?? string.Empty;
        if (trimmed == (UiSettingsStore.GetString(FfmpegDetector.CustomPathKey) ?? string.Empty))
        {
            return;
        }

        UiSettingsStore.Set(FfmpegDetector.CustomPathKey, trimmed.Length == 0 ? null : trimmed);
        _ = RefreshAsync();
    }

    private bool CanRun() => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task InstallAsync()
    {
        IsBusy = true;
        StatusText = Loc.Tr("Ffmpeg_StatusStarting");
        try
        {
            Progress<FfmpegInstallProgress> progress = new(report =>
            {
                StatusText = report.Text;
                ProgressPercent = (report.Fraction ?? 0) * 100;
                IsProgressKnown = report.Fraction is not null;
            });
            FfmpegInstallOutcome outcome = await Task.Run(() => FfmpegInstaller.InstallAsync(progress, CancellationToken.None));
            ApplyProbe(await Task.Run(() => FfmpegDetector.ResolvedPath));

            // A Progress<T> report can still be queued behind this line; set the result after it.
            await Dispatcher.UIThread.InvokeAsync(() => StatusText = outcome switch
            {
                FfmpegInstallOutcome.Installed => Loc.Tr("Ffmpeg_StatusInstalled"),
                FfmpegInstallOutcome.Cancelled => Loc.Tr("Ffmpeg_StatusCancelled"),
                FfmpegInstallOutcome.OpenedInstructions => Loc.Tr("Ffmpeg_StatusOpenedInstructions"),
                _ => Loc.Tr("Ffmpeg_StatusFailed"),
            }, DispatcherPriority.Background);
        }
        finally
        {
            IsBusy = false;
            IsProgressKnown = false;
            ProgressPercent = 0;
        }
    }

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task BrowseAsync()
    {
        string path = await FileDialogHelper.OpenAnyFileDialog(Loc.Tr("Ffmpeg_ChooseExecutable"));
        if (!string.IsNullOrEmpty(path))
        {
            CustomPath = path;
        }
    }

    [RelayCommand]
    private void ClearCustomPath()
    {
        CustomPath = string.Empty;
    }

    private async Task RefreshAsync()
    {
        IsBusy = true;
        try
        {
            ApplyProbe(await Task.Run(() =>
            {
                FfmpegDetector.Refresh();
                return FfmpegDetector.ResolvedPath;
            }));
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ApplyProbe(string path)
    {
        IsAvailable = path != null;
        ResolvedPath = path ?? string.Empty;
    }
}
