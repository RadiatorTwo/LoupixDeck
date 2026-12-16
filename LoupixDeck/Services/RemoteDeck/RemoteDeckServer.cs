using System.Net;
using System.Net.WebSockets;
using System.Reflection;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace LoupixDeck.Services.RemoteDeck;

public sealed record RemoteDeckServerOptions
{
    /// <summary>How long a client may take for its first message.</summary>
    public TimeSpan GreetingTimeout { get; init; } = TimeSpan.FromSeconds(5);

    public TimeSpan PingInterval { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>A connection without any message for this long is dropped.</summary>
    public TimeSpan SilenceTimeout { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>How long a deck stays attached after its connection dropped.</summary>
    public TimeSpan DetachDelay { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Whether the network is told about the server.</summary>
    public bool Announce { get; init; } = true;
}

/// <summary>The WebSocket endpoint and the sessions of the connected devices.</summary>
public sealed class RemoteDeckServer(
    RemoteDeviceStore store,
    RemoteDeckAuthenticator authenticator,
    RemoteDeckLinks links,
    RemoteDeckServerOptions options)
{
    private const int MaxPendingGreetings = 16;

    private static readonly string AppVersion = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0";

    private readonly Lock _gate = new();
    private readonly Dictionary<string, RemoteDeckSession> _sessions = [];
    private WebApplication _app;
    private CancellationTokenSource _stopping;
    private int _pendingGreetings;

    /// <summary>Raised on a network thread after a device connected or disconnected.</summary>
    public event Action SessionsChanged;

    /// <summary>Raised on a network thread after a device was paired.</summary>
    public event Action<RemoteDevice> Paired;

    public bool IsConnected(string deviceId)
    {
        lock (_gate)
            return _sessions.ContainsKey(deviceId);
    }

    /// <exception cref="IOException">The port cannot be opened.</exception>
    public async Task StartAsync(int port, X509Certificate2 certificate)
    {
        // The empty builder reads neither environment variables nor an appsettings.json from the
        // working directory, so nothing outside LoupixDeck can change what is opened.
        WebApplicationBuilder builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.Services.AddSingleton<IHostLifetime, EmbeddedLifetime>();
        builder.WebHost.UseKestrelCore().ConfigureKestrel(kestrel =>
        {
            kestrel.AddServerHeader = false;
            kestrel.Limits.RequestHeadersTimeout = options.GreetingTimeout;
            // Applies until the first byte of a request; the default is over two minutes.
            kestrel.Limits.KeepAliveTimeout = options.GreetingTimeout;
            kestrel.Limits.MaxConcurrentConnections = 256;
            kestrel.ListenAnyIP(port, listen =>
            {
                // WebSockets need HTTP/1.1.
                listen.Protocols = HttpProtocols.Http1;
                listen.UseHttps(certificate, https => https.HandshakeTimeout = options.GreetingTimeout);
            });
        });

        WebApplication app = builder.Build();
        CancellationTokenSource stopping = new();
        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.Zero });
        app.Run(context => HandleAsync(context, stopping.Token));
        try
        {
            await app.StartAsync();
        }
        catch
        {
            stopping.Dispose();
            await app.DisposeAsync();
            throw;
        }

        _app = app;
        _stopping = stopping;
    }

    public async Task StopAsync()
    {
        if (_app is not { } app)
            return;

        _app = null;
        await _stopping.CancelAsync();
        using (CancellationTokenSource timeout = new(TimeSpan.FromSeconds(2)))
            await app.StopAsync(timeout.Token);
        await app.DisposeAsync();
        _stopping.Dispose();
    }

    /// <summary>Closes the device's connection, if there is one.</summary>
    /// <param name="deviceId">The device.</param>
    /// <param name="reason">Why it is rejected, or null when it should come back.</param>
    public void Disconnect(string deviceId, string reason)
    {
        RemoteDeckSession session;
        lock (_gate)
            _sessions.TryGetValue(deviceId, out session);
        session?.Close(reason);
    }

    private async Task HandleAsync(HttpContext context, CancellationToken stopping)
    {
        if (context.Request.Path != RemoteDeckProtocol.Path || !context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        RemoteDeckSession session = null;
        using WebSocket socket = await AcceptAsync(context);
        if (socket == null)
            return;

        try
        {
            session = await GreetAsync(socket, context.Connection.RemoteIpAddress ?? IPAddress.None, stopping);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[RemoteDeck] Greeting failed: {ex.Message}");
            await RemoteDeckSocket.RejectAsync(socket, RejectReasons.Internal);
        }
        finally
        {
            Interlocked.Decrement(ref _pendingGreetings);
        }

        if (session == null)
            return;

        try
        {
            await session.RunAsync();
        }
        finally
        {
            Unregister(session);
        }
    }

    /// <summary>Accepts the socket and counts it as pending; null when too many are waiting.</summary>
    private async Task<WebSocket> AcceptAsync(HttpContext context)
    {
        if (Interlocked.Increment(ref _pendingGreetings) <= MaxPendingGreetings)
        {
            try
            {
                return await context.WebSockets.AcceptWebSocketAsync();
            }
            catch
            {
                Interlocked.Decrement(ref _pendingGreetings);
                throw;
            }
        }

        Interlocked.Decrement(ref _pendingGreetings);
        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        return null;
    }

    /// <summary>Authenticates the client; null when it was refused or left.</summary>
    private async Task<RemoteDeckSession> GreetAsync(WebSocket socket, IPAddress remote, CancellationToken stopping)
    {
        ReceivedMessage first;
        using (CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping))
        {
            timeout.CancelAfter(options.GreetingTimeout);
            first = await RemoteDeckSocket.ReceiveAsync(socket, timeout.Token);
        }

        if (first == null)
            return null;

        AuthResult result = authenticator.Authenticate(first.Message, remote);
        if (result.Reason != null)
        {
            Console.WriteLine($"[RemoteDeck] Refused a connection from {remote}: {result.Reason}");
            await RemoteDeckSocket.RejectAsync(socket, result.Reason);
            return null;
        }

        RemoteDeckSession session = new(socket, result.Device, options, stopping);
        session.Send(new RemoteDeckMessage
        {
            Type = RemoteDeckMessageTypes.Welcome,
            Protocol = RemoteDeckProtocol.Version,
            Capabilities = [RemoteDeckProtocol.LayersCapability],
            Host = new HostInfo(store.HostId, Environment.MachineName, AppVersion),
            Device = new DeviceCredentials(result.Device.Id, result.Token)
        });
        Register(session, result.Token ?? first.Message.Token, first.Message);
        if (result.Token != null)
            Paired?.Invoke(result.Device);
        return session;
    }

    private void Register(RemoteDeckSession session, string token, RemoteDeckMessage greeting)
    {
        string id = session.Device.Id;
        RemoteDeckSession older;
        lock (_gate)
        {
            // The device may have been removed or given to another phone since the token was checked.
            // Checked under the lock, so an outdated session never takes the place of a newer one.
            if (store.Authenticate(id, token) == null)
            {
                session.Close(RejectReasons.Removed);
                return;
            }

            _sessions.TryGetValue(id, out older);
            _sessions[id] = session;
            // The link that took the session, because a new shape could replace it at any time. Nothing is
            // received before the session runs.
            RemoteDeckLink link = links.Connect(id, session, greeting.ImageCache,
                greeting.Capabilities?.Contains(RemoteDeckProtocol.LayersCapability) == true);
            session.Received += message => link.Receive(session, message);
        }

        Console.WriteLine($"[RemoteDeck] '{session.Device.Name}' ({id}) connected.");
        older?.Close(RejectReasons.Replaced);
        SessionsChanged?.Invoke();
    }

    private void Unregister(RemoteDeckSession session)
    {
        lock (_gate)
        {
            // A newer connection of the same device stays registered.
            if (_sessions.TryGetValue(session.Device.Id, out RemoteDeckSession current) && ReferenceEquals(current, session))
                _sessions.Remove(session.Device.Id);
            links.Disconnect(session.Device.Id, session);
        }

        Console.WriteLine($"[RemoteDeck] '{session.Device.Name}' ({session.Device.Id}) disconnected.");
        SessionsChanged?.Invoke();
    }

    /// <summary>Replaces the console lifetime, which would take over Ctrl+C and SIGTERM from the app.</summary>
    private sealed class EmbeddedLifetime : IHostLifetime
    {
        public Task WaitForStartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
