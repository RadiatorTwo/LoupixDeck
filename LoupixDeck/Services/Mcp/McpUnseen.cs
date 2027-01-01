using System.Text;
using LoupixDeck.Services.RemoteDeck;
using Newtonsoft.Json;

namespace LoupixDeck.Services.Mcp;

/// <summary>The guarded commands an agent assigned and the macros it saved while the user had allowed that for a
/// while, so nobody was shown them. A pause for presses does not cover these: each is asked once, on its first
/// press. Stored in <c>mcp-unseen.json</c>, so that a restart does not make them pass for seen.</summary>
public sealed class McpUnseen
{
    private readonly string _path;
    private readonly Lock _lock = new();
    private readonly HashSet<string> _commands;
    private readonly HashSet<string> _macros;

    private sealed record Content(string[] Commands = null, string[] Macros = null);

    public McpUnseen(string path)
    {
        _path = path;
        Content content = Read(path);
        _commands = new HashSet<string>(content.Commands ?? [], StringComparer.Ordinal);
        // The macro store finds a macro by its trimmed name, whatever the case.
        _macros = new HashSet<string>((content.Macros ?? []).Select(static m => m.Trim()), StringComparer.OrdinalIgnoreCase);
    }

    /// <param name="command">One command as <see cref="Models.CommandCall.ToLegacyString"/> writes it.</param>
    public bool HasCommand(string command)
    {
        lock (_lock)
            return _commands.Contains(command);
    }

    public bool HasMacro(string name)
    {
        lock (_lock)
            return _macros.Contains(name.Trim());
    }

    /// <summary>Notes that the user was shown these commands, or was not.</summary>
    public void SetCommands(IEnumerable<string> commands, bool seen) => Change(_commands, commands, seen);

    /// <summary>Notes that the user was shown the steps of this macro, or was not.</summary>
    public void SetMacro(string name, bool seen) => Change(_macros, [name.Trim()], seen);

    private void Change(HashSet<string> set, IEnumerable<string> entries, bool seen)
    {
        lock (_lock)
        {
            bool changed = false;
            foreach (string entry in entries)
                changed |= seen ? set.Remove(entry) : set.Add(entry);
            if (!changed)
                return;

            try
            {
                Content content = new([.. _commands.Order(StringComparer.Ordinal)], [.. _macros.Order(StringComparer.OrdinalIgnoreCase)]);
                PrivateFile.Write(_path, Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(content, Formatting.Indented)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // It still holds until the app ends.
                Console.WriteLine($"[MCP] {_path} cannot be written: {ex.Message}");
            }
        }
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
            Console.WriteLine($"[MCP] {path} cannot be read, nothing counts as unseen: {ex.Message}");
            return new Content();
        }
    }
}
