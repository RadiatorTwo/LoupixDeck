using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using LoupixDeck.Services;
using LoupixDeck.Services.Mcp;

namespace LoupixDeck.Mcp.Tests;

public sealed class McpTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("mcp-");

    private string SettingsPath => Path.Combine(_directory.FullName, "mcp.json");

    public void Dispose() => _directory.Delete(true);

    private sealed class NoApproval : IMcpApproval
    {
        public Task<bool> AskAsync(string device, string key, string command) => Task.FromResult(false);
    }

    private async Task<McpServerService> StartServer()
    {
        McpSettings settings = new(SettingsPath);
        using (TcpListener listener = new(IPAddress.Loopback, 0))
        {
            listener.Start();
            settings.SetPort(((IPEndPoint)listener.LocalEndpoint).Port);
        }

        McpServerService server = new(settings, new DeviceHostRegistry(), new NoApproval());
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
                         "render_page", "set_button", "clear_button", "undo"])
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

    [Theory]
    [InlineData("System.Shell: notepad", true)]
    [InlineData("System.PasteText(a\nb)", true)]
    [InlineData("a\u202Eb", false)]
    [InlineData("a\u0007b", false)]
    [InlineData("1\n2\n3\n4\n5\n6\n7\n8\n9\n10\n11", false)]
    public void Only_commands_the_dialog_can_show_are_asked_about(string command, bool showable) =>
        Assert.Equal(showable, GuardedCommands.IsShowable(command));

    [Fact]
    public void A_very_long_command_is_not_asked_about() =>
        Assert.False(GuardedCommands.IsShowable(new string('a', GuardedCommands.MaxLength + 1)));
}
