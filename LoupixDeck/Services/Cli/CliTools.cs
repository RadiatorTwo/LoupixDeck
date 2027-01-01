using System.ComponentModel;
using System.Reflection;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using LoupixDeck.Services.Mcp;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace LoupixDeck.Services.Cli;

/// <summary>
/// Every tool of the MCP server as a CLI word: <c>set_button</c> is <c>set-button</c>, and its
/// parameters are written <c>name=value</c>. The words are read from the tools, so a new tool
/// is a new word with its help, and there is one implementation of every edit: the CLI and an
/// AI agent run the same checks, save the same way and share the undo steps.
/// </summary>
internal static class CliTools
{
    private const string Layout = "Layout";

    /// <summary>The parameter a tool that answers with a picture takes here only: the file to write it to.</summary>
    private const string PictureFile = "out";

    /// <summary>Shorter words for a tool.</summary>
    private static readonly Dictionary<string, string[]> Aliases = new()
    {
        ["set_wallpaper"] = ["wallpaper"]
    };

    /// <summary>The names of all tools, longest first: the descriptions name one another, and here a tool is named as its word.</summary>
    private static readonly string[] Names =
    [
        .. typeof(DeckTools).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static)
            .Select(static method => method.GetCustomAttribute<McpServerToolAttribute>()?.Name)
            .Where(static name => name != null)
            .OrderByDescending(static name => name.Length)
    ];

    private static readonly JsonSerializerOptions Options = new(McpJsonUtilities.DefaultOptions)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static IReadOnlyList<CliVerb> All { get; } =
    [
        .. typeof(DeckTools).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static)
            .Select(static method => (Method: method, Tool: method.GetCustomAttribute<McpServerToolAttribute>()))
            .Where(static found => found.Tool?.Name != null)
            .OrderBy(static found => found.Method.MetadataToken)
            .Select(static found => Word(found.Method, found.Tool.Name))
    ];

    private static CliVerb Word(MethodInfo method, string tool)
    {
        string description = InWords(method.GetCustomAttribute<DescriptionAttribute>()?.Description ?? string.Empty);
        bool takesArguments = method.GetParameters().Any(static p => p.ParameterType != typeof(CancellationToken));
        Lazy<AIFunction> function = new(() => Function(method, tool));
        return new CliVerb(Layout, tool.Replace('_', '-'), takesArguments ? "[<parameter>=<value>...]" : string.Empty,
            FirstSentence(description), call => Run(call, function.Value, IsPicture(method)))
        {
            Aliases = Aliases.GetValueOrDefault(tool) ?? [],
            // The tool says so itself when it needs a deck and none runs.
            NeedsDevice = false,
            Explain = () => Explain(description, function.Value, IsPicture(method))
        };
    }

    private static AIFunction Function(MethodInfo method, string tool)
    {
        AIFunctionFactoryOptions options = new()
        {
            Name = tool,
            SerializerOptions = Options,
            // The value itself: a picture is not to be turned into text.
            MarshalResult = static (result, _, _) => ValueTask.FromResult(result)
        };
        return method.IsStatic
            ? AIFunctionFactory.Create(method, (object)null, options)
            : AIFunctionFactory.Create(method, static _ => Program.RootServices.GetRequiredService<IMcpServerService>().CreateTools(), options);
    }

    private static bool IsPicture(MethodInfo method) =>
        method.ReturnType == typeof(Task<IEnumerable<ContentBlock>>) || method.ReturnType == typeof(IEnumerable<ContentBlock>);

    // ──────── Running ────────

    private static async Task<string> Run(CliCall call, AIFunction function, bool picture)
    {
        JsonObject arguments = ReadArguments(call, function.JsonSchema, picture, out string pictureFile);
        if (picture && pictureFile == null)
            throw new CliException($"{PictureFile}=<file> is missing: the file to write the picture to");

        JsonElement given = JsonSerializer.SerializeToElement(arguments, Options);
        if (McpCalls.FindUnknown(function.JsonSchema, given) is { } unknown)
            throw new CliException(unknown);

        object result;
        try
        {
            result = await function.InvokeAsync(new AIFunctionArguments(given.EnumerateObject().ToDictionary(static p => p.Name, static p => (object)p.Value)));
        }
        catch (Exception ex) when (ex is McpException or JsonException or ArgumentException)
        {
            throw new CliException(ex.Message);
        }

        return result switch
        {
            null => "OK",
            string text => text,
            IEnumerable<ContentBlock> blocks => Write(blocks, pictureFile),
            _ => JsonSerializer.Serialize(result, Options)
        };
    }

    private static string Write(IEnumerable<ContentBlock> blocks, string file)
    {
        List<string> lines = [];
        foreach (ContentBlock block in blocks)
        {
            if (block is ImageContentBlock image)
            {
                File.WriteAllBytes(file, image.DecodedData.ToArray());
                lines.Insert(0, $"OK: written to {file}");
            }
            else if (block is TextContentBlock text)
            {
                lines.Add(text.Text);
            }
        }

        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>The arguments as the tool takes them: each value in the type its parameter has.</summary>
    private static JsonObject ReadArguments(CliCall call, JsonElement schema, bool picture, out string pictureFile)
    {
        pictureFile = null;
        Dictionary<string, JsonElement> parameters = Parameters(schema);
        JsonObject arguments = [];
        List<string> loose = [];
        foreach (string arg in call.Args)
        {
            int split = arg.IndexOf('=');
            string name = split > 0 ? parameters.Keys.FirstOrDefault(k => k.Equals(arg[..split], StringComparison.OrdinalIgnoreCase)) : null;
            if (split > 0 && picture && arg[..split].Equals(PictureFile, StringComparison.OrdinalIgnoreCase))
            {
                pictureFile = call.FullPath(arg[(split + 1)..]);
            }
            else if (name != null)
            {
                if (arguments.ContainsKey(name))
                    throw new CliException($"'{name}' is given twice");

                arguments[name] = Value(call, name, parameters[name], arg[(split + 1)..]);
            }
            else if (split > 0 && IsName(arg[..split]))
            {
                throw new CliException(parameters.Count == 0
                    ? $"there is no parameter '{arg[..split]}'. This command takes none."
                    : $"there is no parameter '{arg[..split]}'. There are: {string.Join(", ", parameters.Keys)}.");
            }
            else
            {
                loose.Add(arg);
            }
        }

        // A word without a name is a switch ("clear"), one of the choices of a parameter ("add",
        // "left"), or part of the one value that has to be given ("search-icons light bulb").
        List<string> words = [];
        foreach (string word in loose)
        {
            if (parameters.Keys.FirstOrDefault(k => k.Equals(word, StringComparison.OrdinalIgnoreCase)) is { } flag
                && TypeOf(parameters[flag]) == "boolean" && !arguments.ContainsKey(flag))
            {
                arguments[flag] = true;
                continue;
            }

            (string Name, string Value)[] choices =
            [
                .. parameters.Where(p => !arguments.ContainsKey(p.Key))
                    .Select(p => (p.Key, Choices(p.Value).FirstOrDefault(c => c.Equals(word, StringComparison.OrdinalIgnoreCase))))
                    .Where(static c => c.Item2 != null)
            ];
            if (choices.Length > 1)
                throw new CliException($"'{word}' fits {string.Join(" and ", choices.Select(static c => c.Name))}. Write it as {choices[0].Name}={word}.");
            if (choices.Length == 1)
                arguments[choices[0].Name] = choices[0].Value;
            else
                words.Add(word);
        }

        string[] required = [.. Required(schema).Where(name => !arguments.ContainsKey(name))];
        if (words.Count > 0)
        {
            if (required.Length != 1)
                throw new CliException($"'{words[0]}' is not of the form parameter=value");

            arguments[required[0]] = Value(call, required[0], parameters[required[0]], string.Join(' ', words));
        }
        else if (required.Length > 0)
        {
            throw new CliException($"{string.Join(", ", required)} {(required.Length == 1 ? "is" : "are")} missing");
        }

        if (call.DeviceGiven && parameters.ContainsKey("device") && !arguments.ContainsKey("device"))
            arguments["device"] = call.Host.Device.ScopeKey;
        return arguments;
    }

    private static bool IsName(string text) => text.All(static c => char.IsAsciiLetterOrDigit(c) || c == '_');

    private static JsonNode Value(CliCall call, string name, JsonElement schema, string text)
    {
        string type = TypeOf(schema);
        switch (type)
        {
            case "string":
                // A file is named from where the command is typed; the tool wants all of its path.
                return Describe(schema).Contains("Full path", StringComparison.OrdinalIgnoreCase) ? call.FullPath(text) : text;
            case "boolean":
                return text.ToLowerInvariant() switch
                {
                    "true" or "on" or "yes" or "1" => true,
                    "false" or "off" or "no" or "0" => false,
                    _ => throw new CliException($"'{text}' is not true or false for {name}")
                };
            case "integer" or "number":
                return Parse(text) is JsonValue number && number.GetValueKind() == JsonValueKind.Number
                    ? number
                    : throw new CliException($"'{text}' is not a number for {name}");
            case "array" when !text.TrimStart().StartsWith('[') && schema.TryGetProperty("items", out JsonElement items)
                              && TypeOf(items) is "string" or "integer" or "number" or "boolean":
                // A list of plain values may be written with commas.
                return new JsonArray([.. text.Split(',', StringSplitOptions.TrimEntries).Select(item => Value(call, name, items, item))]);
            case "array" or "object":
                return Parse(text) ?? throw new CliException($"{name} takes JSON, such as {(type == "array" ? "'[{...}]'" : "'{...}'")}. \"LoupixDeck help\" with the command shows its fields.");
            default:
                return Parse(text) ?? text;
        }
    }

    private static JsonNode Parse(string text)
    {
        try
        {
            return JsonNode.Parse(text);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // ──────── Reading the schema of a tool ────────

    private static Dictionary<string, JsonElement> Parameters(JsonElement schema) =>
        schema.ValueKind == JsonValueKind.Object && schema.TryGetProperty("properties", out JsonElement properties)
            ? properties.EnumerateObject().ToDictionary(static p => p.Name, static p => p.Value)
            : [];

    private static string[] Required(JsonElement schema) =>
        schema.ValueKind == JsonValueKind.Object && schema.TryGetProperty("required", out JsonElement required)
            ? [.. required.EnumerateArray().Select(static r => r.GetString())]
            : [];

    private static string Describe(JsonElement schema) =>
        schema.ValueKind == JsonValueKind.Object && schema.TryGetProperty("description", out JsonElement description)
            ? description.GetString() ?? string.Empty
            : string.Empty;

    /// <summary>The values a parameter can have, when it is one of a few.</summary>
    private static string[] Choices(JsonElement schema) =>
        schema.ValueKind == JsonValueKind.Object && schema.TryGetProperty("enum", out JsonElement values)
            ? [.. values.EnumerateArray().Where(static v => v.ValueKind == JsonValueKind.String).Select(static v => v.GetString())]
            : [];

    /// <summary>The JSON type of a value, without the null it may also be. Empty when the schema does not say.</summary>
    private static string TypeOf(JsonElement schema)
    {
        if (schema.ValueKind != JsonValueKind.Object || !schema.TryGetProperty("type", out JsonElement type))
            return string.Empty;

        return type.ValueKind == JsonValueKind.Array
            ? type.EnumerateArray().Select(static t => t.GetString()).FirstOrDefault(static t => t != "null") ?? string.Empty
            : type.GetString() ?? string.Empty;
    }

    // ──────── Help ────────

    /// <summary>A text of a tool with the CLI words in place of the tool names.</summary>
    private static string InWords(string text) =>
        Names.Aggregate(text, static (current, tool) => current.Replace(tool, tool.Replace('_', '-'), StringComparison.Ordinal));

    /// <summary>The start of a description, short enough for the list of all words.</summary>
    private static string FirstSentence(string description)
    {
        const int longest = 84;
        int end = description.IndexOfAny(['.', ':']);
        string sentence = end < 0 ? description : description[..end];
        if (sentence.Length <= longest)
            return sentence;

        int cut = sentence.LastIndexOf(' ', longest);
        return sentence[..cut].TrimEnd(',') + " ...";
    }

    private static string Explain(string description, AIFunction function, bool picture)
    {
        StringBuilder text = new();
        text.Append(Wrap(description, string.Empty));
        Dictionary<string, JsonElement> parameters = Parameters(function.JsonSchema);
        if (parameters.Count > 0 || picture)
        {
            string[] required = Required(function.JsonSchema);
            text.Append("\n\nParameters, written name=value:");
            foreach ((string name, JsonElement schema) in parameters)
                Field(text, name, schema, required.Contains(name), 1);
            if (picture)
                text.Append($"\n  {PictureFile} <file>, required\n{Wrap("The file to write the picture to, as PNG.", "      ")}");
            text.Append("\n\nA list of plain values may be written with commas. A value with fields is JSON, in quotes for the shell.\n"
                        + "A word without a name turns a true|false parameter on, picks one of the choices of a parameter, or is\n"
                        + "the value of the one parameter that is required.");
        }

        return text.ToString();
    }

    private static void Field(StringBuilder text, string name, JsonElement schema, bool required, int depth)
    {
        string indent = new(' ', depth * 2);
        text.Append($"\n{indent}{name} {Shape(schema)}{(required ? ", required" : string.Empty)}");
        if (Describe(schema) is { Length: > 0 } description)
            text.Append('\n').Append(Wrap(InWords(description), indent + "    "));

        // The fields of a value, or of each value of a list.
        JsonElement inner = TypeOf(schema) == "array" && schema.TryGetProperty("items", out JsonElement items) ? items : schema;
        if (depth < 4)
        {
            string[] needed = Required(inner);
            foreach ((string field, JsonElement fieldSchema) in Parameters(inner))
                Field(text, field, fieldSchema, needed.Contains(field), depth + 2);
        }
    }

    private static string Shape(JsonElement schema)
    {
        if (Choices(schema) is { Length: > 0 } choices)
            return $"<{string.Join('|', choices)}>";

        return TypeOf(schema) switch
        {
            "array" when schema.TryGetProperty("items", out JsonElement items) => $"<list of {Shape(items).Trim('<', '>')}>",
            "object" => "<fields>",
            "integer" => "<whole number>",
            "boolean" => "<true|false>",
            "string" => "<text>",
            { Length: > 0 } type => $"<{type}>",
            _ => "<value>"
        };
    }

    private static string Wrap(string text, string indent)
    {
        const int width = 96;
        StringBuilder wrapped = new();
        int column = 0;
        foreach (string word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (column > 0 && column + 1 + word.Length > width - indent.Length)
            {
                wrapped.Append('\n');
                column = 0;
            }

            wrapped.Append(column == 0 ? indent : " ").Append(word);
            column += word.Length + 1;
        }

        return wrapped.ToString();
    }
}
