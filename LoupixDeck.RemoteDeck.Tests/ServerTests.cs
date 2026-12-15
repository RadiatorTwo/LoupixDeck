using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using LoupixDeck.Services.RemoteDeck;

namespace LoupixDeck.RemoteDeck.Tests;

/// <summary>Runs the real server on a loopback port.</summary>
public sealed class ServerTests : IAsyncLifetime
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private readonly TempDir _dir = new();
    private RemoteDeckService _service;

    public async Task InitializeAsync()
    {
        _service = new RemoteDeckService(_dir.File("remote-devices.json"), _dir.File("cert.pfx"),
            new RemoteDeckServerOptions { GreetingTimeout = TimeSpan.FromSeconds(1), DetachDelay = TimeSpan.FromSeconds(1), Announce = false });
        await _service.SetPortAsync(FreePort());
        await _service.SetEnabledAsync(true);
        Assert.Equal(RemoteDeckState.Running, _service.State);
    }

    public async Task DisposeAsync()
    {
        await _service.DisposeAsync();
        _dir.Dispose();
    }

    private static int FreePort()
    {
        using TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private async Task<ClientWebSocket> Connect(string fingerprint = null)
    {
        fingerprint ??= _service.Fingerprint;
        ClientWebSocket socket = new();
        socket.Options.RemoteCertificateValidationCallback = (_, certificate, _, _) =>
            RemoteDeckCertificate.Fingerprint((X509Certificate2)certificate) == fingerprint;
        using CancellationTokenSource timeout = new(Patience);
        await socket.ConnectAsync(new Uri($"wss://127.0.0.1:{_service.Port}/deck"), timeout.Token);
        return socket;
    }

    private static Task Send(ClientWebSocket socket, RemoteDeckMessage message) =>
        socket.SendAsync(RemoteDeckProtocol.Write(message), WebSocketMessageType.Text, true, CancellationToken.None);

    /// <summary>The next message apart from the layout, which follows every greeting, or null when the
    /// connection ended.</summary>
    private static async Task<RemoteDeckMessage> Receive(ClientWebSocket socket)
    {
        using CancellationTokenSource timeout = new(Patience);
        byte[] buffer = new byte[64 * 1024];
        try
        {
            while (true)
            {
                WebSocketReceiveResult result = await socket.ReceiveAsync(buffer, timeout.Token);
                if (result.MessageType == WebSocketMessageType.Close) return null;
                Assert.True(RemoteDeckProtocol.TryParse(buffer.AsSpan(0, result.Count), out RemoteDeckMessage message));
                if (message.Type != "layout") return message;
            }
        }
        catch (WebSocketException)
        {
            return null;
        }
    }

    /// <summary>The next control message of any type.</summary>
    private static async Task<RemoteDeckMessage> ReceiveAny(ClientWebSocket socket)
    {
        using CancellationTokenSource timeout = new(Patience);
        byte[] buffer = new byte[64 * 1024];
        WebSocketReceiveResult result;
        do result = await socket.ReceiveAsync(buffer, timeout.Token);
        while (result.MessageType == WebSocketMessageType.Binary);
        Assert.True(RemoteDeckProtocol.TryParse(buffer.AsSpan(0, result.Count), out RemoteDeckMessage message));
        return message;
    }

    private static async Task<RemoteDeckMessage> Greet(ClientWebSocket socket, RemoteDeckMessage message)
    {
        await Send(socket, message);
        return await Receive(socket);
    }

    private static RemoteDeckMessage PairMessage(string code) => new()
    {
        Type = "pair", Protocol = RemoteDeckProtocol.Version, Code = code, Client = new ClientInfo("Phone", "test", "1")
    };

    private static RemoteDeckMessage HelloMessage(DeviceCredentials device) => new()
    {
        Type = "hello", Protocol = RemoteDeckProtocol.Version, Id = device.Id, Token = device.Token,
        Client = new ClientInfo("Phone", "test", "1")
    };

    private string NewCode() => _service.IssueCode(null).Code;

    private async Task<DeviceCredentials> PairDevice()
    {
        using ClientWebSocket socket = await Connect();
        RemoteDeckMessage welcome = await Greet(socket, PairMessage(NewCode()));
        return welcome.Device;
    }

    private static async Task Eventually(Func<bool> condition)
    {
        using CancellationTokenSource timeout = new(Patience);
        while (!condition())
            await Task.Delay(20, timeout.Token);
    }

    [Fact]
    public async Task PairThenHello()
    {
        using ClientWebSocket first = await Connect();
        string code = NewCode();
        RemoteDeckMessage paired = await Greet(first, PairMessage(code));

        Assert.Equal("welcome", paired.Type);
        Assert.Equal(1, paired.Protocol.Major);
        Assert.Equal(_service.HostId, paired.Host.Id);
        Assert.NotNull(paired.Device.Token);
        await Eventually(() => _service.Devices.Single().IsConnected);

        using ClientWebSocket second = await Connect();
        RemoteDeckMessage welcome = await Greet(second, HelloMessage(paired.Device));
        Assert.Equal("welcome", welcome.Type);
        Assert.Equal(paired.Device.Id, welcome.Device.Id);
        Assert.Null(welcome.Device.Token);

        using ClientWebSocket reuse = await Connect();
        Assert.Equal("code-invalid", (await Greet(reuse, PairMessage(code))).Reason);
        Assert.Null(await Receive(reuse));
        Assert.Equal(WebSocketCloseStatus.PolicyViolation, reuse.CloseStatus);
    }

    [Fact]
    public async Task ForeignCertificateEndsTheHandshake() =>
        await Assert.ThrowsAsync<WebSocketException>(() => Connect("foreign"));

    [Fact]
    public async Task SilentClientIsDisconnected()
    {
        using ClientWebSocket socket = await Connect();
        Assert.Null(await Receive(socket));
        Assert.Empty(_service.Devices);
    }

    [Fact]
    public async Task OversizedAndBinaryGreetingsAreRefused()
    {
        using ClientWebSocket large = await Connect();
        await large.SendAsync(new byte[20 * 1024], WebSocketMessageType.Text, true, CancellationToken.None);
        Assert.Null(await Receive(large));

        using ClientWebSocket binary = await Connect();
        await binary.SendAsync(new byte[10], WebSocketMessageType.Binary, true, CancellationToken.None);
        Assert.Equal("bad-message", (await Receive(binary)).Reason);

        Assert.NotNull((await PairDevice()).Token);
    }

    [Fact]
    public async Task NewerConnectionReplacesTheOlder()
    {
        DeviceCredentials device = await PairDevice();
        using ClientWebSocket older = await Connect();
        Assert.Equal("welcome", (await Greet(older, HelloMessage(device))).Type);

        using ClientWebSocket newer = await Connect();
        Assert.Equal("welcome", (await Greet(newer, HelloMessage(device))).Type);

        Assert.Equal("replaced", (await Receive(older)).Reason);
        Assert.Null(await Receive(older));
        await older.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        await Task.Delay(300);

        Assert.True(_service.Devices.Single().IsConnected);
        Assert.Equal(9, (await Greet(newer, new RemoteDeckMessage { Type = "ping", N = 9 })).N);
    }

    [Fact]
    public async Task RemovedDeviceIsDisconnected()
    {
        DeviceCredentials device = await PairDevice();
        using ClientWebSocket socket = await Connect();
        await Greet(socket, HelloMessage(device));

        _service.Remove(device.Id);

        Assert.Equal("removed", (await Receive(socket)).Reason);
        Assert.Null(await Receive(socket));
        using ClientWebSocket again = await Connect();
        Assert.Equal("token-invalid", (await Greet(again, HelloMessage(device))).Reason);
        Assert.True(_service.Devices.Single().IsRemoved);
    }

    [Fact]
    public async Task DisconnectIsNoticed()
    {
        DeviceCredentials device = await PairDevice();
        ClientWebSocket socket = await Connect();
        await Greet(socket, HelloMessage(device));
        await Eventually(() => _service.Devices.Single().IsConnected);

        socket.Abort();

        await Eventually(() => !_service.Devices.Single().IsConnected);
    }

    [Fact]
    public async Task DeckComesAndGoesWithTheConnection()
    {
        DeviceCredentials device = await PairDevice();
        await Eventually(() => _service.Links.AttachedIds.Count == 0);

        ClientWebSocket socket = await Connect();
        await Greet(socket, HelloMessage(device));
        await Eventually(() => _service.Links.AttachedIds.SequenceEqual([device.Id]));

        RemoteDeckLink link = _service.Links.Get(device.Id);
        TaskCompletionSource<(int, bool)> press = new();
        link.Key += (index, down) => press.TrySetResult((index, down));
        await Send(socket, new RemoteDeckMessage { Type = "key", Index = 2, Down = true });
        Assert.Equal((2, true), await press.Task.WaitAsync(Patience));

        using (SkiaSharp.SKBitmap bitmap = new(180, 180))
            link.Screen.Write(0, bitmap, 0, 0);
        link.Show();
        byte[] buffer = new byte[64 * 1024];
        WebSocketReceiveResult result;
        do result = await socket.ReceiveAsync(buffer, CancellationToken.None).WaitAsync(Patience);
        while (result.MessageType != WebSocketMessageType.Binary);
        Assert.Equal(1, buffer[0]);
        Assert.Equal("keys", (await Receive(socket)).Type);

        _service.Remove(device.Id);
        Assert.Empty(_service.Links.AttachedIds);
        socket.Dispose();
    }

    [Fact]
    public async Task NewShapeStartsOver()
    {
        DeviceCredentials device = await PairDevice();
        using ClientWebSocket socket = await Connect();
        await Greet(socket, HelloMessage(device));
        await Eventually(() => _service.Links.AttachedIds.Count == 1);
        RemoteDeckLink old = _service.Links.Get(device.Id);

        _service.SetShape(device.Id, RemoteDeckShape.Default);
        Assert.Same(old, _service.Links.Get(device.Id));
        Assert.True(_service.Devices.Single().IsConnected);

        _service.SetShape(device.Id, new RemoteDeckShape(5, 2, 3));
        Assert.Empty(_service.Links.AttachedIds);
        Assert.Equal(new RemoteDeckShape(5, 2, 3), _service.Devices.Single().Shape);
        Assert.Null(await Receive(socket));
        Assert.Equal(WebSocketCloseStatus.EndpointUnavailable, socket.CloseStatus);

        using ClientWebSocket again = await Connect();
        await Send(again, HelloMessage(device));
        RemoteDeckMessage welcome = await ReceiveAny(again);
        RemoteDeckMessage layout = await ReceiveAny(again);
        Assert.Equal(("welcome", "layout"), (welcome.Type, layout.Type));
        Assert.Equal((5, 2, 3), (layout.Columns, layout.Rows, layout.Dials));
        await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);

        RemoteDeckLink link = _service.Links.Get(device.Id);
        using (SkiaSharp.SKBitmap bitmap = new(180, 180))
            link.Screen.Write(9, bitmap, 0, 0);
        link.Show();
        RemoteDeckMessage keys;
        do keys = await ReceiveAny(again);
        while (keys.Type != "keys");
        Assert.Equal((1, 9), (keys.N, keys.Keys.Single().Index));

        // Longer than a dropped deck stays.
        await Task.Delay(1500);
        Assert.Equal([device.Id], _service.Links.AttachedIds);
    }

    [Fact]
    public async Task HostChecksTheConnection()
    {
        await _service.DisposeAsync();
        _service = new RemoteDeckService(_dir.File("remote-devices.json"), _dir.File("cert.pfx"), new RemoteDeckServerOptions
        {
            PingInterval = TimeSpan.FromMilliseconds(100), SilenceTimeout = TimeSpan.FromMilliseconds(600), Announce = false
        });
        _service.StartIfEnabled();
        await Eventually(() => _service.State == RemoteDeckState.Running);

        using ClientWebSocket socket = await Connect();
        Assert.Equal("welcome", (await Greet(socket, PairMessage(NewCode()))).Type);
        for (int i = 0; i < 12; i++)
        {
            RemoteDeckMessage ping = await Receive(socket);
            Assert.Equal("ping", ping.Type);
            await Send(socket, new RemoteDeckMessage { Type = "pong", N = ping.N });
        }

        // No more answers: the host gives up.
        while (await Receive(socket) != null) { }
        await Eventually(() => !_service.Devices.Single().IsConnected);
    }

    [Fact]
    public async Task UsedPortIsReported()
    {
        using TcpListener other = new(IPAddress.IPv6Any, 0);
        other.Server.DualMode = true;
        other.Start();

        await _service.SetPortAsync(((IPEndPoint)other.LocalEndpoint).Port);

        Assert.Equal(RemoteDeckState.Failed, _service.State);
        Assert.True(_service.PortInUse);

        await _service.SetPortAsync(FreePort());
        Assert.Equal(RemoteDeckState.Running, _service.State);
    }

    [Fact]
    public async Task DisablingClosesThePort()
    {
        DeviceCredentials device = await PairDevice();
        using ClientWebSocket socket = await Connect();
        await Greet(socket, HelloMessage(device));

        await _service.SetEnabledAsync(false);

        Assert.Equal(RemoteDeckState.Off, _service.State);
        Assert.Null(await Receive(socket));
        using TcpClient client = new();
        await Assert.ThrowsAsync<SocketException>(() => client.ConnectAsync(IPAddress.Loopback, _service.Port));
    }

    [Fact]
    public async Task OtherRequestsGetNothing()
    {
        using HttpClientHandler handler = new() { ServerCertificateCustomValidationCallback = static (_, _, _, _) => true };
        using HttpClient client = new(handler);
        foreach (string path in (string[])["/", "/deck", "/pair"])
        {
            using HttpResponseMessage response = await client.GetAsync($"https://127.0.0.1:{_service.Port}{path}");
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
    }

    [Fact]
    public async Task IdleConnectionIsClosed()
    {
        using TcpClient client = new();
        await client.ConnectAsync(IPAddress.Loopback, _service.Port);
        using System.Net.Security.SslStream tls = new(client.GetStream(), false, (_, _, _, _) => true);
        await tls.AuthenticateAsClientAsync("localhost");

        using CancellationTokenSource timeout = new(Patience);
        Assert.Equal(0, await tls.ReadAsync(new byte[1], timeout.Token));
    }

    [Fact]
    public async Task RemovedAndSwitchedOffWhenTheFileCannotBeWritten()
    {
        DeviceCredentials device = await PairDevice();
        using ClientWebSocket socket = await Connect();
        await Greet(socket, HelloMessage(device));
        Directory.CreateDirectory(_dir.File("remote-devices.json") + ".tmp");

        Assert.ThrowsAny<Exception>(() => _service.Remove(device.Id));
        Assert.Equal("removed", (await Receive(socket)).Reason);

        await _service.SetEnabledAsync(false);
        Assert.Equal(RemoteDeckState.Failed, _service.State);
        await Assert.ThrowsAnyAsync<Exception>(() => Connect());
    }

    [Fact]
    public async Task RestartCancelsThePairingCode()
    {
        string code = NewCode();
        await _service.SetPortAsync(FreePort());

        using ClientWebSocket socket = await Connect();
        Assert.Equal("code-invalid", (await Greet(socket, PairMessage(code))).Reason);
    }
}
