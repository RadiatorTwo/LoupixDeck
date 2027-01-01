using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using Avalonia.Media;
using LoupixDeck.Commands.Base;
using LoupixDeck.Models;
using LoupixDeck.Models.Layers;
using LoupixDeck.Models.Macros;
using LoupixDeck.Services;
using LoupixDeck.Services.Commands;
using LoupixDeck.Services.Macros;
using LoupixDeck.Services.Mcp;
using ModelContextProtocol;

namespace LoupixDeck.Mcp.Tests;

public sealed class McpTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("mcp-");

    private string SettingsPath => Path.Combine(_directory.FullName, "mcp.json");

    private string UnseenPath => Path.Combine(_directory.FullName, "mcp-unseen.json");

    public void Dispose() => _directory.Delete(true);

    private sealed class NoApproval : IMcpApproval
    {
        private readonly HashSet<McpPause> _paused = [McpPause.Assignments, McpPause.Presses];

        public Task<McpAnswer> AskAsync(string title, string message, McpPause pause = McpPause.None, CancellationToken cancellation = default) =>
            Task.FromResult(McpAnswer.Denied);
        public DateTimeOffset? PausedUntil(McpPause pause) => _paused.Contains(pause) ? DateTimeOffset.MaxValue : null;
        public void EndPause(McpPause pause) => _paused.Remove(pause);
        public event Action PauseChanged { add { } remove { } }
    }

    private async Task<McpServerService> StartServer()
    {
        McpSettings settings = new(SettingsPath);
        using (TcpListener listener = new(IPAddress.Loopback, 0))
        {
            listener.Start();
            settings.SetPort(((IPEndPoint)listener.LocalEndpoint).Port);
        }

        McpServerService server = new(settings, new DeviceHostRegistry(), new NoApproval(), new McpUnseen(UnseenPath));
        await server.SetEnabledAsync(true);
        Assert.Equal(McpServerState.Running, server.State);
        return server;
    }

    private static async Task<HttpResponseMessage> ListTools(McpServerService server, string token,
        string origin = null, string host = null)
    {
        using HttpClient client = new();
        using HttpRequestMessage request = new(HttpMethod.Post, server.Address);
        request.Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", Encoding.UTF8, "application/json");
        request.Headers.Accept.ParseAdd("application/json, text/event-stream");
        if (token != null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (origin != null)
            request.Headers.Add("Origin", origin);
        request.Headers.Host = host;
        return await client.SendAsync(request);
    }

    [Fact]
    public void Is_off_without_a_file_and_with_a_damaged_one()
    {
        Assert.False(new McpSettings(SettingsPath).Enabled);
        File.WriteAllText(SettingsPath, "{ not json");
        Assert.False(new McpSettings(SettingsPath).Enabled);
    }

    [Fact]
    public void Settings_survive_a_restart_and_only_the_user_can_read_them()
    {
        McpSettings settings = new(SettingsPath);
        settings.SetEnabled(true);
        settings.SetPort(50000);

        McpSettings loaded = new(SettingsPath);
        Assert.True(loaded.Enabled);
        Assert.Equal(50000, loaded.Port);
        Assert.Equal(settings.Token, loaded.Token);
        Assert.True(loaded.Token.Length >= 40);
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(SettingsPath));
    }

    [Fact]
    public async Task Refuses_requests_without_the_token_and_from_web_pages()
    {
        McpServerService server = await StartServer();
        try
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await ListTools(server, null)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await ListTools(server, "wrong")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await ListTools(server, server.Token, origin: "https://example.com")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await ListTools(server, server.Token, host: "example.com")).StatusCode);

            HttpResponseMessage response = await ListTools(server, server.Token);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            string tools = await response.Content.ReadAsStringAsync();
            foreach (string name in (string[])["list_devices", "get_layout", "list_commands", "list_actions", "search_icons",
                         "render_page", "set_button", "set_buttons", "clear_button", "move_button", "undo", "redo", "set_dial", "clear_dial",
                         "set_strip_mode", "set_strip_zone", "set_led_button", "edit_pages", "edit_folder", "edit_profile",
                         "edit_workspace", "edit_button_states", "export_package", "set_wallpaper", "get_settings", "set_settings",
                         "list_plugins", "get_profile_rules", "set_profile_rule", "delete_profile_rule", "set_rule_options",
                         "get_companions", "edit_companions", "list_macros", "set_macro", "delete_macro", "press_control",
                         "get_parameters", "set_parameters", "edit_layer", "edit_layers", "copy_look"])
                Assert.Contains($"\"{name}\"", tools);
        }
        finally
        {
            await server.SetEnabledAsync(false);
        }
    }

    [Fact]
    public async Task A_renewed_token_replaces_the_old_one_and_off_closes_the_port()
    {
        McpServerService server = await StartServer();
        string old = server.Token;
        await server.RenewTokenAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await ListTools(server, old)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ListTools(server, server.Token)).StatusCode);

        await server.SetEnabledAsync(false);
        await Assert.ThrowsAsync<HttpRequestException>(() => ListTools(server, server.Token));
    }

    [Fact]
    public void A_look_resizes_and_moves_only_what_it_names()
    {
        TouchButton key = new(0);
        new TouchKeyLook { Label = "Light", Icon = "lightbulb", IconColor = Colors.Red }.ApplyTo(key.ActiveState, 90);
        SymbolLayer icon = TouchKeyLook.IconOf(key.ActiveState);
        TextLayer label = TouchKeyLook.CaptionOf(key.ActiveState);
        double ratio = icon.EffectiveScaleX / icon.EffectiveScaleY;
        int labelY = label.PositionY;

        new TouchKeyLook { IconSize = 80, IconY = -5, TextSize = 30 }.ApplyTo(key.ActiveState, 90);

        Assert.Same(icon, TouchKeyLook.IconOf(key.ActiveState));
        Assert.Equal(80, TouchKeyLook.SizeOf(icon));
        Assert.Equal(ratio, icon.EffectiveScaleX / icon.EffectiveScaleY, 6);
        Assert.Equal(-5, icon.PositionY);
        Assert.Equal(Colors.Red, icon.Tint);
        Assert.Equal(30, label.TextSize);
        Assert.True(label.BoxHeight >= 30);
        Assert.Equal(labelY, label.PositionY);
        Assert.Equal("Light", label.Text);
    }

    [Fact]
    public void A_look_refuses_impossible_sizes_and_missing_parts()
    {
        Assert.NotNull(new TouchKeyLook { IconSize = 0 }.FindError(90));
        Assert.NotNull(new TouchKeyLook { TextSize = 91 }.FindError(90));
        Assert.NotNull(new TouchKeyLook { TextX = -91 }.FindError(90));
        Assert.Null(new TouchKeyLook { IconSize = 60, IconX = 10, TextSize = 14, TextY = 30 }.FindError(90));

        TouchButton empty = new(0);
        Assert.Equal("icon", new TouchKeyLook { IconSize = 60 }.FindMissingPart(empty.ActiveState));
        Assert.Equal("label", new TouchKeyLook { TextSize = 14 }.FindMissingPart(empty.ActiveState));
        Assert.Null(new TouchKeyLook { Icon = "lightbulb", IconSize = 60 }.FindMissingPart(empty.ActiveState));
    }

    [Theory]
    [InlineData("System.Shell: notepad", true)]
    [InlineData("Page 1\n\nIt only shows the time.", false)]
    [InlineData("a\u202Eb", false)]
    [InlineData("a\u0007b", false)]
    [InlineData("a\U000E0041b", false)]
    public void Names_and_values_in_a_question_have_to_be_plain(string text, bool plain) =>
        Assert.Equal(plain, GuardedCommands.IsPlain(text));

    [Fact]
    public void A_line_break_in_a_command_is_shown_as_a_sign() =>
        Assert.Equal("System.PasteText(a ↵ b ↵ c)", GuardedCommands.OnOneLine("System.PasteText(a\nb\r\nc)"));

    private sealed class FixedCommands(params string[] names) : ICommandProvider
    {
        public IEnumerable<RegisteredCommand> GetCommands() => names.Select(static n =>
            new RegisteredCommand { CommandName = n, Info = new CommandInfo { CommandName = n, Group = "Device Control" } });
    }

    [Fact]
    public void Playing_a_video_needs_approval_but_other_device_commands_do_not()
    {
        CommandRegistry registry = new([new FixedCommands("System.PlayVideo", "System.NextPage")], null);
        registry.Initialize();
        Assert.True(GuardedCommands.Contains(registry, "System.PlayVideo"));
        Assert.False(GuardedCommands.Contains(registry, "System.NextPage"));
        Assert.True(GuardedCommands.Contains(registry, "unknown"));
    }

    [Fact]
    public async Task A_question_is_not_asked_once_the_access_is_gone()
    {
        McpApproval approval = new();
        approval.Pause(McpPause.Assignments, TimeSpan.FromMinutes(10));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            approval.AskAsync("title", "message", McpPause.Assignments, new CancellationToken(true)));
        Assert.Equal(McpAnswer.AllowedByPause, await approval.AskAsync("title", "message", McpPause.Assignments));
    }

    [Fact]
    public void A_restyled_key_keeps_the_state_it_shows()
    {
        TouchButton key = new(0);
        ButtonState on = new() { Name = "On" };
        key.States.Add(on);
        key.SetActiveState(on.Id);

        new TouchKeyLook { Label = "On" }.ApplyTo(key.ActiveState, 90);

        Assert.Same(on, key.ActiveState);
        Assert.Equal("On", TouchKeyLook.CaptionOf(key.ActiveState).Text);
    }

    private static Macro ParseSteps(string steps) => MacroSteps.Parse(new MacroManager(new MacroGlobalVariables()), "Test", steps);

    [Fact]
    public void Macro_steps_are_shown_with_everything_they_type_one_per_line()
    {
        Macro macro = ParseSteps("""
            [{"StepType":"Text","Text":"a\n2. Delay: 1 ms"},
             {"StepType":"PasteText","Text":"b","PasteKeys":"Win+R"},
             {"StepType":"Prompt","Message":"m","DefaultValue":"secret"}]
            """);
        string[] lines = [.. MacroSteps.Describe(macro).Select(GuardedCommands.OnOneLine)];

        Assert.Equal(3, lines.Length);
        Assert.Contains("a ↵ 2. Delay", lines[0]);
        Assert.Contains("Win+R", lines[1]);
        Assert.Contains("secret", lines[2]);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""[{"StepType":"Unknown"}]""")]
    [InlineData("""[{"StepType":"99"}]""")]
    [InlineData("""[{"StepType":"Delay","Seconds":5}]""")]
    [InlineData("""[{"StepType":"Delay","Milliseconds":"soon"}]""")]
    [InlineData("""[{"StepType":"If","Condition":{"Kind":"Variable"}},{"StepType":"EndIf"}]""")]
    [InlineData("""[{"StepType":"RepeatStart","Count":2}]""")]
    [InlineData("""[{"StepType":"If"},{"StepType":"RepeatEnd"}]""")]
    public void Macro_steps_that_would_be_dropped_or_misread_are_refused(string steps) =>
        Assert.Throws<McpException>(() => ParseSteps(steps));

    [Fact]
    public void An_approval_text_has_to_fit_the_dialog()
    {
        Assert.True(GuardedCommands.Fits(string.Join('\n', Enumerable.Repeat("1. Delay: 5 ms", GuardedCommands.MaxLines))));
        Assert.False(GuardedCommands.Fits(string.Join('\n', Enumerable.Repeat("x", GuardedCommands.MaxLines + 1))));
        int room = GuardedCommands.MaxLines * GuardedCommands.LineLength;
        Assert.True(GuardedCommands.Fits(new string('x', room - 1)));
        Assert.False(GuardedCommands.Fits(new string('x', room)));
        Assert.False(GuardedCommands.Fits(new string('W', room / 2)));
    }

    [Fact]
    public void Actions_with_the_same_path_can_be_told_apart()
    {
        (string Path, int Entry)[] actions = [("Light", 1), ("Lamp", 2), ("Light", 3), ("Light", 4)];
        Assert.Equal([("Light", 1), ("Lamp", 2), ("Light (2)", 3), ("Light (3)", 4)], DeckTools.NumberRepeats(actions));
    }

    [Fact]
    public void Listed_macro_steps_can_be_given_back_unchanged()
    {
        MacroManager macros = new(new MacroGlobalVariables());
        string steps = MacroSteps.Format(macros, ParseSteps("""
            [{"StepType":"RepeatStart","Count":2},{"StepType":"KeyCombination","Keys":"Ctrl+C"},{"StepType":"Text","Text":"a\nb"},
             {"StepType":"RepeatEnd"},{"StepType":"If","Condition":{"Type":"ProcessRunning","Target":"x"}},{"StepType":"EndIf"}]
            """));

        Assert.Contains("Ctrl+C", steps);
        Assert.Equal(steps, MacroSteps.Format(macros, ParseSteps(steps)));
    }

    [Fact]
    public void Removing_the_label_or_the_icon_leaves_the_other_where_it_is()
    {
        ButtonState key = new TouchButton(0).ActiveState;
        new TouchKeyLook { Label = "Light", Icon = "lightbulb", IconSize = 38, IconY = -18 }.ApplyTo(key, 90);
        new TouchKeyLook { Label = "" }.ApplyTo(key, 90);
        Assert.Null(TouchKeyLook.CaptionOf(key));
        Assert.Equal((38, -18), (TouchKeyLook.SizeOf(TouchKeyLook.IconOf(key)), TouchKeyLook.IconOf(key).PositionY));

        new TouchKeyLook { Label = "Light", TextSize = 11, TextY = 30 }.ApplyTo(key, 90);
        new TouchKeyLook { Icon = "" }.ApplyTo(key, 90);
        Assert.Null(TouchKeyLook.IconOf(key));
        Assert.Equal((11, 30), (TouchKeyLook.CaptionOf(key).TextSize, TouchKeyLook.CaptionOf(key).PositionY));
    }

    [Theory]
    [InlineData("""{"key":1,"edits":[{"key":2,"parameters":{"any":"x"}}]}""", null)]
    [InlineData("""{"target":1}""", "There is no field 'target'. Allowed: key, edits.")]
    [InlineData("""{"edits":[{"key":2},{"kee":2}]}""", "There is no field 'kee' in edits[1]. Allowed: key, parameters.")]
    public void Unknown_fields_are_found_also_inside_a_list(string arguments, string problem)
    {
        const string schema = """
            {"type":"object","properties":{"key":{"type":"integer"},"edits":{"type":"array","items":{"type":"object","properties":
            {"key":{"type":"integer"},"parameters":{"type":"object","additionalProperties":{"type":"string"}}}}}}}
            """;
        Assert.Equal(problem, McpCalls.FindUnknown(System.Text.Json.JsonDocument.Parse(schema).RootElement,
            System.Text.Json.JsonDocument.Parse(arguments).RootElement));
    }

    [Fact]
    public void Network_paths_are_refused_with_any_slashes()
    {
        foreach (string path in (string[])[@"\\server\a.png", "//server/a.png", @"\/server/a.png", @"/\server\a.png", "a.png", ""])
            Assert.False(DeckTools.IsLocalPath(path), path);
        Assert.True(DeckTools.IsLocalPath(Path.GetFullPath("a.png")));
    }

    [Fact]
    public void A_folder_of_another_workspace_can_only_be_linked_on_purpose()
    {
        CustomFolder folder = new() { Name = "Elsewhere" };
        Workspace shown = new(), other = new() { Folders = [folder] };
        LoupedeckConfig config = new() { Profiles = [new Profile { Workspaces = [shown, other] }] };
        config.ActiveProfileId = config.Profiles[0].Id;
        config.ActiveWorkspaceId = shown.Id;
        LoupixDeck.Services.Folders.CustomFolderService folders = new(config, null, null);

        // Pasting a key relies on this to drop links to folders the workspace does not have.
        Assert.False(folders.CanLink(folder.Id));
        Assert.True(folders.CanLink(folder.Id, anyWorkspace: true));
        Assert.False(folders.CanLink(Guid.NewGuid(), anyWorkspace: true));
    }

    [Fact]
    public void A_command_that_switches_to_something_deleted_is_reported()
    {
        Workspace workspace = new();
        Profile profile = new() { Workspaces = [workspace] };
        LoupedeckConfig config = new() { Profiles = [profile] };
        Assert.Null(Find("System.GotoWorkspace", workspace.Id));
        Assert.Null(Find("System.ActivateProfile", profile.Id));
        Assert.Contains("workspace", Find("System.GotoWorkspace", Guid.NewGuid()));
        Assert.Contains("profile", Find("System.ActivateProfile", workspace.Id));

        string Find(string command, Guid id) => FindProblem($"{command}({id})", config, workspace);
    }

    [Fact]
    public void A_command_that_goes_to_a_missing_page_is_reported()
    {
        Workspace workspace = new();
        workspace.TouchButtonPages.Add(new TouchButtonPage(0));
        LoupedeckConfig config = new() { Profiles = [new Profile { Workspaces = [workspace] }] };
        Assert.Null(FindProblem("System.GotoPage(1)", config, workspace));
        Assert.Contains("touch page 2", FindProblem("System.GotoPage(2)", config, workspace));
        Assert.Contains("dial page 1", FindProblem("System.GotoRotaryPage(1)", config, workspace));

        // A deck with side strips has dial pages for each side only.
        workspace.LeftRotaryButtonPages.Add(new RotaryButtonPage(0));
        Assert.Contains("System.GotoRotaryPageLeft", FindProblem("System.GotoRotaryPage(1)", config, workspace));
        Assert.Null(FindProblem("System.GotoRotaryPageLeft(1)", config, workspace));
        Assert.Contains("right dial page 1", FindProblem("System.GotoRotaryPageRight(1)", config, workspace));
    }

    private static string FindProblem(string command, LoupedeckConfig config, Workspace workspace) =>
        DeckTools.FindProblem(((CommandBinding)command)[0], new DeckTools.Lookup(null, config, workspace, null));

    [Fact]
    public async Task A_pause_answers_only_the_questions_it_is_for_and_ends()
    {
        McpApproval approval = new();
        Assert.Null(approval.PausedUntil(McpPause.Assignments));
        approval.Pause(McpPause.Assignments, TimeSpan.FromMinutes(10));
        Assert.Equal(McpAnswer.AllowedByPause, await approval.AskAsync("title", "message", McpPause.Assignments));
        // Any other question opens a window, which needs the app.
        await Assert.ThrowsAnyAsync<Exception>(() => approval.AskAsync("title", "message"));

        approval.EndPause(McpPause.Assignments);
        Assert.Null(approval.PausedUntil(McpPause.Assignments));
        await Assert.ThrowsAnyAsync<Exception>(() => approval.AskAsync("title", "message", McpPause.Assignments));
        approval.Pause(McpPause.Assignments, TimeSpan.Zero);
        Assert.Null(approval.PausedUntil(McpPause.Assignments));
    }

    [Fact]
    public async Task Allowing_presses_does_not_allow_assignments_and_the_other_way_round()
    {
        McpApproval approval = new();
        approval.Pause(McpPause.Presses, TimeSpan.FromMinutes(10));
        Assert.NotNull(approval.PausedUntil(McpPause.Presses));
        Assert.Null(approval.PausedUntil(McpPause.Assignments));
        Assert.Equal(McpAnswer.AllowedByPause, await approval.AskAsync("title", "message", McpPause.Presses));
        // It opens a window, which needs the app.
        await Assert.ThrowsAnyAsync<Exception>(() => approval.AskAsync("title", "message", McpPause.Assignments));

        approval.Pause(McpPause.Assignments, TimeSpan.FromMinutes(10));
        approval.EndPause(McpPause.Presses);
        Assert.NotNull(approval.PausedUntil(McpPause.Assignments));
        await Assert.ThrowsAnyAsync<Exception>(() => approval.AskAsync("title", "message", McpPause.Presses));

        // Nothing pauses a question that is always asked.
        approval.Pause(McpPause.None, TimeSpan.FromMinutes(10));
        Assert.Null(approval.PausedUntil(McpPause.None));
    }

    [Fact]
    public void What_was_set_up_unseen_stays_unseen_after_a_restart_until_it_is_shown()
    {
        McpUnseen unseen = new(UnseenPath);
        Assert.False(unseen.HasCommand("Shell(calc)"));
        unseen.SetCommands(["Shell(calc)", "Shell(notepad)"], seen: false);
        unseen.SetMacro(" Greeting ", seen: false);

        McpUnseen restarted = new(UnseenPath);
        Assert.True(restarted.HasCommand("Shell(calc)"));
        Assert.False(restarted.HasCommand("shell(calc)"));
        Assert.True(restarted.HasMacro("greeting"));

        restarted.SetCommands(["Shell(calc)"], seen: true);
        restarted.SetMacro("Greeting", seen: true);
        McpUnseen again = new(UnseenPath);
        Assert.False(again.HasCommand("Shell(calc)"));
        Assert.True(again.HasCommand("Shell(notepad)"));
        Assert.False(again.HasMacro("Greeting"));

        File.WriteAllText(UnseenPath, "{ not json");
        Assert.False(new McpUnseen(UnseenPath).HasCommand("Shell(notepad)"));
    }

    [Fact]
    public async Task Switching_the_server_ends_the_pause()
    {
        McpServerService server = await StartServer();
        Assert.Null(server.PausedUntil(McpPause.Assignments));
        Assert.Null(server.PausedUntil(McpPause.Presses));
        await server.SetEnabledAsync(false);
    }

    [Fact]
    public void A_new_label_keeps_the_id_and_outline_of_the_icon()
    {
        ButtonState key = new();
        new TouchKeyLook { Icon = "home" }.ApplyTo(key, 90);
        SymbolLayer icon = TouchKeyLook.IconOf(key);
        Assert.Equal("home", icon.Name);
        (icon.Outlined, icon.OutlineColor) = (true, Colors.Red);

        new TouchKeyLook { Label = "Text" }.ApplyTo(key, 90);
        SymbolLayer rebuilt = TouchKeyLook.IconOf(key);
        Assert.Equal((icon.Id, true, Colors.Red), (rebuilt.Id, rebuilt.Outlined, rebuilt.OutlineColor));
        Assert.Equal("Text", TouchKeyLook.CaptionOf(key).Text);
    }
}
