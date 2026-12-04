using LoupixDeck.PluginSdk;

namespace LoupixDeck.ViewModels.Plugins;

/// <summary>One card of a plugin's settings page: a heading with the fields and buttons under it.</summary>
/// <param name="Key">The heading's key; empty for the untitled card of fields declared before the first heading.</param>
public sealed record FormSection(
    string Key,
    string Title,
    string Description,
    PluginSettingStatus Status,
    IReadOnlyList<PluginSettingDescriptor> Fields,
    IReadOnlyList<PluginSettingAction> Actions);

/// <summary>A plugin's settings page split into cards, plus the buttons that belong to no card.</summary>
public sealed record FormLayout(IReadOnlyList<FormSection> Sections, IReadOnlyList<PluginSettingAction> HeaderActions);

/// <summary>
/// Splits what a plugin declares on its settings page into cards. Every heading opens a card
/// that has fields, buttons or a status (a plugin can use a heading for a thing it manages and give it only
/// buttons). A button goes into the card its <see cref="PluginSettingAction.Section"/> names;
/// a button without one, or naming no heading, goes to the top of the page.
/// </summary>
public static class PluginFormLayout
{
    public static FormLayout Arrange(IReadOnlyList<PluginSettingDescriptor> schema, IReadOnlyList<PluginSettingAction> actions)
    {
        List<(PluginSettingDescriptor Heading, List<PluginSettingDescriptor> Fields)> groups = [(null, [])];
        foreach (PluginSettingDescriptor descriptor in schema ?? [])
        {
            if (descriptor.Kind == PluginSettingKind.Heading)
                groups.Add((descriptor, []));
            else
                groups[^1].Fields.Add(descriptor);
        }

        // Fields declared before the first heading get an untitled card, but only if there are any.
        if (groups[0].Fields.Count == 0)
            groups.RemoveAt(0);

        HashSet<string> headingKeys = groups.Where(g => g.Heading != null).Select(g => g.Heading.Key).ToHashSet(StringComparer.Ordinal);
        List<PluginSettingAction> header = [];
        Dictionary<string, List<PluginSettingAction>> bySection = new(StringComparer.Ordinal);
        foreach (PluginSettingAction action in actions ?? [])
        {
            if (!string.IsNullOrEmpty(action.Section) && headingKeys.Contains(action.Section))
            {
                if (!bySection.TryGetValue(action.Section, out List<PluginSettingAction> list))
                    bySection[action.Section] = list = [];
                list.Add(action);
            }
            else
            {
                header.Add(action);
            }
        }

        List<FormSection> sections = groups.Select(g => g.Heading == null
                ? new FormSection("", null, null, PluginSettingStatus.None, g.Fields, [])
                : new FormSection(g.Heading.Key, g.Heading.Label, g.Heading.Description, g.Heading.Status, g.Fields,
                    bySection.TryGetValue(g.Heading.Key, out List<PluginSettingAction> own) ? own : []))
            // A heading with nothing under it stays hidden, as it always was; it shows once it
            // has a field, a button or a status.
            .Where(s => s.Fields.Count > 0 || s.Actions.Count > 0 || s.Status != PluginSettingStatus.None)
            .ToList();

        return new FormLayout(sections, header);
    }

    /// <summary>
    /// Where the message of a button pressed in <paramref name="pressedSection"/> goes once the
    /// page has been rebuilt: the same card if it still exists, otherwise (null) the top of the
    /// page — e.g. after a "Remove" took its own card away.
    /// </summary>
    public static string CarryTarget(string pressedSection, IReadOnlyList<FormSection> rebuilt) =>
        pressedSection != null && rebuilt.Any(s => s.Key == pressedSection) ? pressedSection : null;
}
