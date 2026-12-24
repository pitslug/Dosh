using System.Security.Claims;
using System.Text.Json;
using Budgeting.Api.Auth;
using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
using Budgeting.Api.Logging;
using Budgeting.Api.Scheduled;
using Microsoft.Net.Http.Headers;

namespace Budgeting.Api.Assistant;

/// <summary>
/// <c>/mcp</c> over HTTP (docs/SPEC.md 4.40): who may ask, in a fixed order, before a byte of the body is read. The key alone
/// decides; a sign-in cookie sent with the request gives nothing. From the moment the key is accepted the request works in the
/// key's budget, read only.
/// </summary>
internal static class McpEndpoint
{
    public const string Path = "/mcp";
    public const int MaxBodyBytes = 64 * 1024;

    /// <summary>One sentence whatever was wrong with the key.</summary>
    public const string NoKeyWords = "This address needs a key that works, sent as Authorization: Bearer. Keys are made in Budget settings, AI assistant.";

    public static async Task HandleAsync(HttpContext http)
    {
        http.User = new ClaimsPrincipal(new ClaimsIdentity());
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers.XContentTypeOptions = "nosniff";

        if (!HttpMethods.IsPost(http.Request.Method))
        {
            http.Response.Headers.Allow = HttpMethods.Post;
            await RefuseAsync(http, StatusCodes.Status405MethodNotAllowed, "Not allowed", "Only POST is answered here.");
            return;
        }
        // Any Origin at all: the key is for an assistant, not a web page, and comparing it with Host would not stop DNS
        // rebinding, where both name the attacker's site.
        if (http.Request.Headers.ContainsKey(HeaderNames.Origin))
        {
            await RefuseAsync(http, StatusCodes.Status403Forbidden, "Forbidden", "This address does not answer web pages.");
            return;
        }

        var ct = http.RequestAborted;
        var services = http.RequestServices;
        var db = services.GetRequiredService<AppDbContext>();
        var key = KeyIn(http.Request) is { } text ? (await AssistantKeys.ByHashAsync(db, AssistantKeyText.Hash(text), ct))?.Key : null;
        if (key is null)
        {
            http.Response.Headers.WWWAuthenticate = "Bearer";
            await RefuseAsync(http, StatusCodes.Status401Unauthorized, "Not allowed", NoKeyWords);
            return;
        }
        services.GetRequiredService<CurrentBudget>().SetReadOnly(key.BudgetId);
        await LastUsed.WriteAssistantTodayAsync(services, key, services.GetRequiredService<TimeProvider>().Today());

        if (!MediaTypeHeaderValue.TryParse(http.Request.ContentType, out var type) || !type.MediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase))
        {
            await RefuseAsync(http, StatusCodes.Status415UnsupportedMediaType, "Not readable", "Send application/json.");
            return;
        }
        if (await BodyAsync(http.Request, ct) is not { } body)
        {
            await RefuseAsync(http, StatusCodes.Status413PayloadTooLarge, BodyLimits.TooLargeTitle, BodyLimits.TooLargeDetail, BodyLimits.TooLargeCode);
            return;
        }

        var answer = await new McpProtocol(services.GetRequiredService<AssistantTools>(), key).AnswerAsync(body, http.Request.Headers, ct);
        http.Response.StatusCode = answer.Status;
        if (answer.Body is null) return;
        http.Response.ContentType = "application/json";
        await http.Response.Body.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(answer.Body, AssistantJson.Options), ct);
    }

    /// <summary>The key sent, or null unless there is exactly one Authorization header holding a bearer token of a key's exact shape.</summary>
    private static string? KeyIn(HttpRequest request)
    {
        const string scheme = "Bearer ";
        var values = request.Headers.Authorization;
        if (values.Count != 1 || values[0] is not { } value || !value.StartsWith(scheme, StringComparison.OrdinalIgnoreCase)) return null;
        var text = value[scheme.Length..].Trim(' ');
        return AssistantKeyText.HasShape(text) ? text : null;
    }

    /// <summary>The body, or null when it is over the limit. At most the limit and one byte are ever read.</summary>
    private static async Task<byte[]?> BodyAsync(HttpRequest request, CancellationToken ct)
    {
        if (request.ContentLength > MaxBodyBytes) return null;
        var buffer = new byte[MaxBodyBytes + 1];
        var read = await request.Body.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, ct);
        return read > MaxBodyBytes ? null : buffer[..read];
    }

    private static Task RefuseAsync(HttpContext http, int status, string title, string detail, string? code = null)
    {
        http.Response.StatusCode = status;
        return RequestLog.WriteProblemAsync(http, status, title, detail, code);
    }
}
