using LoupixDeck.PluginSdk;
using LoupixDeck.ViewModels.Plugins;

namespace LoupixDeck.PluginSettingsTests;

public class PluginFormLayoutTests
{
    private static PluginSettingDescriptor Heading(string key, PluginSettingStatus status = PluginSettingStatus.None) =>
        new() { Key = key, Label = key, Kind = PluginSettingKind.Heading, Status = status };

    private static PluginSettingDescriptor Text(string key) => new() { Key = key, Label = key };

    private static PluginSettingAction Action(string label, string section = null) =>
        new() { Label = label, Invoke = () => Task.FromResult(""), Section = section };

    [Fact]
    public void HeadingWithoutFieldsIsASection()
    {
        FormLayout layout = PluginFormLayout.Arrange([Heading("a")], [Action("Restart", "a")]);

        FormSection section = Assert.Single(layout.Sections);
        Assert.Equal("a", section.Key);
        Assert.Empty(section.Fields);
    }

    [Fact]
    public void LeadingFieldsGetUntitledSection()
    {
        FormLayout withField = PluginFormLayout.Arrange([Text("x"), Heading("a"), Text("y")], []);
        Assert.Equal(["", "a"], withField.Sections.Select(s => s.Key));
        Assert.Equal("x", Assert.Single(withField.Sections[0].Fields).Key);

        FormLayout without = PluginFormLayout.Arrange([Heading("a")], []);
        Assert.DoesNotContain(without.Sections, s => s.Key == "");
    }

    [Fact]
    public void ActionGoesToItsSection()
    {
        PluginSettingAction restart = Action("Restart", "a");

        FormLayout layout = PluginFormLayout.Arrange([Heading("a")], [restart]);

        Assert.Same(restart, Assert.Single(layout.Sections[0].Actions));
        Assert.Empty(layout.HeaderActions);
    }

    [Fact]
    public void LegacyActionsAllGoToHeader()
    {
        PluginSettingAction first = Action("Test connection");
        PluginSettingAction second = Action("Reset");

        FormLayout layout = PluginFormLayout.Arrange([Text("host")], [first, second]);

        Assert.Equal([first, second], layout.HeaderActions);
        Assert.All(layout.Sections, s => Assert.Empty(s.Actions));
    }

    [Fact]
    public void UnknownSectionGoesToHeader()
    {
        PluginSettingAction stray = Action("Stray", "missing");

        FormLayout layout = PluginFormLayout.Arrange([Heading("a")], [stray]);

        Assert.Same(stray, Assert.Single(layout.HeaderActions));
    }

    [Fact]
    public void StatusIsCopiedFromHeading()
    {
        FormLayout layout = PluginFormLayout.Arrange([Heading("a", PluginSettingStatus.Warning)], []);

        Assert.Equal(PluginSettingStatus.Warning, layout.Sections[0].Status);
    }

    [Fact]
    public void CarryTargetKeepsExistingSection()
    {
        FormLayout layout = PluginFormLayout.Arrange([Heading("a", PluginSettingStatus.Ok)], []);

        Assert.Equal("a", PluginFormLayout.CarryTarget("a", layout.Sections));
    }

    [Fact]
    public void CarryTargetFallsBackToHeader()
    {
        FormLayout layout = PluginFormLayout.Arrange([Heading("b")], []);

        Assert.Null(PluginFormLayout.CarryTarget("a", layout.Sections));
    }

    [Fact]
    public void CarryTargetHeaderStaysHeader()
    {
        FormLayout layout = PluginFormLayout.Arrange([Heading("a")], []);

        Assert.Null(PluginFormLayout.CarryTarget(null, layout.Sections));
    }

    [Fact]
    public void EmptyHeadingStaysHidden()
    {
        FormLayout layout = PluginFormLayout.Arrange([Heading("empty"), Heading("a"), Text("x")], []);

        Assert.Equal(["a"], layout.Sections.Select(s => s.Key));
    }

    [Fact]
    public void HeadingWithOnlyStatusOrButtonsIsShown()
    {
        PluginSettingAction restart = Action("Restart", "b");

        FormLayout layout = PluginFormLayout.Arrange([Heading("a", PluginSettingStatus.Ok), Heading("b")], [restart]);

        Assert.Equal(["a", "b"], layout.Sections.Select(s => s.Key));
    }
}
