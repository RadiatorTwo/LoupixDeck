using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using LoupixDeck.Utils;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ModelContextProtocol;

namespace LoupixDeck.Services.Mcp;

public enum McpServerState
{
    Off,
    Starting,
    Running,
    Failed
}

/// <summary>
/// The MCP server: lets AI agents on this computer read and edit the decks. Off until the user turns
/// it on; while it is off, no port is open.
/// </summary>
public interface IMcpServerService
{
    McpServerState State { get; }

    /// <summary>Why the server could not start, while <see cref="State"/> is <c>Failed</c>.</summary>
    string Error { get; }

    /// <summary>The start failed because another program uses the port.</summary>
    bool PortInUse { get; }

    int Port { get; }

    /// <summary>The address an agent connects to.</summary>
    string Address { get; }

    /// <summary>The bearer token an agent has to send; null until the server was turned on once.</summary>
    string Token { get; }

    /// <summary>Until when agents may do what <paramref name="pause"/> covers without asking; null when they may not.</summary>
    DateTimeOffset? PausedUntil(McpPause pause);

    /// <summary>Asks the user again from now on.</summary>
    void EndPause(McpPause pause);

    /// <summary>The state or the pause changed. Raised on any thread.</summary>
    event Action Changed;

    /// <summary>Starts the server in the background if the user turned it on. Never throws.</summary>
    void StartIfEnabled();

    Task SetEnabledAsync(bool enabled);

    /// <summary>Stores the port and restarts a running or failed server on it.</summary>
    Task SetPortAsync(int port);

    /// <summary>Replaces the token; agents with the old one are refused from then on.</summary>
    Task RenewTokenAsync();

    /// <summary>
    /// The tools of the server for a caller inside the app, such as the CLI. They work whether
    /// the server is turned on or not.
    /// </summary>
    DeckTools CreateTools();
}

public sealed class McpServerService : IMcpServerService
{
    public const string Path = "/mcp";

    private readonly McpSettings _settings;
    private readonly IDeviceHostRegistry _devices;
    private readonly IMcpApproval _approval;
    private readonly McpUnseen _unseen;
    private readonly SemaphoreSlim _switching = new(1, 1);
    private WebApplication _app;

    public McpServerService(IDeviceHostRegistry devices, IMcpApproval approval)
        : this(new McpSettings(System.IO.Path.Combine(FileDialogHelper.GetConfigDir(), "mcp.json")), devices, approval,
            new McpUnseen(System.IO.Path.Combine(FileDialogHelper.GetConfigDir(), "mcp-unseen.json")))
    {
    }

    public McpServerService(McpSettings settings, IDeviceHostRegistry devices, IMcpApproval approval, McpUnseen unseen)
    {
        _settings = settings;
        _devices = devices;
        _approval = approval;
        _unseen = unseen;
        _approval.PauseChanged += () => Changed?.Invoke();
    }

    public DeckTools CreateTools() => new(_devices, _approval, _unseen);

    public McpServerState State { get; private set; }
    public string Error { get; private set; }
    public bool PortInUse { get; private set; }
    public int Port => _settings.Port;
    public string Address => $"http://127.0.0.1:{Port}{Path}";
    public string Token => _settings.Token;

    /// <summary>What is not set is left out, which keeps the answers short.</summary>
    private static readonly JsonSerializerOptions WithoutEmptyFields = new(McpJsonUtilities.DefaultOptions)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public DateTimeOffset? PausedUntil(McpPause pause) => _approval.PausedUntil(pause);

    public event Action Changed;

    public void EndPause(McpPause pause) => _approval.EndPause(pause);

    public void StartIfEnabled()
    {
        if (_settings.Enabled)
            _ = Task.Run(() => SwitchAsync(null));
    }

    public Task SetEnabledAsync(bool enabled) => Task.Run(() => SwitchAsync(() => _settings.SetEnabled(enabled)));

    public Task SetPortAsync(int port) => Task.Run(() => SwitchAsync(() => _settings.SetPort(port)));

    public Task RenewTokenAsync() => Task.Run(() => SwitchAsync(_settings.RenewToken));

    /// <summary>Applies a change of the settings and brings the server in line with them.</summary>
    private async Task SwitchAsync(Action change)
    {
        await _switching.WaitAsync();
        try
        {
            // First, so that turning it off works even when the setting cannot be stored.
            await StopAsync();
            // Turning it off or a new token takes back what was allowed.
            _approval.EndPause(McpPause.Assignments);
            _approval.EndPause(McpPause.Presses);
            change?.Invoke();
            if (!_settings.Enabled)
            {
                SetState(McpServerState.Off);
                return;
            }

            SetState(McpServerState.Starting);
            await StartAsync();
            Console.WriteLine($"[MCP] Listening on {Address}.");
            SetState(McpServerState.Running);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[MCP] Could not start on port {Port}: {ex.Message}");
            SetState(McpServerState.Failed, ex.Message, ex is IOException { InnerException: AddressInUseException });
        }
        finally
        {
            _switching.Release();
        }
    }

    private async Task StartAsync()
    {
        // A file edited by hand may turn the server on without a token.
        if (string.IsNullOrEmpty(_settings.Token))
            _settings.RenewToken();

        // The empty builder reads neither environment variables nor an appsettings.json from the
        // working directory, so nothing outside LoupixDeck can change what is opened.
        WebApplicationBuilder builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.Services.AddSingleton<IHostLifetime, EmbeddedLifetime>();
        builder.Services.AddRouting();
        builder.Services.AddSingleton(_devices);
        builder.Services.AddSingleton(_approval);
        builder.Services.AddSingleton(_unseen);
        builder.Services.AddMcpServer(static options =>
        {
            options.ServerInfo = new() { Name = "LoupixDeck", Version = typeof(McpServerService).Assembly.GetName().Version?.ToString(3) ?? "0" };
            options.ServerInstructions = DeckTools.Instructions;
        }).WithHttpTransport(static options => options.Stateless = true).WithTools<DeckTools>(WithoutEmptyFields)
            .WithRequestFilters(static filters => filters.AddCallToolFilter(McpCalls.Filter));
        builder.WebHost.UseKestrelCore().ConfigureKestrel(kestrel =>
        {
            kestrel.AddServerHeader = false;
            kestrel.Limits.MaxRequestBodySize = 1024 * 1024;
            kestrel.Limits.MaxConcurrentConnections = 64;
            // This computer only: the traffic is not encrypted.
            kestrel.Listen(IPAddress.Loopback, Port);
        });

        WebApplication app = builder.Build();
        string token = _settings.Token;
        app.Use((context, next) => Authorize(context, next, token));
        app.UseRouting();
        app.MapMcp(Path);
        try
        {
            await app.StartAsync();
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }

        _app = app;
    }

    private async Task StopAsync()
    {
        if (_app is not { } app)
            return;

        _app = null;
        using (CancellationTokenSource timeout = new(TimeSpan.FromSeconds(2)))
            await app.StopAsync(timeout.Token);
        await app.DisposeAsync();
    }

    private static Task Authorize(HttpContext context, RequestDelegate next, string token)
    {
        // Web pages can reach a local port too. They always send an Origin, and through DNS rebinding
        // a foreign Host. No agent does either.
        if (context.Request.Headers.Origin.Count > 0 || context.Request.Host.Host is not ("127.0.0.1" or "localhost"))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        }

        byte[] expected = Encoding.UTF8.GetBytes("Bearer " + token);
        byte[] actual = Encoding.UTF8.GetBytes(context.Request.Headers.Authorization.ToString());
        if (!CryptographicOperations.FixedTimeEquals(expected, actual))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            context.Response.Headers.WWWAuthenticate = "Bearer";
            return Task.CompletedTask;
        }

        return next(context);
    }

    private void SetState(McpServerState state, string error = null, bool portInUse = false)
    {
        State = state;
        Error = error;
        PortInUse = portInUse;
        Changed?.Invoke();
    }

    /// <summary>The host must not react to Ctrl+C or end the process; the app does that.</summary>
    private sealed class EmbeddedLifetime : IHostLifetime
    {
        public Task WaitForStartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
