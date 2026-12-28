using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace LoupixDeck.Services.Mcp;

/// <summary>What every tool call goes through.</summary>
public static class McpCalls
{
    private sealed class CallInfo
    {
        public string Workspace { get; set; }
        public CancellationToken Cancellation { get; init; }
    }

    private static readonly AsyncLocal<CallInfo> Current = new();

    /// <summary>Refuses fields the tool does not have, which would be ignored without a word, and says
    /// which workspace the call was about: it may not be the one the agent has in mind.</summary>
    public static McpRequestHandler<CallToolRequestParams, CallToolResult> Filter(
        McpRequestHandler<CallToolRequestParams, CallToolResult> next) => async (context, cancellationToken) =>
    {
        if (context.MatchedPrimitive is McpServerTool tool && context.Params?.Arguments is { } arguments
            && FindUnknown(tool.ProtocolTool.InputSchema, JsonSerializer.SerializeToElement(arguments, McpJsonUtilities.DefaultOptions)) is { } unknown)
            return new CallToolResult { IsError = true, Content = [new TextContentBlock { Text = unknown + " Nothing was changed." }] };

        // Stopping comes first when the user turns the server off or renews the token; the request itself ends later.
        using CancellationTokenSource revoked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken,
            context.Services?.GetService<IHostApplicationLifetime>()?.ApplicationStopping ?? CancellationToken.None);
        CallInfo call = new() { Cancellation = revoked.Token };
        Current.Value = call;
        CallToolResult result = await next(context, revoked.Token);
        if (call.Workspace != null)
            result.Content = [.. result.Content, new TextContentBlock { Text = $"Workspace: {call.Workspace}" }];
        return result;
    };

    /// <summary>Cancelled when the agent of the running call gives up or loses its access. It must not change anything from then on.</summary>
    public static CancellationToken Cancellation => Current.Value?.Cancellation ?? CancellationToken.None;

    /// <summary>Notes the workspace a running call works on, as Profile/Workspace.</summary>
    public static void ReportWorkspace(string name)
    {
        if (Current.Value is { } call)
            call.Workspace = name;
    }

    /// <summary>What is wrong when <paramref name="value"/> has a field <paramref name="schema"/> does not describe, or null.</summary>
    public static string FindUnknown(JsonElement schema, JsonElement value, string path = "")
    {
        if (schema.ValueKind != JsonValueKind.Object)
            return null;

        if (value.ValueKind == JsonValueKind.Array && schema.TryGetProperty("items", out JsonElement items))
            return value.EnumerateArray().Select((v, i) => FindUnknown(items, v, $"{path}[{i}]")).FirstOrDefault(static p => p != null);

        // Without properties it is a free list of names and values, such as the parameters of a command.
        if (value.ValueKind != JsonValueKind.Object)
            return null;
        if (!schema.TryGetProperty("properties", out JsonElement known))
            return null;

        foreach (JsonProperty field in value.EnumerateObject())
        {
            if (!known.TryGetProperty(field.Name, out JsonElement fieldSchema))
                return $"There is no field '{field.Name}'{(path.Length > 0 ? $" in {path}" : "")}. " +
                       (known.EnumerateObject().Any() ? $"Allowed: {string.Join(", ", known.EnumerateObject().Select(static p => p.Name))}."
                           : "This tool takes none.");
            if (FindUnknown(fieldSchema, field.Value, path.Length > 0 ? $"{path}.{field.Name}" : field.Name) is { } problem)
                return problem;
        }

        return null;
    }
}
