using System.Diagnostics;
using Budgeting.Api.Auth;
using Microsoft.AspNetCore.Mvc;

namespace Budgeting.Api.Logging;

/// <summary>
/// The request log (docs/SPEC.md 6.1). One line for each <c>/api</c> request (the health check aside) that is refused or
/// fails: method, path without its query string, status, the problem <c>code</c> if the body has one, duration, the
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
        var extensions = context.ProblemDetails.Extensions;
        if (!extensions.TryGetValue("traceId", out var trace) || trace is null)
            extensions["traceId"] = trace = TraceId(context.HttpContext);
        context.HttpContext.Items[TraceItem] = trace.ToString();
        if (extensions.TryGetValue("code", out var code) && code is not null) context.HttpContext.Items[CodeItem] = code.ToString();
    };

    public static IApplicationBuilder UseRequestLog(this IApplicationBuilder app) => app.UseMiddleware<Middleware>();

    /// <summary>The id the framework's problem-details writer puts in <c>traceId</c>.</summary>
    private static string TraceId(HttpContext http) => Activity.Current?.Id ?? http.TraceIdentifier;

    [LoggerMessage(Level = LogLevel.Debug, Message = "Request handled {Method} {Path} {Status} {Ms} {User}")]
    private static partial void Handled(ILogger logger, string method, string path, int status, long ms, Guid? user);

    [LoggerMessage(Message = "Request refused {Method} {Path} {Status} {Code} {Ms} {User} {Trace}")]
    private static partial void Refused(ILogger logger, LogLevel level, string method, string path, int status, string? code, long ms, Guid? user, string trace);

    [LoggerMessage(Level = LogLevel.Error, Message = "Request failed {Method} {Path} {Status} {Code} {Ms} {User} {Trace}")]
    private static partial void Failed(ILogger logger, Exception? exception, string method, string path, int status, string? code, long ms, Guid? user, string trace);

    private sealed class Middleware(RequestDelegate next, ILoggerFactory loggers, TimeProvider time)
    {
        private readonly ILogger _logger = loggers.CreateLogger(Category);

        public async Task InvokeAsync(HttpContext http)
        {
            var path = http.Request.PathBase.Add(http.Request.Path);
            if (!path.StartsWithSegments("/api") || path.StartsWithSegments("/api/health"))
            {
                await next(http);
                return;
            }

            var started = time.GetTimestamp();
            try
            {
                await next(http);
            }
            catch (Exception ex) when (!(ex is OperationCanceledException && http.RequestAborted.IsCancellationRequested))
            {
                if (http.Response.HasStarted)
                {
                    Failed(_logger, ex, http.Request.Method, path.Value ?? "", http.Response.StatusCode, null, Ms(started), AuthPrincipal.UserId(http.User), TraceId(http));
                    http.Abort();
                    return;
                }
                http.Response.Clear();
                http.Response.StatusCode = StatusCodes.Status500InternalServerError;
                await WriteServerErrorAsync(http);
                Failed(_logger, ex, http.Request.Method, path.Value ?? "", 500, null, Ms(started), AuthPrincipal.UserId(http.User), Trace(http));
                return;
            }

            var status = http.Response.StatusCode;
            if (status < 400)
            {
                Handled(_logger, http.Request.Method, path.Value ?? "", status, Ms(started), AuthPrincipal.UserId(http.User));
                return;
            }
            var code = http.Items[CodeItem] as string;
            var user = AuthPrincipal.UserId(http.User);
            if (status >= 500) Failed(_logger, null, http.Request.Method, path.Value ?? "", status, code, Ms(started), user, Trace(http));
            else
            {
                var level = status is StatusCodes.Status401Unauthorized or StatusCodes.Status404NotFound ? LogLevel.Information : LogLevel.Warning;
                Refused(_logger, level, http.Request.Method, path.Value ?? "", status, code, Ms(started), user, Trace(http));
            }
        }

        private long Ms(long started) => (long)time.GetElapsedTime(started).TotalMilliseconds;

        private static string Trace(HttpContext http) => http.Items[TraceItem] as string ?? TraceId(http);

        private static async Task WriteServerErrorAsync(HttpContext http)
        {
            var problem = new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "Server error",
                Detail = "The server could not complete this request. Nothing more is known here; the server's log has the details.",
            };
            var service = http.RequestServices.GetService<IProblemDetailsService>();
            if (service is not null && await service.TryWriteAsync(new ProblemDetailsContext { HttpContext = http, ProblemDetails = problem })) return;
            problem.Extensions["traceId"] = TraceId(http);
            http.Items[TraceItem] = TraceId(http);
            await http.Response.WriteAsJsonAsync(problem, options: null, contentType: "application/problem+json");
        }
    }
}
