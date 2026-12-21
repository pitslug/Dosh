using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using JsonOptions = Microsoft.AspNetCore.Http.Json.JsonOptions;

namespace Budgeting.Api.Infrastructure;

/// <summary>
/// A PATCH body that remembers which fields were sent, so "set this to null" (for example moving a line
/// item back to the top level with <c>parentId: null</c>) can be told apart from "leave it alone".
/// </summary>
public sealed class PatchBody<T>(T value, IReadOnlySet<string> present)
{
    public T Value { get; } = value;

    /// <summary>True if the field was in the body, whatever its value. Uses the JSON (camelCase) name.</summary>
    public bool Has(string jsonName) => present.Contains(jsonName);

    /// <summary>The names of every field that was sent.</summary>
    public IReadOnlySet<string> Fields => present;
}

public static class PatchBody
{
    public static async Task<PatchBody<T>> ReadAsync<T>(HttpRequest request) where T : class
    {
        var options = request.HttpContext.RequestServices.GetRequiredService<IOptions<JsonOptions>>().Value.SerializerOptions;
        JsonObject? body;
        try
        {
            body = await JsonSerializer.DeserializeAsync<JsonObject>(request.Body, options);
        }
        catch (JsonException)
        {
            throw ApiProblem.BadInput("The request body must be a JSON object.");
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            throw ApiProblem.BadInput(Logging.RequestLog.UnreadableDetail);
        }
        if (body is null) throw ApiProblem.BadInput("The request body must be a JSON object.");

        T? value;
        HashSet<string> present;
        try
        {
            value = body.Deserialize<T>(options);
            present = new HashSet<string>(body.Select(p => p.Key), StringComparer.OrdinalIgnoreCase);
        }
        catch (JsonException e)
        {
            // The field's path only, never the reader's message, which can quote the value.
            throw ApiProblem.BadInput($"{Logging.RequestLog.UnreadableDetail} Field: {e.Path ?? "unknown"}.");
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            // A name sent twice (the object's lazy build throws ArgumentException), or a lone surrogate escape: the bind
            // refusal's words, never the exception's message.
            throw ApiProblem.BadInput(Logging.RequestLog.UnreadableDetail);
        }
        if (value is null) throw ApiProblem.BadInput("The request body must be a JSON object.");

        return new PatchBody<T>(value, present);
    }
}
