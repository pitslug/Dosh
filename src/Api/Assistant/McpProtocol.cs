using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Budgeting.Api.About;

namespace Budgeting.Api.Assistant;

/// <summary>
/// The Model Context Protocol over one POST and one JSON answer (docs/SPEC.md 4.40), for the specification of 2026-07-28 and the
/// two before it, with no state kept for either. Written by hand: the official library brings packages of a later .NET.
/// </summary>
internal sealed class McpProtocol(AssistantTools tools, AssistantKey key)
{
    public const string Modern = "2026-07-28";
    public static readonly IReadOnlyList<string> Older = ["2025-11-25", "2025-06-18"];
    public static readonly IReadOnlyList<string> Supported = [Modern, .. Older];

    public const string VersionHeader = "MCP-Protocol-Version";
    public const string MethodHeader = "Mcp-Method";
    public const string NameHeader = "Mcp-Name";

    private const string MetaVersion = "io.modelcontextprotocol/protocolVersion";
    private const string MetaCapabilities = "io.modelcontextprotocol/clientCapabilities";
    private const string MetaServer = "io.modelcontextprotocol/serverInfo";

    private const int MaxIdLength = 200;
    private const int ListFreshMs = 300_000;

    private const int NotJson = -32700, NotARequest = -32600, NoSuchMethod = -32601, BadParams = -32602, HeadersDiffer = -32020, VersionUnknown = -32022;

    /// <summary>The status and body to send; a null body is an answer with none (a notification).</summary>
    public sealed record Answer(int Status, JsonObject? Body);

    public async Task<Answer> AnswerAsync(ReadOnlyMemory<byte> body, IHeaderDictionary headers, CancellationToken ct)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(body);
        }
        catch (JsonException)
        {
            return Error(StatusCodes.Status400BadRequest, null, NotJson, "The request is not JSON.");
        }
        using (document)
            return AssistantJson.IsReadable(document.RootElement) ? await AnswerAsync(document.RootElement, headers, ct)
                : Error(StatusCodes.Status400BadRequest, null, NotJson, "The request holds text that cannot be read.");
    }

    private async Task<Answer> AnswerAsync(JsonElement request, IHeaderDictionary headers, CancellationToken ct)
    {
        Answer Malformed(string words) => Error(StatusCodes.Status400BadRequest, null, NotARequest, words);
        if (request.ValueKind != JsonValueKind.Object) return Malformed("Send one request at a time, as a JSON object.");
        if (Text(request, "jsonrpc") != "2.0" || Text(request, "method") is not { } method) return Malformed("This is not a JSON-RPC 2.0 request.");
        if (!request.TryGetProperty("id", out var idGiven)) return new Answer(StatusCodes.Status202Accepted, null); // a notification
        if (IdOf(idGiven) is not { } id) return Malformed("id must be a whole number or a short string.");
        JsonElement? parameters = null;
        if (request.TryGetProperty("params", out var given))
        {
            if (given.ValueKind != JsonValueKind.Object) return Error(StatusCodes.Status400BadRequest, id, BadParams, "params must be an object.");
            parameters = given;
        }

        // The era, from what the request says of itself: a version that is neither of the older two is judged by the newest rules.
        JsonElement? meta = parameters is { } p && p.TryGetProperty("_meta", out var m) && m.ValueKind == JsonValueKind.Object ? m : null;
        var inHeader = Header(headers, VersionHeader);
        var inMeta = meta is { } held ? Text(held, MetaVersion) : null;
        var modern = (inHeader is not null && !Older.Contains(inHeader)) || (inMeta is not null && !Older.Contains(inMeta));
        if (!modern) return await OlderAsync(id, method, parameters, ct);

        if (inHeader is not null && inMeta is not null && inHeader != inMeta) return Differ(id, VersionHeader);
        if ((inMeta ?? inHeader) is { } asked && asked != Modern)
            return Error(StatusCodes.Status400BadRequest, id, VersionUnknown, "Unsupported protocol version",
                new JsonObject { ["supported"] = Words(Supported), ["requested"] = asked });
        if (inMeta is null) return Error(StatusCodes.Status400BadRequest, id, BadParams, $"_meta must hold {MetaVersion}.");
        if (inHeader is null) return Differ(id, VersionHeader);
        if (Header(headers, MethodHeader) != method) return Differ(id, MethodHeader);
        if (method == "tools/call" && parameters is { } call && Decoded(Header(headers, NameHeader)) != Text(call, "name")) return Differ(id, NameHeader);
        if (!meta!.Value.TryGetProperty(MetaCapabilities, out var capabilities) || capabilities.ValueKind != JsonValueKind.Object)
            return Error(StatusCodes.Status400BadRequest, id, BadParams, $"_meta must hold {MetaCapabilities}.");

        switch (method)
        {
            case "server/discover":
                var found = new JsonObject
                {
                    ["supportedVersions"] = Words(Supported),
                    ["capabilities"] = Capabilities(),
                    ["instructions"] = AssistantTools.InstructionsFor(key),
                };
                return Result(id, Complete(Cacheable(found)));
            case "tools/list":
                return Result(id, Complete(Cacheable(List())));
            case "tools/call":
                var (result, refusal) = await CallAsync(id, parameters, ct);
                return refusal ?? Result(id, Complete(result!));
            default:
                return Error(StatusCodes.Status404NotFound, id, NoSuchMethod, "Method not found");
        }
    }

    private async Task<Answer> OlderAsync(JsonNode id, string method, JsonElement? parameters, CancellationToken ct)
    {
        switch (method)
        {
            case "initialize":
                var asked = parameters is { } p ? Text(p, "protocolVersion") : null;
                return Result(id, new JsonObject
                {
                    ["protocolVersion"] = asked is not null && Older.Contains(asked) ? asked : Older[0],
                    ["capabilities"] = Capabilities(),
                    ["serverInfo"] = ServerInfo(),
                    ["instructions"] = AssistantTools.InstructionsFor(key),
                });
            case "ping":
                return Result(id, new JsonObject());
            case "tools/list":
                return Result(id, List());
            case "tools/call":
                var (result, refusal) = await CallAsync(id, parameters, ct);
                return refusal ?? Result(id, result!);
            default:
                return Error(StatusCodes.Status200OK, id, NoSuchMethod, "Method not found");
        }
    }

    private JsonObject List() => new() { ["tools"] = new JsonArray(AssistantTools.List(key).ToArray<JsonNode?>()) };

    /// <summary>One tool call: the result, or the protocol's own refusal (no name, arguments that are not an object, no such tool).</summary>
    private async Task<(JsonObject? Result, Answer? Refusal)> CallAsync(JsonNode id, JsonElement? parameters, CancellationToken ct)
    {
        (JsonObject?, Answer?) Bad(string words) => (null, Error(StatusCodes.Status200OK, id, BadParams, words));
        if (parameters is not { } p || Text(p, "name") is not { } name) return Bad("name is required.");
        JsonElement? arguments = null;
        if (p.TryGetProperty("arguments", out var given) && given.ValueKind != JsonValueKind.Null)
        {
            if (given.ValueKind != JsonValueKind.Object) return Bad("arguments must be an object.");
            arguments = given;
        }
        if (await tools.CallAsync(key, name, arguments, ct) is not { } answer) return Bad("Unknown tool");
        var result = new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = answer.Text }) };
        if (answer.IsError) result["isError"] = true;
        return (result, null);
    }

    private static JsonObject Capabilities() => new() { ["tools"] = new JsonObject() };

    private JsonObject ServerInfo() => new() { ["name"] = tools.AppName, ["title"] = tools.AppName, ["version"] = AppVersion.Current };

    /// <summary>The fields every result of the newest version carries.</summary>
    private JsonObject Complete(JsonObject result)
    {
        result["resultType"] = "complete";
        result["_meta"] = new JsonObject { [MetaServer] = ServerInfo() };
        return result;
    }

    /// <summary>Private, because the tools depend on the key.</summary>
    private static JsonObject Cacheable(JsonObject result)
    {
        result["ttlMs"] = ListFreshMs;
        result["cacheScope"] = "private";
        return result;
    }

    private static Answer Result(JsonNode id, JsonObject result) =>
        new(StatusCodes.Status200OK, new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone(), ["result"] = result });

    private static Answer Differ(JsonNode id, string header) =>
        Error(StatusCodes.Status400BadRequest, id, HeadersDiffer, $"Header mismatch: {header} is missing or does not match the request.");

    private static Answer Error(int status, JsonNode? id, int code, string message, JsonObject? data = null)
    {
        var error = new JsonObject { ["code"] = code, ["message"] = message };
        if (data is not null) error["data"] = data;
        var body = new JsonObject { ["jsonrpc"] = "2.0" };
        if (id is not null) body["id"] = id.DeepClone();
        body["error"] = error;
        return new Answer(status, body);
    }

    private static JsonArray Words(IEnumerable<string> words) => new(words.Select(w => (JsonNode?)JsonValue.Create(w)).ToArray());

    private static JsonNode? IdOf(JsonElement id) => id.ValueKind switch
    {
        JsonValueKind.Number when id.TryGetInt64(out var number) => JsonValue.Create(number),
        JsonValueKind.String when AssistantJson.Text(id) is { Length: <= MaxIdLength } text => JsonValue.Create(text),
        _ => null,
    };

    private static string? Text(JsonElement of, string name) => of.TryGetProperty(name, out var value) ? AssistantJson.Text(value) : null;

    /// <summary>A header sent exactly once, otherwise null.</summary>
    private static string? Header(IHeaderDictionary headers, string name) => headers.TryGetValue(name, out var values) && values.Count == 1 ? values[0] : null;

    /// <summary>A header value as sent, or read back from the specification's <c>=?base64?...?=</c> form for a name a header cannot hold.</summary>
    private static string? Decoded(string? value)
    {
        const string start = "=?base64?", end = "?=";
        if (value is null || value.Length < start.Length + end.Length
            || !value.StartsWith(start, StringComparison.Ordinal) || !value.EndsWith(end, StringComparison.Ordinal)) return value;
        var bytes = new byte[value.Length];
        return Convert.TryFromBase64String(value[start.Length..^end.Length], bytes, out var length) ? Encoding.UTF8.GetString(bytes, 0, length) : null;
    }
}
