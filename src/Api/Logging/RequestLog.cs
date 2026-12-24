using System.Diagnostics;
using Budgeting.Api.Auth;
using Budgeting.Api.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace Budgeting.Api.Logging;

/// <summary>
/// The request log (docs/SPEC.md 6.1). One line for each <c>/api</c> request (the health check aside) and each <c>/mcp</c> request that is refused or
/// fails: method, the matched route (<see cref="RouteText"/>: never the path as sent; a route value is written only when it
/// parses as its parameter's type, so no free text a client types in a path reaches the log), status, the problem <c>code</c> if the body has one, duration, the
/// signed-in user's id and the <c>traceId</c> the problem body carries, so a person can match the browser's error to the
/// line. 401 and 404 are information, other 4xx warnings, 5xx errors; a success is logged at debug only.
/// <para>
/// An exception nothing else handled is logged here once, as an error with its type and stack, and answered with a
/// problem-details 500 carrying the same trace id. It is not rethrown, so the server never logs it again (with its message).
/// </para>
/// </summary>
public static partial class RequestLog
{
    /// <summary>The logger category, so the area reads <c>Requests</c>.</summary>
    public const string Category = "Budgeting.Api.Requests";

    private const string CodeItem = "RequestLog.Code";
    private const string TraceItem = "RequestLog.Trace";

    /// <summary>
    /// For <c>AddProblemDetails</c>: every problem body written through the problem-details service (every
    /// <c>Results.Problem</c>, the status-code pages, the 500 below) passes here, so its code and trace id are noted for
    /// the request log without reading the body back.
    /// </summary>
    public static void NoteProblems(ProblemDetailsOptions options) => options.CustomizeProblemDetails = context =>
    {
        // A bare 400 is the framework refusing a value that will not bind (a number for a choice, the wrong type). Fixed
        // words, never the reader's own, which can quote the value.
        if (context.ProblemDetails.Status == StatusCodes.Status400BadRequest && context.ProblemDetails.Detail is null)
            context.ProblemDetails.Detail = UnreadableDetail;
        // A bare 413 is a body over its endpoint's limit, met while binding (docs/SPEC.md 4, "Request sizes").
        if (context.ProblemDetails.Status == StatusCodes.Status413PayloadTooLarge && context.ProblemDetails.Detail is null)
        {
            context.ProblemDetails.Title = BodyLimits.TooLargeTitle;
            context.ProblemDetails.Detail = BodyLimits.TooLargeDetail;
            context.ProblemDetails.Extensions["code"] = BodyLimits.TooLargeCode;
        }
        var extensions = context.ProblemDetails.Extensions;
        if (!extensions.TryGetValue("traceId", out var trace) || trace is null)
            extensions["traceId"] = trace = TraceId(context.HttpContext);
        context.HttpContext.Items[TraceItem] = trace.ToString();
        if (extensions.TryGetValue("code", out var code) && code is not null) context.HttpContext.Items[CodeItem] = code.ToString();
    };

    /// <summary>
    /// The words of every 400 for a request that will not bind: malformed or empty JSON, a missing required value, the wrong
    /// type, or a word that is not one of a field's choices. Fixed, never the reader's own words, which can quote the value.
    /// A PATCH body (<c>PatchBody.ReadAsync</c>) adds the field's path.
    /// </summary>
    public const string UnreadableDetail = "The request could not be read: something is missing, has the wrong type, or is not one of the choices its field takes.";

    public static IApplicationBuilder UseRequestLog(this IApplicationBuilder app) => app.UseMiddleware<Middleware>();

    /// <summary>The id the framework's problem-details writer puts in <c>traceId</c>.</summary>
    private static string TraceId(HttpContext http) => Activity.Current?.Id ?? http.TraceIdentifier;

    [LoggerMessage(Level = LogLevel.Debug, Message = "Request handled {Method} {Path} {Status} {Ms} {User}")]
    private static partial void Handled(ILogger logger, string method, string path, int status, long ms, Guid? user);

    [LoggerMessage(Message = "Request refused {Method} {Path} {Status} {Code} {Ms} {User} {Trace}")]
    private static partial void Refused(ILogger logger, LogLevel level, string method, string path, int status, string? code, long ms, Guid? user, string trace);

    [LoggerMessage(Level = LogLevel.Error, Message = "Request failed {Method} {Path} {Status} {Code} {Ms} {User} {Trace}")]
    private static partial void Failed(ILogger logger, Exception? exception, string method, string path, int status, string? code, long ms, Guid? user, string trace);

    internal sealed class Middleware(RequestDelegate next, ILoggerFactory loggers, TimeProvider time)
    {
        private readonly ILogger _logger = loggers.CreateLogger(Category);

        public async Task InvokeAsync(HttpContext http)
        {
            var fullPath = http.Request.PathBase.Add(http.Request.Path);
            if ((!fullPath.StartsWithSegments("/api") && !fullPath.StartsWithSegments(Assistant.McpEndpoint.Path)) || fullPath.StartsWithSegments("/api/health"))
            {
                await next(http);
                return;
            }

            var started = time.GetTimestamp();
            try
            {
                await next(http);
            }
            catch (BadHttpRequestException bad) when (!http.Response.HasStarted)
            {
                // A body or request the server could not read: the client's fault, answered with its own status. A bind
                // failure arrives here only in Development (elsewhere the framework answers a bare 400, worded above); a body
                // the server could not read (too large, or the client gone mid-body) arrives here in any environment, except on the YNAB
                // import, whose own handler catches it first and answers 500.
                http.Response.Clear();
                http.Response.StatusCode = bad.StatusCode;
                // Never the exception's message, which can quote what was sent. Any 400 gets the bind words, though not every
                // one is a bind failure (a client that drops mid-body gets them too, harmlessly); a body over its
                // endpoint's limit gets the 413's own words, and another status plainer ones.
                if (bad.StatusCode == StatusCodes.Status413PayloadTooLarge)
                    await WriteProblemAsync(http, bad.StatusCode, BodyLimits.TooLargeTitle, BodyLimits.TooLargeDetail, BodyLimits.TooLargeCode);
                else await WriteProblemAsync(http, bad.StatusCode, "Bad request",
                    bad.StatusCode == StatusCodes.Status400BadRequest ? UnreadableDetail : "The request could not be read.");
            }
            catch (Exception ex) when (!http.Response.HasStarted && Budget.BudgetService.IsDatabaseBusy(ex))
            {
                // A sqlite lock wait that ran out on a path that did not catch it: a clash, answered as one and logged as a
                // refusal below, never a 500 (docs/SPEC.md 4.33, "Several connections at once").
                var busy = Infrastructure.ApiProblem.DatabaseBusy();
                http.Response.Clear();
                http.Response.StatusCode = busy.Status;
                await WriteProblemAsync(http, busy.Status, busy.Title, busy.Message, busy.Code);
            }
            catch (Exception ex) when (!(ex is OperationCanceledException && http.RequestAborted.IsCancellationRequested))
            {
                var path = PathOf(http);
                if (http.Response.HasStarted)
                {
                    Failed(_logger, ex, http.Request.Method, path, http.Response.StatusCode, null, Ms(started), AuthPrincipal.UserId(http.User), TraceId(http));
                    http.Abort();
                    return;
                }
                http.Response.Clear();
                http.Response.StatusCode = StatusCodes.Status500InternalServerError;
                await WriteProblemAsync(http, StatusCodes.Status500InternalServerError, "Server error",
                    "The server could not complete this request. Nothing more is known here; the server's log has the details.");
                Failed(_logger, ex, http.Request.Method, path, 500, null, Ms(started), AuthPrincipal.UserId(http.User), Trace(http));
                return;
            }

            var status = http.Response.StatusCode;
            var routed = PathOf(http);
            if (status < 400)
            {
                Handled(_logger, http.Request.Method, routed, status, Ms(started), AuthPrincipal.UserId(http.User));
                return;
            }
            var code = http.Items[CodeItem] as string;
            var user = AuthPrincipal.UserId(http.User);
            if (status >= 500) Failed(_logger, null, http.Request.Method, routed, status, code, Ms(started), user, Trace(http));
            else
            {
                // 499: the caller had gone before an answer (Install, docs/SPEC.md 4.36); nothing was refused.
                var level = status is StatusCodes.Status401Unauthorized or StatusCodes.Status404NotFound or StatusCodes.Status499ClientClosedRequest
                    ? LogLevel.Information : LogLevel.Warning;
                Refused(_logger, level, http.Request.Method, routed, status, code, Ms(started), user, Trace(http));
            }
        }

        private static string PathOf(HttpContext http) => Cap(Masked(RouteText(http)));

        private long Ms(long started) => (long)time.GetElapsedTime(started).TotalMilliseconds;

        private static string Trace(HttpContext http) => http.Items[TraceItem] as string ?? TraceId(http);
    }

    /// <summary>
    /// Path markers whose next segment is a one-time secret, written as <see cref="MaskText"/>: the bank feed's consent
    /// handle (docs/SPEC.md 4.18), which openfeed's redirect carries in the path.
    /// </summary>
    public static readonly IReadOnlyList<string> MaskedSegments = ["/bank-feed/consent-return/"];

    public const string MaskText = "***";

    /// <summary>What a request line says for a path no route matched.</summary>
    public const string Unmatched = "(no route)";

    /// <summary>
    /// What a request line names as its path: the matched endpoint's route pattern, each parameter written as its value only
    /// when the value parses as the parameter's type (<see cref="ParsesAsItsType"/>) and as <c>{name}</c> otherwise;
    /// <see cref="Unmatched"/> when no route matched (the <c>/api</c> fallback included), so a mistyped path is never written
    /// as sent.
    /// </summary>
    public static string RouteText(HttpContext http)
    {
        if (http.GetEndpoint() is not RouteEndpoint { Order: < int.MaxValue } endpoint) return Unmatched;
        var text = new System.Text.StringBuilder();
        foreach (var segment in endpoint.RoutePattern.PathSegments)
        {
            text.Append('/');
            foreach (var part in segment.Parts)
            {
                switch (part)
                {
                    case Microsoft.AspNetCore.Routing.Patterns.RoutePatternLiteralPart literal:
                        text.Append(literal.Content);
                        break;
                    case Microsoft.AspNetCore.Routing.Patterns.RoutePatternSeparatorPart separator:
                        text.Append(separator.Content);
                        break;
                    case Microsoft.AspNetCore.Routing.Patterns.RoutePatternParameterPart parameter:
                        var value = http.Request.RouteValues.TryGetValue(parameter.Name, out var v) ? v as string : null;
                        text.Append(value is not null && ParsesAsItsType(parameter, value) ? value : "{" + parameter.Name + "}");
                        break;
                }
            }
        }
        return text.Length == 0 ? "/" : text.ToString();
    }

    /// <summary>What a route parameter holds, for the request log only.</summary>
    private enum ParameterType { Id, Month, Secret }

    /// <summary>
    /// The type of each <c>/api</c> route parameter that has no <c>:guid</c> constraint: the budget id (a Guid the access
    /// filter parses), a month (<c>yyyy-MM</c>), the undo step id (a Guid the undo service parses) and the bank feed's
    /// consent handle (never written; masked as well). A new unconstrained parameter joins this list
    /// (<c>RequestLogTests.Every_api_route_parameter_has_a_type_the_request_log_knows</c>).
    /// </summary>
    private static readonly IReadOnlyDictionary<string, ParameterType> ParameterTypes = new Dictionary<string, ParameterType>(StringComparer.Ordinal)
    {
        ["budgetId"] = ParameterType.Id,
        ["month"] = ParameterType.Month,
        ["id"] = ParameterType.Id,
        ["handle"] = ParameterType.Secret,
    };

    private static ParameterType? TypeOf(Microsoft.AspNetCore.Routing.Patterns.RoutePatternParameterPart parameter) =>
        parameter.ParameterPolicies.Any(p => string.Equals(p.Content, "guid", StringComparison.OrdinalIgnoreCase)) ? ParameterType.Id
        : ParameterTypes.TryGetValue(parameter.Name, out var type) ? type : null;

    /// <summary>True when the request log knows what <paramref name="parameter"/> holds.</summary>
    public static bool KnowsTypeOf(Microsoft.AspNetCore.Routing.Patterns.RoutePatternParameterPart parameter) => TypeOf(parameter) is not null;

    /// <summary>A Guid in its plain form for an id, <c>yyyy-MM</c> for a month; a secret or a parameter of no known type never.</summary>
    private static bool ParsesAsItsType(Microsoft.AspNetCore.Routing.Patterns.RoutePatternParameterPart parameter, string value) => TypeOf(parameter) switch
    {
        ParameterType.Id => Guid.TryParseExact(value, "D", out _),
        ParameterType.Month => Budgeting.Engine.YearMonth.TryParse(value, out _),
        _ => false,
    };

    /// <summary>The path with the segment after each of <see cref="MaskedSegments"/> written as <see cref="MaskText"/>.</summary>
    public static string Masked(string path)
    {
        foreach (var marker in MaskedSegments)
        {
            var at = path.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (at < 0) continue;
            var start = at + marker.Length;
            var end = path.IndexOf('/', start);
            path = path[..start] + MaskText + (end < 0 ? "" : path[end..]);
        }
        return path;
    }

    /// <summary>A path longer than <see cref="MaxPath"/> characters, cut there and marked with an ellipsis.</summary>
    private static string Cap(string path) => path.Length > MaxPath ? path[..MaxPath] + "…" : path;

    /// <summary>The longest path a log line carries.</summary>
    public const int MaxPath = 200;

    /// <summary>
    /// Writes a problem body through the problem-details service, so it carries the request's <c>traceId</c> and the
    /// request log notes it; falls back to plain JSON with the same fields if the client accepts no JSON.
    /// The caller sets the status code first. A <paramref name="code"/> goes in the body as <c>code</c>.
    /// </summary>
    public static async Task WriteProblemAsync(HttpContext http, int status, string title, string detail, string? code = null)
    {
        var problem = new ProblemDetails { Status = status, Title = title, Detail = detail };
        if (code is not null) problem.Extensions["code"] = code;
        var service = http.RequestServices.GetService<IProblemDetailsService>();
        if (service is not null && await service.TryWriteAsync(new ProblemDetailsContext { HttpContext = http, ProblemDetails = problem })) return;
        problem.Extensions["traceId"] = TraceId(http);
        http.Items[TraceItem] = TraceId(http);
        if (code is not null) http.Items[CodeItem] = code;
        await http.Response.WriteAsJsonAsync(problem, options: null, contentType: "application/problem+json");
    }
}
