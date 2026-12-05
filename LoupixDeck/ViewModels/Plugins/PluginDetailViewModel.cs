using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LoupixDeck.Commands;
using LoupixDeck.Localization;
using LoupixDeck.PluginSdk;
using LoupixDeck.Services.PluginStore;
using LoupixDeck.Services.Plugins;
using LoupixDeck.Utils;
using LoupixDeck.ViewModels.Base;

namespace LoupixDeck.ViewModels.Plugins;

/// <summary>
/// The detail pane: one plugin's manifest header and its generated settings form.
///
/// The form is built from what the plugin declares, not written by hand, so everything here is
/// derived from <see cref="IPluginSettingsPage.SettingsSchema"/> and rebuilt whenever that
/// schema can have changed.
/// </summary>
public sealed partial class PluginDetailViewModel : ViewModelBase
{
    private readonly LoadedPlugin _plugin;
    private IPluginSettingsPage _page;
    private IPluginSettings _settings;

    private readonly Func<Task> _recheckRequirements;

    /// <param name="recheckRequirements">Asks the host to evaluate the plugin requirements again.</param>
    /// <param name="findCatalogRepository">The repository the store catalog names for a plugin id;
    /// the project page of a store-managed plugin whose manifest names none.</param>
    public PluginDetailViewModel(LoadedPlugin plugin, Func<Task> recheckRequirements = null,
        Func<string, string> findCatalogRepository = null)
    {
        _plugin = plugin;
        _recheckRequirements = recheckRequirements;

        PluginManifest manifest = plugin.Manifest;
        _name = manifest?.Name ?? plugin.Directory;
        PluginId = manifest?.Id;
        Author = manifest?.Author;
        Version = manifest?.Version;
        SdkVersion = manifest?.SdkVersion;
        _description = manifest?.Description;
        ProjectUrl = ResolveProjectUrl(plugin, findCatalogRepository)?.AbsoluteUri;
        Icon = LoadIcon(plugin);

        BuildForm();
        RefreshRequirements();

        LocalizationManager.Instance.PropertyChanged += OnLanguageChanged;
    }

    /// <summary>Stops following language changes. Called when the page drops this pane.</summary>
    public void Detach()
    {
        LocalizationManager.Instance.PropertyChanged -= OnLanguageChanged;

        // A new pane is built for every selection, so its icon goes with it. The page has already
        // bound the next pane's, and the compositor keeps its own reference to a frame it still draws.
        Icon?.Dispose();
    }

    /// <summary>Plugin texts are looked up at display time, so a language switch only has to
    /// re-raise them; rebuilding the form would throw pending edits away.</summary>
    private void OnLanguageChanged(object sender, PropertyChangedEventArgs e)
    {
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(DescriptionText));
        RefreshRequirements();
        foreach (PluginSettingGroupViewModel group in Groups)
            group.RefreshTexts();
        Connection?.RefreshTexts();
    }

    public LoadedPlugin Plugin => _plugin;

    // ---------- Header ----------

    private readonly string _name;
    private readonly string _description;

    public string Name => LocalizationManager.Instance.TrText(_name, PluginId);

    public string PluginId { get; }

    public string Author { get; }

    public string Version { get; }

    public string SdkVersion { get; }

    public string DescriptionText => LocalizationManager.Instance.TrText(_description, PluginId);

    public string ProjectUrl { get; }

    public Bitmap Icon { get; }

    public bool HasIcon => Icon != null;

    public bool HasDescription => !string.IsNullOrWhiteSpace(_description);

    public bool HasProjectUrl => ProjectUrl != null;

    public bool HasPluginId => !string.IsNullOrWhiteSpace(PluginId);

    /// <summary>Author, version and SDK version from whatever the manifest actually carries -
    /// every field is optional, so a sparse manifest simply shows less.</summary>
    public string SubtitleText
    {
        get
        {
            List<string> parts = [];
            if (!string.IsNullOrWhiteSpace(Author))
                parts.Add(Loc.Tr("PluginStore_ByAuthor", Author));
            if (!string.IsNullOrWhiteSpace(Version))
                parts.Add($"v{Version}");
            if (!string.IsNullOrWhiteSpace(SdkVersion))
                parts.Add(Loc.Tr("Plugins_SdkVersion", SdkVersion));

            return string.Join("  ·  ", parts);
        }
    }

    /// <summary>A user copy that overrides a built-in names the version it replaced, so
    /// resetting to the built-in makes sense before it is pressed.</summary>
    public bool IsBundledOverride => _plugin.BundledFallbackVersion != null;

    public string BundledFallbackText => IsBundledOverride
        ? Loc.Tr("Plugins_OverridesBuiltIn", _plugin.BundledFallbackVersion)
        : null;

    // ---------- Load state ----------

    public bool IsLoaded => _plugin.Status == PluginLoadStatus.Loaded;

    /// <summary>Why a plugin is not running, in its own words when it said so.</summary>
    public string FailureText => IsLoaded
        ? null
        : _plugin.FailureReason ?? InstalledPluginRowViewModel.DescribeStatus(_plugin.Status);

    public bool HasFailure => !IsLoaded;

    // ---------- Requirements (issue #315) ----------

    /// <summary>The requirements of the plugin that are not met right now, in its own words
    /// (translated through the plugin's strings).</summary>
    public ObservableCollection<PluginRequirementItem> UnmetRequirements { get; } = [];

    public bool HasUnmetRequirements => UnmetRequirements.Count > 0;

    /// <summary>Evaluates the requirements again on demand, for the user who just fixed what was
    /// missing (issue #315). Disabled while a check is running.</summary>
    public IAsyncRelayCommand RecheckRequirementsCommand => field ??= Relay.Create(RecheckRequirementsAsync);

    private async Task RecheckRequirementsAsync()
    {
        if (_recheckRequirements != null)
            await _recheckRequirements();

        // The host only announces a change; a check that found the same state still has to end
        // with a current pane.
        RefreshRequirements();
    }

    /// <summary>Re-reads <see cref="LoadedPlugin.Requirements"/>; called when the host evaluated
    /// them again and when the language changed.</summary>
    public void RefreshRequirements()
    {
        LocalizationManager loc = LocalizationManager.Instance;
        string Translate(string text) => string.IsNullOrWhiteSpace(text) ? text : loc.TrText(text, PluginId);

        UnmetRequirements.Clear();
        foreach (PluginRequirement requirement in _plugin.Requirements.Where(r => !r.IsMet))
        {
            UnmetRequirements.Add(new PluginRequirementItem(
                Translate(requirement.Name), Translate(requirement.Message), Translate(requirement.InstallHint)));
        }

        OnPropertyChanged(nameof(HasUnmetRequirements));
    }

    // ---------- Generated form ----------

    public ObservableCollection<PluginSettingGroupViewModel> Groups { get; } = [];

    public PluginConnectionViewModel Connection { get; private set; }

    public bool HasConnection => Connection != null;

    /// <summary>True when the plugin is running but declares nothing to configure.</summary>
    public bool HasNoSettings => IsLoaded && Groups.Count == 0 && Connection == null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    public partial string StatusText { get; set; }

    public bool HasStatus => !string.IsNullOrWhiteSpace(StatusText);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedChanges))]
    [NotifyPropertyChangedFor(nameof(UnsavedText))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    [NotifyCanExecuteChangedFor(nameof(DiscardCommand))]
    public partial int DirtyCount { get; set; }

    public bool HasUnsavedChanges => DirtyCount > 0;

    public string UnsavedText => DirtyCount switch
    {
        <= 0 => null,
        1 => Loc.Tr("Plugins_UnsavedOne"),
        _ => Loc.Tr("Plugins_UnsavedMany", DirtyCount)
    };

    public IRelayCommand SaveCommand => field ??= Relay.Create(Save, () => HasUnsavedChanges);

    public IRelayCommand DiscardCommand => field ??= Relay.Create(Discard, () => HasUnsavedChanges);

    public IRelayCommand OpenProjectPageCommand => field ??= Relay.Create(() => OpenUrlCommand.TryOpen(ProjectUrl));

    /// <summary>Throws the pending edits away without asking. Used when the page moves on to
    /// another plugin after the user chose to lose them.</summary>
    public void DiscardChanges() => Discard();

    /// <summary>
    /// Builds the page again from what the plugin declares now, keeping the message each card
    /// shows. Used when the plugin asked for it (<see cref="IPluginHost.RequestSettingsRefresh"/>).
    /// </summary>
    public void Rebuild() => RebuildKeeping(null);

    /// <summary>Whether one of the page's buttons is still running; a rebuild would replace it.</summary>
    public bool IsActionRunning => Cards().Any(card => card.Actions.Any(action => action.IsRunning));

    private IEnumerable<PluginConnectionViewModel> Cards() =>
        Groups.Select(group => group.Buttons).Append(Connection).Where(card => card != null);

    /// <summary>
    /// Rebuilds the page and puts every card's message back where it belongs, plus the message
    /// of the button that just ran (<paramref name="pressed"/>; its card may already have been
    /// replaced by a refresh while it ran). A message whose card is gone goes to the top.
    /// </summary>
    private void RebuildKeeping((string Section, string Text, bool Failed)? pressed)
    {
        List<(string Section, string Text, bool Failed)> messages = Groups
            .Where(group => group.Buttons is { HasResult: true })
            .Select(group => (group.Key, group.Buttons.ResultText, group.Buttons.IsFailure))
            .ToList();
        if (Connection is { HasResult: true })
            messages.Add((null, Connection.ResultText, Connection.IsFailure));
        if (pressed != null)
        {
            messages.RemoveAll(m => m.Section == pressed.Value.Section);
            messages.Add(pressed.Value);
        }

        BuildForm();

        foreach ((string section, string text, bool failed) in messages)
            PlaceMessage(section, text, failed);
    }

    /// <summary>Shows a message in the card of <paramref name="section"/>, or at the top when that card is gone.</summary>
    private void PlaceMessage(string section, string text, bool failed)
    {
        string target = PluginFormLayout.CarryTarget(section, _sections);
        PluginConnectionViewModel card = target == null
            ? Connection
            : Groups.FirstOrDefault(group => group.Key == target)?.Buttons;
        if (card == null && target == null && IsLoaded && _page != null)
        {
            // The top has no buttons of its own; give the message a surface anyway.
            Connection = new PluginConnectionViewModel { ShowTitle = false };
            RaiseFormState();
            card = Connection;
        }

        if (card == null)
            return;

        card.ResultText = text;
        card.IsFailure = failed;
    }

    private IReadOnlyList<FormSection> _sections = [];

    /// <summary>(Re)builds the groups from the schema the plugin declares right now.</summary>
    private void BuildForm()
    {
        foreach (PluginSettingGroupViewModel group in Groups)
        {
            foreach (PluginSettingRowViewModel row in group.Rows)
                row.PropertyChanged -= OnRowChanged;
        }

        Groups.Clear();
        Connection = null;
        _sections = [];

        _page = _plugin.Instance as IPluginSettingsPage;
        _settings = _plugin.Host?.Settings;

        if (!IsLoaded || _page == null || _settings == null)
        {
            DirtyCount = 0;
            RaiseFormState();
            return;
        }

        FormLayout layout = PluginFormLayout.Arrange(_page.SettingsSchema, _page.SettingsActions);
        _sections = layout.Sections;
        bool sectionsHaveButtons = layout.Sections.Any(section => section.Actions.Count > 0);

        foreach (FormSection section in layout.Sections)
        {
            PluginSettingGroupViewModel group = new(section.Key, section.Title, section.Description, section.Status, PluginId);
            foreach (PluginSettingDescriptor descriptor in section.Fields)
            {
                PluginSettingRowViewModel row = PluginSettingRowViewModel.Create(descriptor, PluginId);
                row.Load(_settings);
                row.PropertyChanged += OnRowChanged;
                group.Rows.Add(row);
            }

            if (section.Actions.Count > 0)
                group.Buttons = CreateCard(section.Actions, section.Key, showTitle: false);

            Groups.Add(group);
        }

        if (layout.HeaderActions.Count > 0)
            Connection = CreateCard(layout.HeaderActions, null, showTitle: !sectionsHaveButtons);

        DirtyCount = 0;
        RaiseFormState();
    }

    private PluginConnectionViewModel CreateCard(IReadOnlyList<PluginSettingAction> actions, string section, bool showTitle)
    {
        PluginConnectionViewModel card = new() { ShowTitle = showTitle };
        foreach (PluginSettingAction action in actions)
        {
            card.Actions.Add(new PluginActionRowViewModel(action, card, PluginId,
                beforeInvoke: () =>
                {
                    WriteAndSave();
                    return Task.CompletedTask;
                },
                afterInvoke: () =>
                {
                    // While another button still runs, a rebuild would replace that button with
                    // an enabled one; the message goes to its card now, and the last button to
                    // finish rebuilds the page.
                    if (IsActionRunning)
                    {
                        PlaceMessage(section, card.ResultText, card.IsFailure);
                        return Task.CompletedTask;
                    }

                    // A plugin may swap its schema or its buttons as a result, so the page is
                    // rebuilt; the message the action just produced moves to the new card.
                    RebuildKeeping((section, card.ResultText, card.IsFailure));
                    return Task.CompletedTask;
                }));
        }

        return card;
    }

    private void RaiseFormState()
    {
        OnPropertyChanged(nameof(Connection));
        OnPropertyChanged(nameof(HasConnection));
        OnPropertyChanged(nameof(HasNoSettings));
    }

    private void OnRowChanged(object sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PluginSettingRowViewModel.IsDirty))
            RecountDirty();
    }

    private void RecountDirty() =>
        DirtyCount = Groups.Sum(group => group.Rows.Count(row => row.IsDirty));

    private void Save()
    {
        WriteAndSave();
        StatusText = Loc.Tr("Plugins_Saved");
    }

    private void WriteAndSave()
    {
        if (_settings == null || _page == null)
            return;

        foreach (PluginSettingGroupViewModel group in Groups)
        {
            foreach (PluginSettingRowViewModel row in group.Rows)
                row.Write(_settings);
        }

        _settings.Save();
        _page.OnSettingsSaved();
        RecountDirty();
    }

    private void Discard()
    {
        foreach (PluginSettingGroupViewModel group in Groups)
        {
            foreach (PluginSettingRowViewModel row in group.Rows)
                row.Revert();
        }

        RecountDirty();
        StatusText = null;
    }

    /// <summary>
    /// The manifest's <c>projectUrl</c> when it is an http(s) address; otherwise, for a plugin the
    /// store manages, the repository its store marker or the catalog names (issue #348). A manually
    /// installed plugin without a <c>projectUrl</c> has none.
    /// </summary>
    private static Uri ResolveProjectUrl(LoadedPlugin plugin, Func<string, string> findCatalogRepository)
    {
        if (OpenUrlCommand.TryNormalize(plugin.Manifest?.ProjectUrl, out Uri manifestUrl))
            return manifestUrl;

        if (!PluginStoreService.IsStoreManaged(plugin))
            return null;

        if (PluginCatalogEntry.TryGetRepositoryUrl(PluginStoreMarker.Read(plugin.Directory)?.Repository,
                out Uri markerUrl))
            return markerUrl;

        return PluginCatalogEntry.TryGetRepositoryUrl(findCatalogRepository?.Invoke(plugin.Manifest?.Id),
            out Uri catalogUrl)
            ? catalogUrl
            : null;
    }

    /// <summary>The manifest's icon, when it names one that is really there, otherwise the icon
    /// bytes a loaded plugin reports in its metadata. A broken or unsupported image must never
    /// break the page.</summary>
    private static Bitmap LoadIcon(LoadedPlugin plugin)
    {
        return FitIcon(LoadIconFile(plugin) ?? LoadMetadataIcon(plugin));
    }

    // The page shows the icon at 48 px; twice that stays sharp on a high-DPI screen.
    private const int IconPixels = 96;

    /// <summary>Scales a larger <paramref name="icon"/> down to <see cref="IconPixels"/>, freeing the full-size decode.</summary>
    private static Bitmap FitIcon(Bitmap icon)
    {
        if (icon == null) return null;

        PixelSize size = icon.PixelSize;
        int longest = Math.Max(size.Width, size.Height);
        if (longest <= IconPixels) return icon;

        double scale = IconPixels / (double)longest;
        Bitmap fitted = icon.CreateScaledBitmap(
            new PixelSize(Math.Max(1, (int)Math.Round(size.Width * scale)), Math.Max(1, (int)Math.Round(size.Height * scale))),
            BitmapInterpolationMode.HighQuality);
        icon.Dispose();
        return fitted;
    }

    private static Bitmap LoadIconFile(LoadedPlugin plugin)
    {
        string file = plugin.Manifest?.IconFile;
        if (string.IsNullOrWhiteSpace(file) || string.IsNullOrWhiteSpace(plugin.Directory))
            return null;

        string path = Path.Combine(plugin.Directory, file);
        if (!File.Exists(path))
            return null;

        try
        {
            return new Bitmap(path);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Plugins] Icon '{path}' could not be read: {ex.Message}");
            return null;
        }
    }

    private static Bitmap LoadMetadataIcon(LoadedPlugin plugin)
    {
        try
        {
            byte[] bytes = plugin.Instance?.Metadata?.Icon;
            if (bytes == null || bytes.Length == 0)
                return null;

            using MemoryStream stream = new(bytes);
            return new Bitmap(stream);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Plugins] Icon of '{plugin.Manifest?.Id}' could not be read: {ex.Message}");
            return null;
        }
    }
}
