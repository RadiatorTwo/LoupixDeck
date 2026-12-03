// New code for LoupixDeck (MIT).
// The plugin host in loupedeckapp (plugin_host.py, plugin_port.py, dotnet/PluginApi) remains GPL-3 and is not included here.

using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;

namespace LoupixDeck.Services.LoupedeckPlugins;

public sealed class LoupedeckAction
{
    public string Name { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string Description { get; init; } = "";
    public string Group { get; init; } = "";
    public bool Adjustment { get; init; }
}

/// <summary>One local websocket a Node plugin connects to. The token is checked on InitConnection.</summary>
public sealed class LoupedeckPluginListener : IAsyncDisposable
{
    private readonly TcpListener _listener;

    private LoupedeckPluginListener(TcpListener listener) => _listener = listener;

    public string Url { get; private init; } = "";

    public static LoupedeckPluginListener Start()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        return new LoupedeckPluginListener(listener) { Url = "ws://127.0.0.1:" + port + "/" };
    }

    public async Task<WebSocket> AcceptAsync(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var client = await _listener.AcceptTcpClientAsync(timeout.Token);
        var stream = client.GetStream();
        var headers = await ReadHeadersAsync(stream, timeout.Token);
        var key = Header(headers, "Sec-WebSocket-Key");
        if (string.IsNullOrEmpty(key))
        {
            client.Dispose();
            throw new IOException("the plugin did not offer a websocket");
        }
        var accept = Convert.ToBase64String(SHA1.HashData(
            Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
        var response = "HTTP/1.1 101 Switching Protocols\r\n" +
                       "Upgrade: websocket\r\n" +
                       "Connection: Upgrade\r\n" +
                       "Sec-WebSocket-Accept: " + accept + "\r\n\r\n";
        var bytes = Encoding.ASCII.GetBytes(response);
        await stream.WriteAsync(bytes, timeout.Token);
        return WebSocket.CreateFromStream(stream, isServer: true, subProtocol: null, keepAliveInterval: TimeSpan.FromSeconds(30));
    }

    public ValueTask DisposeAsync()
    {
        _listener.Stop();
        return ValueTask.CompletedTask;
    }

    private static async Task<string> ReadHeadersAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        var data = new List<byte>(256);
        var one = new byte[1];
        while (data.Count < 8192)
        {
            if (await stream.ReadAsync(one, cancellationToken) == 0)
                break;
            data.Add(one[0]);
            if (data.Count >= 4 && data[^4] == '\r' && data[^3] == '\n' && data[^2] == '\r' && data[^1] == '\n')
                return Encoding.ASCII.GetString(data.ToArray());
        }
        throw new IOException("the plugin handshake did not finish");
    }

    private static string Header(string headers, string name)
    {
        foreach (var line in headers.Split("\r\n"))
        {
            var split = line.IndexOf(':');
            if (split > 0 && line[..split].Trim().Equals(name, StringComparison.OrdinalIgnoreCase))
                return line[(split + 1)..].Trim();
        }
        return "";
    }
}

/// <summary>Speaks the plugin's JSON messages on an open websocket.</summary>
public sealed class LoupedeckPluginLink
{
    private readonly WebSocket _socket;
    private readonly string _pluginName;
    private readonly CancellationToken _cancellation;
    private readonly Dictionary<int, TaskCompletionSource<JObject>> _waiting = new();
    private readonly Dictionary<string, string> _labels = new(StringComparer.Ordinal);
    private readonly Dictionary<string, byte[]> _images = new(StringComparer.Ordinal);
    private readonly object _gate = new();
    private readonly SemaphoreSlim _send = new(1, 1);
    private int _nextId;
    private List<LoupedeckAction> _actions = [];

    private LoupedeckPluginLink(WebSocket socket, string pluginName, CancellationToken cancellation)
    {
        _socket = socket;
        _pluginName = pluginName;
        _cancellation = cancellation;
    }

    public IReadOnlyList<LoupedeckAction> Actions => _actions;

    /// <summary>Events the plugin sends, such as a key shortcut or a changed action list. Called off the read loop.</summary>
    public Action<string, JObject> OnEvent { get; set; }

    public event Action ActionsUpdated;

    public string Label(string action)
    {
        lock (_gate)
            return _labels.TryGetValue(action, out var text) ? text : "";
    }

    public byte[] Image(string action)
    {
        lock (_gate)
            return _images.TryGetValue(action, out var bytes) ? bytes : null;
    }

    public static async Task<LoupedeckPluginLink> AcceptAsync(
        WebSocket socket, string token, string pluginName, CancellationToken cancellationToken)
    {
        var link = new LoupedeckPluginLink(socket, pluginName, cancellationToken);
        var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reading = Task.Run(() => link.ReadAsync(token, ready), cancellationToken);
        var opened = await Task.WhenAny(ready.Task, reading);
        if (opened != ready.Task)
            await reading;
        if (!await ready.Task)
            throw new IOException("the plugin did not introduce itself");
        var list = await link.SendAsync("GetActionList", new JObject { ["pluginName"] = pluginName });
        link._actions = ReadActions(list["data"] as JObject);
        _ = link.AskForText();
        _ = link.AskForImages();
        return link;
    }

    public async Task RefreshActionsAsync()
    {
        var list = await SendAsync("GetActionList", new JObject { ["pluginName"] = _pluginName });
        _actions = ReadActions(list["data"] as JObject);
        ActionsUpdated?.Invoke();
    }

    public async Task ExecuteAsync(string action, int? clicks)
    {
        if (clicks == null)
            await SendAsync("ExecuteCommand", new JObject
            {
                ["pluginName"] = _pluginName,
                ["actionName"] = action,
            });
        else
            await SendAsync("ExecuteAdjustment", new JObject
            {
                ["pluginName"] = _pluginName,
                ["actionName"] = action,
                ["clicks"] = clicks.Value,
            });
        _ = RememberText(action);
    }

    private async Task AskForText()
    {
        foreach (var action in _actions)
            await RememberText(action.Name);
    }

    private async Task AskForImages()
    {
        foreach (var action in _actions)
            await RememberImage(action.Name);
    }

    private async Task RememberText(string action)
    {
        try
        {
            var response = await SendAsync("GetActionText", new JObject
            {
                ["pluginName"] = _pluginName,
                ["actionName"] = action,
            });
            var data = response["data"];
            var text = data is JObject obj ? obj.Value<string>("text") : data?.Type == JTokenType.String ? data.Value<string>() : null;
            if (text == null)
                return;
            lock (_gate)
                _labels[action] = text;
        }
        catch (Exception ex) when (ex is IOException or WebSocketException or OperationCanceledException or TimeoutException)
        {
        }
    }

    private async Task RememberImage(string action)
    {
        try
        {
            var response = await SendAsync("GetActionImage", new JObject
            {
                ["pluginName"] = _pluginName,
                ["actionName"] = action,
            });
            var bytes = ImageBytes(response["data"]);
            if (bytes == null || bytes.Length == 0)
                return;
            lock (_gate)
                _images[action] = bytes;
        }
        catch (Exception ex) when (ex is IOException or WebSocketException or OperationCanceledException or TimeoutException)
        {
        }
    }

    private static byte[] ImageBytes(JToken data)
    {
        if (data is JObject obj)
            data = obj["image"] ?? obj["data"] ?? obj["base64"];
        var text = data?.Type == JTokenType.String ? data.Value<string>() : null;
        if (string.IsNullOrEmpty(text))
            return null;
        var payload = text.StartsWith("data:", StringComparison.OrdinalIgnoreCase)
            ? text[(text.IndexOf(',') + 1)..]
            : text;
        try
        {
            return Convert.FromBase64String(payload);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private async Task ReadAsync(string token, TaskCompletionSource<bool> ready)
    {
        try
        {
            var introduced = false;
            while (_socket.State == WebSocketState.Open && !_cancellation.IsCancellationRequested)
            {
                var message = await ReceiveAsync();
                if (message == null)
                    break;
                var name = message.Value<string>("name") ?? "";
                var kind = message.Value<string>("messageType") ?? "";
                if (!introduced)
                {
                    var parameters = message["parameters"] as JObject;
                    var ok = name == "InitConnection" && kind == "Request" &&
                             Same(parameters?.Value<string>("sessionToken"), token) &&
                             parameters?.Value<string>("pluginName") == _pluginName;
                    await ReplyAsync(message.Value<int?>("id") ?? 0, "InitConnection", ok);
                    introduced = true;
                    ready.TrySetResult(ok);
                    if (!ok)
                        break;
                    continue;
                }
                if (kind == "Event")
                {
                    var sink = OnEvent;
                    var parameters = message["parameters"] as JObject ?? [];
                    if (sink != null)
                        _ = Task.Run(() => sink(name, parameters));
                    continue;
                }
                if (name == "ActionTextChanged")
                {
                    var parameters = message["parameters"] as JObject;
                    var action = parameters?.Value<string>("actionName");
                    if (!string.IsNullOrEmpty(action))
                    {
                        lock (_gate)
                            _labels[action] = parameters?.Value<string>("text") ?? "";
                    }
                    continue;
                }
                if (kind != "Response")
                    continue;
                var id = message.Value<int?>("id") ?? 0;
                TaskCompletionSource<JObject> pending;
                lock (_gate)
                {
                    if (!_waiting.Remove(id, out pending))
                        pending = null;
                }
                pending?.TrySetResult(message);
            }
        }
        catch (Exception ex) when (ex is IOException or WebSocketException or OperationCanceledException)
        {
        }
        finally
        {
            ready.TrySetResult(false);
            List<TaskCompletionSource<JObject>> pending;
            lock (_gate)
                pending = _waiting.Values.ToList();
            foreach (var item in pending)
                item.TrySetCanceled();
        }
    }

    private async Task<JObject> SendAsync(string name, JObject parameters)
    {
        var id = Interlocked.Increment(ref _nextId);
        var pending = new TaskCompletionSource<JObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
            _waiting[id] = pending;
        var body = new JObject
        {
            ["id"] = id,
            ["name"] = name,
            ["messageType"] = "Request",
            ["parameters"] = parameters,
        };
        var bytes = Encoding.UTF8.GetBytes(body.ToString(Newtonsoft.Json.Formatting.None));
        await _send.WaitAsync(_cancellation);
        try
        {
            await _socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, _cancellation);
        }
        finally
        {
            _send.Release();
        }
        return await pending.Task.WaitAsync(TimeSpan.FromSeconds(8), _cancellation);
    }

    private Task ReplyAsync(int id, string name, bool ok)
    {
        var body = new JObject
        {
            ["id"] = id,
            ["name"] = name,
            ["messageType"] = "Response",
            ["data"] = JValue.CreateNull(),
            ["failed"] = !ok,
            ["errorCode"] = ok ? 0 : 10001,
            ["errorMessage"] = ok ? "" : "unknown plugin or token",
        };
        var bytes = Encoding.UTF8.GetBytes(body.ToString(Newtonsoft.Json.Formatting.None));
        return _socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, _cancellation);
    }

    private async Task<JObject> ReceiveAsync()
    {
        var buffer = new byte[64 * 1024];
        using var message = new MemoryStream();
        while (true)
        {
            var result = await _socket.ReceiveAsync(buffer, _cancellation);
            if (result.MessageType == WebSocketMessageType.Close)
                return null;
            if (message.Length + result.Count > 8 * 1024 * 1024)
                throw new IOException("the plugin sent a message that is too large");
            message.Write(buffer, 0, result.Count);
            if (result.EndOfMessage)
                break;
        }
        if (message.Length == 0)
            return null;
        return JObject.Parse(Encoding.UTF8.GetString(message.ToArray()));
    }

    private static List<LoupedeckAction> ReadActions(JObject data)
    {
        var actions = new List<LoupedeckAction>();
        Add(actions, data?["commands"] as JArray, adjustment: false);
        Add(actions, data?["adjustments"] as JArray, adjustment: true);
        return actions;
    }

    private static void Add(List<LoupedeckAction> actions, JArray items, bool adjustment)
    {
        if (items == null)
            return;
        foreach (var item in items.OfType<JObject>())
        {
            var name = item.Value<string>("name");
            if (string.IsNullOrEmpty(name))
                continue;
            actions.Add(new LoupedeckAction
            {
                Name = name,
                DisplayName = item.Value<string>("displayName") ?? name,
                Description = item.Value<string>("description") ?? "",
                Group = item.Value<string>("groupName") ?? "",
                Adjustment = adjustment,
            });
        }
    }

    private static bool Same(string offered, string expected)
    {
        var left = Encoding.UTF8.GetBytes(offered ?? "");
        var right = Encoding.UTF8.GetBytes(expected ?? "");
        return left.Length == right.Length && CryptographicOperations.FixedTimeEquals(left, right);
    }
}
