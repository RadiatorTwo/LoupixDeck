using LoupixDeck.Models;
using Newtonsoft.Json;

namespace LoupixDeck.Macros.Tests;

public class CommandBindingStorageTests
{
    private const string ShellLine =
        "curl -s \"https://example.com/1?a=b\" && powershell -Command Start-Sleep -Milliseconds 350 && curl -s \"https://example.com/2\"";

    private static CommandBinding Reload(CommandBinding chain) =>
        JsonConvert.DeserializeObject<CommandBinding>(JsonConvert.SerializeObject(chain));

    [Fact]
    public void ShellCommandWithAmpersandsStaysOneCommand()
    {
        CommandBinding loaded = Reload(CommandBinding.Of(CommandCall.FromText(ShellLine)));

        CommandCall call = Assert.Single(loaded);
        Assert.Equal(ShellLine, call.Text);

        // A second save and load (the app saves again after loading) keeps it too.
        Assert.Equal(ShellLine, Assert.Single(Reload(loaded)).Text);
    }

    [Fact]
    public void MixedChainKeepsItsCommands()
    {
        CommandBinding chain = new(
        [
            CommandCall.FromText("notepad.exe"),
            CommandCall.FromText(ShellLine),
            CommandCall.Create("System.PasteText", ["a, b && c"])
        ]);

        Assert.Equal(chain, Reload(chain));
    }

    [Theory]
    [InlineData("a(x) && b(y,z)")]
    [InlineData("a(x)&&b(y)  &&  notepad.exe")]
    [InlineData("notepad.exe")]
    [InlineData("")]
    public void LegacyStringIsWrittenBackUnchanged(string legacy)
    {
        string json = JsonConvert.SerializeObject(legacy);

        Assert.Equal(json, JsonConvert.SerializeObject(JsonConvert.DeserializeObject<CommandBinding>(json)));
    }

    [Fact]
    public void LegacyChainStillSplits()
    {
        CommandBinding loaded = JsonConvert.DeserializeObject<CommandBinding>("\"a(x) && notepad.exe\"");

        Assert.Equal(["a(x)", "notepad.exe"], loaded.Select(call => call.Text));
    }

    [Fact]
    public void TextChainWithoutAmpersandsKeepsTheLegacyForm()
    {
        CommandBinding chain = new([CommandCall.FromText("notepad.exe"), CommandCall.FromText("calc.exe")]);

        Assert.Equal("\"notepad.exe && calc.exe\"", JsonConvert.SerializeObject(chain));
    }
}
