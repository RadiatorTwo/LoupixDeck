using System.Collections.ObjectModel;
using LoupixDeck.Localization;
using LoupixDeck.PluginSdk;
using LoupixDeck.ViewModels.Base;

namespace LoupixDeck.ViewModels.Plugins;

/// <summary>
/// A card in the detail pane. A plugin splits its form by declaring
/// <see cref="PluginSettingKind.Heading"/> descriptors; each heading opens a group,
/// and the settings that follow belong to it. Settings declared before the first heading go
/// into an untitled group so a plugin that declares none still renders. A heading may also
/// carry buttons (<see cref="PluginSettingAction.Section"/>) and a status marker, so a plugin
/// that manages several things gives each its own card.
/// </summary>
/// <param name="key">The heading's key; empty for the untitled group.</param>
public sealed class PluginSettingGroupViewModel(string key, string title, string description,
    PluginSettingStatus status, string pluginId) : ViewModelBase
{
    public string Key => key;

    public string Title => LocalizationManager.Instance.TrText(title, pluginId);

    public string Description => LocalizationManager.Instance.TrText(description, pluginId);

    public bool HasTitle => !string.IsNullOrWhiteSpace(title);

    public bool HasDescription => !string.IsNullOrWhiteSpace(description);

    public PluginSettingStatus Status => status;

    public bool HasStatus => status != PluginSettingStatus.None;

    public bool IsStatusOk => status == PluginSettingStatus.Ok;

    public bool IsStatusWarning => status == PluginSettingStatus.Warning;

    public bool IsStatusError => status == PluginSettingStatus.Error;

    public string StatusText => status switch
    {
        PluginSettingStatus.Ok => Loc.Tr("Plugins_StatusOk"),
        PluginSettingStatus.Warning => Loc.Tr("Plugins_StatusWarning"),
        PluginSettingStatus.Error => Loc.Tr("Plugins_StatusError"),
        _ => null
    };

    public ObservableCollection<PluginSettingRowViewModel> Rows { get; } = [];

    public bool HasRows => Rows.Count > 0;

    /// <summary>The buttons of this card and what they reported; null when it has none.</summary>
    public PluginConnectionViewModel Buttons { get; set; }

    public bool HasButtons => Buttons != null;

    /// <summary>Re-reads the heading and every row's texts after the UI language changed.</summary>
    public void RefreshTexts()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(StatusText));
        foreach (PluginSettingRowViewModel row in Rows)
            row.RefreshTexts();
        Buttons?.RefreshTexts();
    }
}
