using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LoupixDeck.Commands;
using LoupixDeck.Localization;
using LoupixDeck.Models;
using LoupixDeck.Models.Portable;
using LoupixDeck.Registry;
using LoupixDeck.Services;
using LoupixDeck.Services.PluginStore;
using LoupixDeck.Services.Portable;
using LoupixDeck.Services.ProfileStore;
using LoupixDeck.Utils;
using LoupixDeck.ViewModels.Base;

namespace LoupixDeck.ViewModels.ProfileStore;

/// <summary>
/// The community profile store (issue #587): the shared profiles, workspaces and pages of the
/// LoupixDeck.Profiles repository. Read-only and one way: an entry is downloaded, verified and handed to
/// the regular import preview, which decides where it goes and what it needs.
/// </summary>
public sealed partial class ProfileStoreViewModel : DialogViewModelBase<DialogResult>, IAsyncInitViewModel
{
    private readonly IProfileStoreService _store;
    private readonly IDialogService _dialogService;
    private readonly ResolvedDevice _device;

    /// <summary>Lets the rows stop waiting for their previews once they are replaced or the window closes.</summary>
    private CancellationTokenSource _previewLoads;

    /// <summary>Every entry of the list, in list order.</summary>
    private readonly List<ProfileStoreRowViewModel> _allItems = [];

    public ProfileStoreViewModel(IProfileStoreService store, IDialogService dialogService, ResolvedDevice device)
    {
        _store = store;
        _dialogService = dialogService;
        _device = device;
        Items = [];
    }

    /// <summary>
    /// Shows the store. Returns true when at least one entry was imported, so the caller can redraw
    /// what lists profiles and workspaces.
    /// </summary>
    public static async Task<bool> ShowAsync(IDialogService dialogService)
    {
        ProfileStoreViewModel store = null;
        await dialogService.ShowDialogAsync<ProfileStoreViewModel, DialogResult>(vm => store = vm);
        return store?.ImportedAny == true;
    }

    public event Action CloseWindow;

    /// <summary>True once an entry was imported while the window was open.</summary>
    public bool ImportedAny { get; private set; }

    /// <summary>What the window shows: the entries narrowed by device, platform and search.</summary>
    public ObservableCollection<ProfileStoreRowViewModel> Items { get; }

    public string DeviceName => _device.Info.Name;

    [ObservableProperty]
    public partial string SearchText { get; set; }

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    /// <summary>Off by default: a package from another device fits its keys and dials, not these.</summary>
    [ObservableProperty]
    public partial bool ShowAllDevices { get; set; }

    partial void OnShowAllDevicesChanged(bool value) => ApplyFilter();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand))]
    [NotifyCanExecuteChangedFor(nameof(ImportCommand))]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand))]
    [NotifyCanExecuteChangedFor(nameof(ImportCommand))]
    public partial bool IsImporting { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    public partial string StatusText { get; set; }

    public bool HasStatus => !string.IsNullOrEmpty(StatusText);

    /// <summary>Why the list could not be downloaded, and whether an older copy is shown.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotice))]
    public partial string NoticeText { get; set; }

    public bool HasNotice => !string.IsNullOrEmpty(NoticeText);

    /// <summary>True when the list is loaded but nothing passes the filters.</summary>
    public bool HasNoMatches => !IsLoading && _allItems.Count > 0 && Items.Count == 0;

    /// <summary>True when filters hide entries; the hint then points at "Show all devices".</summary>
    public bool HasHiddenDeviceEntries => !ShowAllDevices && _allItems.Any(r => r.Fit == DeviceFit.None && r.MatchesSearch(SearchText));

    public IAsyncRelayCommand RefreshCommand => field ??= Relay.Create(() => LoadAsync(force: true),
        () => !IsLoading && !IsImporting);

    public IAsyncRelayCommand<ProfileStoreRowViewModel> ImportCommand =>
        field ??= Relay.Create<ProfileStoreRowViewModel>(ImportAsync, _ => !IsLoading && !IsImporting);

    public IRelayCommand<ProfileStoreRowViewModel> OpenPageCommand =>
        field ??= Relay.Create<ProfileStoreRowViewModel>(row =>
        {
            if (row is not null)
                OpenUrlCommand.TryOpen(row.Entry.FolderUrl);
        });

    public IRelayCommand OpenRepositoryCommand => field ??= Relay.Create(() =>
        OpenUrlCommand.TryOpen($"https://github.com/{ProfileStoreService.Repository}"));

    public IRelayCommand CloseCommand => field ??= Relay.Create(() =>
    {
        Cancel();
        CloseWindow?.Invoke();
    });

    public Task InitializeAsync() => LoadAsync(force: false);

    /// <summary>Stops the preview downloads the rows still wait for. Called when the window closes.</summary>
    public void OnClosed() => _previewLoads?.Cancel();

    private async Task LoadAsync(bool force)
    {
        IsLoading = true;
        StatusText = null;
        NoticeText = null;
        try
        {
            ProfileStoreResult result = await _store.GetEntriesAsync(force);

            if (result.Error is not null)
            {
                NoticeText = !result.IsFromCache
                    ? result.Error
                    : result.CacheTime is { } time
                        ? Loc.Tr("ProfileStore_CachedNotice", time.ToLocalTime().ToString("g"))
                        : Loc.Tr("ProfileStore_CachedNoticeNoTime");
            }

            _previewLoads?.Cancel();
            _previewLoads = new CancellationTokenSource();

            // Models with the same keys, dials and strips share packages: the Loupedeck Live and the
            // Razer Stream Controller are the same hardware under two names. The Loupedeck CT has the
            // same upper part plus a wheel and extra buttons, so its packages fit only partially.
            Dictionary<string, DeviceRegistry.DeviceInfo> sameUpperPart = DeviceRegistry.SupportedDevices
                .Where(d => d.Geometry == _device.Info.Geometry)
                .Append(_device.Info)
                .DistinctBy(d => d.Slug, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(d => d.Slug, StringComparer.OrdinalIgnoreCase);

            _allItems.Clear();
            _allItems.AddRange(result.Entries
                .Select(e => new ProfileStoreRowViewModel(e, Fit(e), _device.Info.HasWheel))
                .OrderBy(r => r.Fit)
                .ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase));

            foreach (ProfileStoreRowViewModel row in _allItems)
                _ = row.LoadPreviewAsync(_previewLoads.Token);

            if (_allItems.Count == 0 && result.Error is null)
                StatusText = Loc.Tr("ProfileStore_Empty");

            DeviceFit Fit(ProfileCatalogEntry entry)
            {
                if (entry.Device?.Slug is not { } slug
                    || !sameUpperPart.TryGetValue(slug, out DeviceRegistry.DeviceInfo madeFor)
                    || !entry.SupportsCurrentPlatform())
                    return DeviceFit.None;

                return madeFor.HasWheel == _device.Info.HasWheel ? DeviceFit.Exact : DeviceFit.Partial;
            }
        }
        finally
        {
            IsLoading = false;
            ApplyFilter();
        }
    }

    private void ApplyFilter()
    {
        Items.Clear();
        foreach (ProfileStoreRowViewModel row in _allItems)
        {
            if ((ShowAllDevices || row.Fit != DeviceFit.None) && row.MatchesSearch(SearchText))
                Items.Add(row);
        }

        OnPropertyChanged(nameof(HasNoMatches));
        OnPropertyChanged(nameof(HasHiddenDeviceEntries));
    }

    private async Task ImportAsync(ProfileStoreRowViewModel row)
    {
        if (row is null)
            return;

        IsImporting = true;
        row.IsBusy = true;
        StatusText = Loc.Tr("ProfileStore_Downloading", row.Name);
        string packagePath = null;
        try
        {
            ProfileDownloadResult download = await _store.DownloadAsync(row.Entry);
            if (!download.Success)
            {
                StatusText = download.Error;
                return;
            }

            packagePath = download.PackagePath;
            StatusText = null;

            ProfilePackageResult result = await ProfileImportViewModel.ShowAsync(_dialogService, packagePath);
            if (result is null)
                return;

            if (result.Success)
                ImportedAny = true;

            // Same report as the header's import: a clean import just shows up in the selectors.
            if (result.Success && result.Warnings.Count == 0 && result.LayoutTemplate is not { ButtonsChanged: > 0 })
            {
                StatusText = Loc.Tr("ProfileStore_Imported", row.Name);
                return;
            }

            string message = string.Join(Environment.NewLine, result.ReportLines());
            await _dialogService.ShowDialogAsync<ConfirmDialogViewModel, DialogResult>(vm =>
                vm.Configure(message, title: Loc.Tr("MainWindow_ImportPackageResultTitle"),
                    confirmText: Loc.Tr("Confirm_Ok"), showCancel: false));
        }
        finally
        {
            _store.DeleteDownload(packagePath);
            row.IsBusy = false;
            IsImporting = false;
        }
    }
}

/// <summary>How well a store entry fits the connected device. Ordered best first.</summary>
public enum DeviceFit
{
    /// <summary>Made on this model, or on one with the same keys, dials and strips.</summary>
    Exact,

    /// <summary>Same upper part, but one of the two models has the wheel and the extra buttons.</summary>
    Partial,

    /// <summary>Another layout or another system.</summary>
    None
}

/// <summary>One entry of the community profile list.</summary>
public sealed partial class ProfileStoreRowViewModel : ObservableObject
{
    /// <param name="deviceHasWheel">True when the connected device has the wheel; says which way a partial fit goes.</param>
    public ProfileStoreRowViewModel(ProfileCatalogEntry entry, DeviceFit fit, bool deviceHasWheel)
    {
        Entry = entry;
        Fit = fit;
        _deviceHasWheel = deviceHasWheel;
        ImageUrls = new[] { entry.Preview }
            .Concat(entry.Screenshots ?? [])
            .Where(IsHttpsUrl)
            .Distinct()
            .ToList();
    }

    private readonly bool _deviceHasWheel;

    /// <summary>The preview first, then the screenshots; only HTTPS URLs.</summary>
    private IReadOnlyList<string> ImageUrls { get; }

    /// <summary>Cancels the image downloads when the store closes or refreshes.</summary>
    private CancellationToken _imageCancellation;

    public ProfileCatalogEntry Entry { get; }

    public string Name => Entry.DisplayName;

    public string Description => Entry.Description;

    /// <summary>"by Author · 1.0.0".</summary>
    public string MetaText => string.Join(" · ", new[]
    {
        string.IsNullOrWhiteSpace(Entry.Author) ? null : Loc.Tr("PluginStore_ByAuthor", Entry.Author),
        Entry.Version
    }.Where(s => !string.IsNullOrWhiteSpace(s)));

    public string KindText => Entry.Kind switch
    {
        nameof(PackageKind.Profile) => Loc.Tr("ProfileStore_KindProfile"),
        nameof(PackageKind.Workspace) => Loc.Tr("ProfileStore_KindWorkspace"),
        nameof(PackageKind.TouchPage) => Loc.Tr("ProfileStore_KindTouchPage"),
        nameof(PackageKind.RotaryPage) => Loc.Tr("ProfileStore_KindRotaryPage"),
        _ => Entry.Kind ?? string.Empty
    };

    /// <summary>"Loupedeck Live · Windows, Linux".</summary>
    public string DeviceText
    {
        get
        {
            string device = DeviceName;
            string platforms = Entry.Platforms is { Count: > 0 }
                ? string.Join(", ", Entry.Platforms)
                : Loc.Tr("ProfileStore_AllPlatforms");
            return $"{device} · {platforms}";
        }
    }

    public string TagsText => Entry.Tags is { Count: > 0 } tags ? string.Join("  ", tags.Select(t => "#" + t)) : string.Empty;

    public bool HasTags => TagsText.Length > 0;

    public string PluginsText => Entry.RequiredPlugins is { Count: > 0 } plugins
        ? Loc.Tr("ProfileStore_NeedsPlugins", string.Join(", ", plugins.Select(p => p.Name ?? p.Id)))
        : string.Empty;

    public bool HasPlugins => PluginsText.Length > 0;

    public string LicenseText => Loc.Tr("ProfileStore_License",
        string.IsNullOrWhiteSpace(Entry.License) ? "CC-BY-4.0" : Entry.License);

    private string DeviceName => Entry.Device?.Name ?? Entry.Device?.Slug ?? Loc.Tr("ProfileStore_UnknownDevice");

    /// <summary>How well the entry fits this device and this system.</summary>
    public DeviceFit Fit { get; }

    /// <summary>Why the entry may not fit fully. A partial fit is listed by default, the rest only with "Show all devices".</summary>
    public string MismatchText => Fit switch
    {
        DeviceFit.Exact => string.Empty,
        DeviceFit.Partial => _deviceHasWheel
            ? Loc.Tr("ProfileStore_PartialFitUnassigned", DeviceName)
            : Loc.Tr("ProfileStore_PartialFitUnused", DeviceName),
        _ => Entry.SupportsCurrentPlatform()
            ? Loc.Tr("ProfileStore_OtherDevice")
            : Loc.Tr("ProfileStore_OtherPlatform")
    };

    public bool HasMismatch => Fit != DeviceFit.Exact;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    public partial bool IsBusy { get; set; }

    public bool IsIdle => !IsBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPreview))]
    public partial Bitmap Preview { get; set; }

    public bool HasPreview => Preview is not null;

    /// <summary>Which of <see cref="ImageUrls"/> is shown.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ImageCounterText))]
    public partial int ImageIndex { get; set; }

    /// <summary>True when the entry has screenshots besides the preview, so the arrows show.</summary>
    public bool HasMultipleImages => ImageUrls.Count > 1;

    /// <summary>"2 / 5".</summary>
    public string ImageCounterText => $"{ImageIndex + 1} / {ImageUrls.Count}";

    public IRelayCommand PreviousImageCommand => field ??= Relay.Create(() => ShowImage(ImageIndex - 1));

    public IRelayCommand NextImageCommand => field ??= Relay.Create(() => ShowImage(ImageIndex + 1));

    /// <summary>Case-insensitive match on name, description, author and tags.</summary>
    public bool MatchesSearch(string search)
    {
        if (string.IsNullOrWhiteSpace(search))
            return true;

        string term = search.Trim();
        return Contains(Entry.Name) || Contains(Entry.Description) || Contains(Entry.Author)
               || Entry.Tags?.Any(Contains) == true;

        bool Contains(string value) => value?.Contains(term, StringComparison.CurrentCultureIgnoreCase) == true;
    }

    public Task LoadPreviewAsync(CancellationToken cancellation)
    {
        _imageCancellation = cancellation;
        return LoadImageAsync(0);
    }

    /// <summary>Steps through the images, wrapping at both ends. Each one is fetched on first view.</summary>
    private void ShowImage(int index)
    {
        if (ImageUrls.Count < 2)
            return;

        ImageIndex = ((index % ImageUrls.Count) + ImageUrls.Count) % ImageUrls.Count;
        _ = LoadImageAsync(ImageIndex);
    }

    private async Task LoadImageAsync(int index)
    {
        if (index >= ImageUrls.Count)
            return;

        try
        {
            // Same in-session image cache as the plugin icons: a refresh does not fetch every image again.
            Bitmap image = await PluginStoreIconCache.GetAsync(ImageUrls[index], _imageCancellation);

            // Fast clicks: only the image still selected may land.
            if (index == ImageIndex && image is not null)
                Preview = image;
        }
        catch (OperationCanceledException)
        {
            // The row is gone; the download carries on and stays in the cache.
        }
    }

    private static bool IsHttpsUrl(string url) =>
        !string.IsNullOrWhiteSpace(url) && Uri.TryCreate(url, UriKind.Absolute, out Uri uri)
                                        && uri.Scheme == Uri.UriSchemeHttps;
}
