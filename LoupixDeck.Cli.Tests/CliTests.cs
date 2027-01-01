using LoupixDeck.Services.Cli;
using LoupixDeck.Utils;

namespace LoupixDeck.Cli.Tests;

/// <summary>
/// The parts of the CLI that need neither a deck nor a running app: how a request is read,
/// which word it names, and what a start of the executable is taken for.
/// </summary>
public class CliTests
{
    // ──────── Requests ────────

    [Fact]
    public void Arguments_arrive_as_they_were_given()
    {
        string[] sent = ["updatebutton", "6", "text=Build OK", "backColor=Lime Green"];

        CliRequest request = CliRequest.Parse(CliRequest.Encode(sent));

        Assert.Equal(sent, request.Args);
        Assert.Null(request.Device);
        Assert.False(request.Json);
    }

    [Fact]
    public void Arguments_keep_quotes_backslashes_and_umlauts()
    {
        string[] sent = ["macro", "Gr\u00fc\u00dfe \"laut\"", @"image=C:\Bilder\a b.png"];

        Assert.Equal(sent, CliRequest.Parse(CliRequest.Encode(sent)).Args);
    }

    [Fact]
    public void Device_name_with_spaces_is_one_option_value()
    {
        CliRequest request = CliRequest.Parse(CliRequest.Encode(["-d", "Loupedeck Live S", "nextpage"]));

        Assert.Equal("Loupedeck Live S", request.Device);
        Assert.Equal(["nextpage"], request.Args);
    }

    [Theory]
    [InlineData("--device A1B2 page 3", "A1B2")]
    [InlineData("-d A1B2 page 3", "A1B2")]
    [InlineData("--DEVICE=A1B2 page 3", "A1B2")]
    [InlineData("--json -d A1B2 page 3", "A1B2")]
    public void Text_request_reads_the_device_option(string text, string device)
    {
        CliRequest request = CliRequest.Parse(text);

        Assert.Equal(device, request.Device);
        Assert.Equal(["page", "3"], request.Args);
        Assert.Equal("page 3", request.Text);
    }

    [Fact]
    public void Text_request_keeps_a_command_as_written()
    {
        CliRequest request = CliRequest.Parse("  -d A1B2   System.PasteText(a,  b) && System.NextPage ");

        Assert.Equal("System.PasteText(a,  b) && System.NextPage", request.Text);
    }

    [Fact]
    public void Json_option_is_read_in_front_of_the_command_only()
    {
        Assert.True(CliRequest.Parse("--json status").Json);

        CliRequest after = CliRequest.Parse("status --json");
        Assert.False(after.Json);
        Assert.Equal(["status", "--json"], after.Args);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("--json")]
    [InlineData("--device A1B2")]
    [InlineData("-d")]
    [InlineData("{\"args\":[]}")]
    [InlineData("{\"args\":\"page\"}")]
    [InlineData("{\"args\":[1,2]}")]
    [InlineData("{not json")]
    public void A_request_without_a_command_is_refused(string payload)
    {
        Assert.Throws<CliException>(() => CliRequest.Parse(payload));
    }

    [Fact]
    public void The_folder_of_the_call_comes_with_the_arguments()
    {
        string folder = Path.GetTempPath();

        Assert.Equal(folder, CliRequest.Parse(CliRequest.Encode(["pages"], folder)).WorkingDirectory);
        Assert.Null(CliRequest.Parse(CliRequest.Encode(["pages"])).WorkingDirectory);
        Assert.Null(CliRequest.Parse("pages").WorkingDirectory);
        Assert.Null(CliRequest.Parse("{\"args\":[\"pages\"],\"cwd\":\"not/a/full/path\"}").WorkingDirectory);
    }

    // ──────── Words ────────

    [Theory]
    [InlineData("nextpage", "nextpage")]
    [InlineData("NextPage", "nextpage")]
    [InlineData("next-page", "nextpage")]
    [InlineData("toggle-device", "toggle-device")]
    [InlineData("on-off", "toggle-device")]
    [InlineData("--help", "help")]
    [InlineData("-h", "help")]
    [InlineData("--version", "version")]
    public void A_word_is_found_however_it_is_written(string word, string verb)
    {
        Assert.True(CliVerbs.TryFind([word, "x"], out CliVerb found, out IReadOnlyList<string> rest));
        Assert.Equal(verb, found.Name);
        Assert.Equal(["x"], rest);
    }

    [Theory]
    [InlineData("page3", "page", "3")]
    [InlineData("rotarypage12", "rotarypage", "12")]
    public void A_number_written_onto_the_word_is_its_first_argument(string word, string verb, string number)
    {
        Assert.True(CliVerbs.TryFind([word], out CliVerb found, out IReadOnlyList<string> rest));
        Assert.Equal(verb, found.Name);
        Assert.Equal([number], rest);
    }

    [Theory]
    [InlineData("System.NextPage")]
    [InlineData("System.GotoPage(3)")]
    [InlineData("bogus")]
    [InlineData("3")]
    public void A_command_id_is_no_word(string text)
    {
        Assert.False(CliVerbs.TryFind([text], out _, out _));
    }

    [Fact]
    public void Every_word_and_alias_is_unique_and_in_the_help()
    {
        string[] words = [.. CliVerbs.All.SelectMany(static v => v.Aliases.Prepend(v.Name)).Select(CliVerbs.Normalize)];
        Assert.Equal(words.Length, words.Distinct().Count());

        string help = CliHelp.For([]);
        Assert.All(CliVerbs.All, verb => Assert.Contains("  " + verb.Usage, help));
    }

    [Fact]
    public void Help_for_one_word_shows_its_arguments()
    {
        Assert.StartsWith("LoupixDeck rotarypage <number> [left|right]", CliHelp.For(["rotarypage"]));
        Assert.Contains("on-off", CliHelp.For(["toggle-device"]));
    }

    // ──────── Tools ────────

    [Fact]
    public void Every_tool_of_the_MCP_server_is_a_word_or_has_one()
    {
        string[] tools =
        [
            .. typeof(LoupixDeck.Services.Mcp.DeckTools).GetMethods()
                .Select(static m => System.Reflection.CustomAttributeExtensions
                    .GetCustomAttribute<ModelContextProtocol.Server.McpServerToolAttribute>(m)?.Name)
                .Where(static name => name != null)
        ];
        Assert.NotEmpty(tools);

        Assert.All(tools, tool => Assert.Contains(CliTools.All, verb => verb.Name == tool.Replace('_', '-')));
    }

    [Theory]
    [InlineData("set-button")]
    [InlineData("set_button")]
    [InlineData("SetButton")]
    public void A_tool_is_found_however_its_name_is_written(string word)
    {
        Assert.True(CliVerbs.TryFind([word, "key=1"], out CliVerb found, out IReadOnlyList<string> rest));
        Assert.Equal("set-button", found.Name);
        Assert.Equal(["key=1"], rest);
    }

    [Fact]
    public void Wallpaper_is_the_tool_that_sets_one()
    {
        Assert.True(CliVerbs.TryFind(["wallpaper", "left", "clear"], out CliVerb found, out _));
        Assert.Equal("set-wallpaper", found.Name);
    }

    [Fact]
    public void The_help_of_a_tool_lists_its_parameters_and_the_fields_in_them()
    {
        string button = CliHelp.For(["set-button"]);
        Assert.Contains("key <whole number>, required", button);
        Assert.Contains("label <text>", button);
        // The descriptions name other tools; here they are named as the CLI has them.
        Assert.Contains("search-icons", button);
        Assert.DoesNotContain("search_icons", button);
        Assert.DoesNotContain("list_commands", button);

        Assert.Contains("brightness <whole number>", CliHelp.For(["set-settings"]));
        Assert.Contains("out <file>, required", CliHelp.For(["render-page"]));
    }

    // ──────── Starts of the executable ────────

    [Theory]
    [InlineData]
    [InlineData("--crashlog")]
    [InlineData("--FirstChance")]
    [InlineData(AppRestart.WaitArgument, "4711")]
    [InlineData(VirtualDevice.Argument, "loupedeck-ct")]
    [InlineData("--virtual-device=loupedeck-ct", "--crashlog")]
    [InlineData("-psn_0_12345")]
    public void Switches_of_the_app_start_it(params string[] args)
    {
        CliInvocation cli = CliInvocation.Read(args);

        Assert.False(cli.IsCommand);
        Assert.Null(cli.LocalAnswer);
        Assert.Empty(cli.Args);
    }

    [Fact]
    public void A_command_is_sent_without_the_switches_of_the_app()
    {
        CliInvocation cli = CliInvocation.Read(["--crashlog", "-d", "A1B2", "page", "3"]);

        Assert.True(cli.IsCommand);
        Assert.False(cli.StartsApp);
        Assert.Equal(["-d", "A1B2", "page", "3"], cli.Args);
    }

    [Theory]
    [InlineData("show")]
    [InlineData("--json", "show")]
    [InlineData("-d", "A1B2", "show")]
    public void Show_starts_the_app_when_none_runs(params string[] args)
    {
        Assert.True(CliInvocation.Read(args).StartsApp);
    }

    [Theory]
    [InlineData("hide")]
    [InlineData("status")]
    [InlineData("System.ToggleWindow")]
    public void No_other_command_starts_the_app(params string[] args)
    {
        Assert.False(CliInvocation.Read(args).StartsApp);
    }

    [Theory]
    [InlineData("help")]
    [InlineData("--help")]
    [InlineData("-h")]
    [InlineData("help", "page")]
    [InlineData("version")]
    [InlineData("--version")]
    public void Help_and_version_are_answered_without_the_app(params string[] args)
    {
        CliInvocation cli = CliInvocation.Read(args);

        Assert.False(cli.IsCommand);
        Assert.StartsWith("LoupixDeck ", cli.LocalAnswer);
    }

    [Fact]
    public void Version_as_json_is_json()
    {
        string answer = CliInvocation.Read(["version", "--json"]).LocalAnswer;

        using System.Text.Json.JsonDocument document = System.Text.Json.JsonDocument.Parse(answer);
        Assert.False(string.IsNullOrEmpty(document.RootElement.GetProperty("version").GetString()));
    }

    [Theory]
    [InlineData("OK: System.NextPage", CliInvocation.Done)]
    [InlineData("100%", CliInvocation.Done)]
    [InlineData("", CliInvocation.Done)]
    [InlineData("ERROR: unknown command 'x'", CliInvocation.Failed)]
    public void The_exit_code_follows_the_answer(string answer, int code)
    {
        Assert.Equal(code, CliInvocation.ExitCodeOf(answer));
    }
}
