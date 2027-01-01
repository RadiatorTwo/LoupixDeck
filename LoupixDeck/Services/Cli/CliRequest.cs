using System.Text.Encodings.Web;
using System.Text.Json;

namespace LoupixDeck.Services.Cli;

/// <summary>
/// One request on the CLI channel, in either of its two forms.
/// </summary>
/// <remarks>
/// <para><b>Arguments</b>: a JSON object, <c>{"args":["page","3"]}</c>. The LoupixDeck executable
/// sends this, so every argument arrives exactly as the shell passed it, spaces included.</para>
/// <para><b>Text</b>: anything else, such as <c>page 3</c>. This is what a script writes to the
/// socket itself and what the installer sends to quit the app. It is split at whitespace, so an
/// argument cannot hold a space.</para>
/// </remarks>
internal sealed class CliRequest
{
    private static readonly JsonSerializerOptions WireOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private CliRequest(string device, bool json, IReadOnlyList<string> args, string text, string workingDirectory = null)
    {
        WorkingDirectory = workingDirectory;
        Device = device;
        Json = json;
        Args = args;
        Text = text;
    }

    /// <summary>The device the request names with <c>--device</c>, or null for the main one.</summary>
    public string Device { get; }

    /// <summary>True when the answer is wanted as JSON (<c>--json</c>).</summary>
    public bool Json { get; }

    /// <summary>The verb or command id, followed by its arguments. Never empty.</summary>
    public IReadOnlyList<string> Args { get; }

    /// <summary>
    /// Everything after the options as one string, for a command written in the command syntax
    /// (<c>System.GotoPage(3)</c>). Verbatim for a text request.
    /// </summary>
    public string Text { get; }

    /// <summary>
    /// The folder the executable was called in, which a file name without a folder is read from.
    /// Null when the request does not say, as a text request never does.
    /// </summary>
    public string WorkingDirectory { get; }

    /// <summary>What the executable sends for <paramref name="args"/>, called in <paramref name="workingDirectory"/>.</summary>
    public static string Encode(IReadOnlyList<string> args, string workingDirectory = null)
    {
        Dictionary<string, object> request = new() { ["args"] = args };
        if (workingDirectory != null)
            request["cwd"] = workingDirectory;
        return JsonSerializer.Serialize(request, WireOptions);
    }

    /// <summary>Reads a request. Throws <see cref="CliException"/> when there is nothing to run.</summary>
    public static CliRequest Parse(string payload)
    {
        string text = payload?.Trim() ?? string.Empty;
        if (text.Length == 0)
            throw new CliException("empty command");

        return text[0] == '{' ? FromArguments(ReadArguments(text, out string workingDirectory), workingDirectory) : FromText(text);
    }

    private static CliRequest FromArguments(IReadOnlyList<string> args, string workingDirectory)
    {
        int used = ReadOptions(args, out string device, out bool json);
        string[] rest = [.. args.Skip(used)];
        if (rest.Length == 0)
            throw new CliException(device == null ? "empty command" : "no command after --device");

        return new CliRequest(device, json, rest, string.Join(' ', rest), workingDirectory);
    }

    private static CliRequest FromText(string text)
    {
        // The start of every token is kept, so what follows the options stays exactly as written.
        List<string> tokens = [];
        List<int> starts = [];
        int position = 0;
        while (position < text.Length)
        {
            while (position < text.Length && char.IsWhiteSpace(text[position]))
                position++;
            if (position == text.Length)
                break;

            int start = position;
            while (position < text.Length && !char.IsWhiteSpace(text[position]))
                position++;
            tokens.Add(text[start..position]);
            starts.Add(start);
        }

        int used = ReadOptions(tokens, out string device, out bool json);
        if (used == tokens.Count)
            throw new CliException(device == null ? "empty command" : "no command after --device");

        return new CliRequest(device, json, [.. tokens.Skip(used)], text[starts[used]..]);
    }

    /// <summary>Reads the options in front of the command and returns how many arguments they took.</summary>
    private static int ReadOptions(IReadOnlyList<string> args, out string device, out bool json)
    {
        const string deviceOption = "--device";
        device = null;
        json = false;
        int index = 0;
        while (index < args.Count)
        {
            string arg = args[index];
            if (arg.Equals(deviceOption, StringComparison.OrdinalIgnoreCase) || arg.Equals("-d", StringComparison.OrdinalIgnoreCase))
            {
                if (index + 1 >= args.Count)
                    throw new CliException($"no device after {arg}");

                device = args[index + 1];
                index += 2;
            }
            else if (arg.StartsWith(deviceOption + "=", StringComparison.OrdinalIgnoreCase))
            {
                device = arg[(deviceOption.Length + 1)..];
                index++;
            }
            else if (arg.Equals("--json", StringComparison.OrdinalIgnoreCase))
            {
                json = true;
                index++;
            }
            else
            {
                break;
            }
        }

        return index;
    }

    private static IReadOnlyList<string> ReadArguments(string json, out string workingDirectory)
    {
        workingDirectory = null;
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("args", out JsonElement args)
                && args.ValueKind == JsonValueKind.Array
                && args.EnumerateArray().All(static a => a.ValueKind == JsonValueKind.String))
            {
                // Only a full path can be the start of a relative one.
                if (document.RootElement.TryGetProperty("cwd", out JsonElement cwd) && cwd.ValueKind == JsonValueKind.String
                    && Path.IsPathFullyQualified(cwd.GetString()))
                {
                    workingDirectory = cwd.GetString();
                }

                return [.. args.EnumerateArray().Select(static a => a.GetString())];
            }
        }
        catch (JsonException)
        {
            // Reported below, like a document of the wrong shape.
        }

        throw new CliException("the request is not of the form {\"args\":[\"command\",\"argument\"]}");
    }
}

/// <summary>A mistake in a CLI request. Its message is the answer, after <c>ERROR: </c>.</summary>
internal sealed class CliException(string message) : Exception(message);
