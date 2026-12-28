using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using LoupixDeck.Services.RemoteDeck;
using Newtonsoft.Json;

namespace LoupixDeck.Services.Mcp;

/// <summary>The settings of the MCP server, stored in <c>mcp.json</c>. The file holds the access token,
/// so only the user can read it.</summary>
public sealed class McpSettings
{
    public const int DefaultPort = 47816;

    private const int TokenBytes = 32;

    private readonly string _path;
    private Content _content;

    private sealed record Content(bool Enabled = false, int Port = DefaultPort, string Token = null);

    public McpSettings(string path)
    {
        _path = path;
        _content = Read(path);
        if (_content.Port is < 1024 or > 65535)
            _content = _content with { Port = DefaultPort };
    }

    public bool Enabled => _content.Enabled;
    public int Port => _content.Port;

    /// <summary>What an agent has to send; null until the server was turned on once.</summary>
    public string Token => _content.Token;

    public void SetEnabled(bool enabled) =>
        Store(_content with { Enabled = enabled, Token = string.IsNullOrEmpty(_content.Token) ? CreateToken() : _content.Token });

    public void SetPort(int port) => Store(_content with { Port = port });

    public void RenewToken() => Store(_content with { Token = CreateToken() });

    private static string CreateToken() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(TokenBytes));

    private void Store(Content content)
    {
        PrivateFile.Write(_path, Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(content, Formatting.Indented)));
        _content = content;
    }

    private static Content Read(string path)
    {
        if (!File.Exists(path))
            return new Content();

        try
        {
            return JsonConvert.DeserializeObject<Content>(File.ReadAllText(path)) ?? new Content();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // Unreadable content means off, never an open server.
            Console.WriteLine($"[MCP] {path} cannot be read, using the defaults: {ex.Message}");
            return new Content();
        }
    }
}
