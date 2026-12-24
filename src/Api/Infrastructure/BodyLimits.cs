using System.Text.Json;
using Budgeting.Api.Auth;
using Budgeting.Api.Logging;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using BadHttpRequestException = Microsoft.AspNetCore.Http.BadHttpRequestException;

namespace Budgeting.Api.Infrastructure;

/// <summary>The largest body one endpoint reads. Routing hands it to the server as the endpoint is matched, before sign-in is judged or anything is bound.</summary>
public sealed record BodyLimit(long? MaxRequestBodySize) : IRequestSizeLimitMetadata;

/// <summary>
/// How large a request may be (docs/SPEC.md 4, "Request sizes"). The server refuses a longer body as it is read (or, when the
/// request says how long it is, before a byte of it), so nobody can fill the memory with bodies the app would only refuse
/// afterwards. Everything has <see cref="Default"/>; an endpoint that answers before sign-in has <see cref="Anonymous"/>; and only
/// the endpoints <c>BodyLimitTests</c> lists have more. A raised limit is only ever reached by someone signed in who may use the
/// budget: authorisation runs before anything is read, and an endpoint with one reads its body by hand after the budget filter
/// (a bound body would be read before it).
/// </summary>
public static class BodyLimits
{
    /// <summary>
    /// 1 MiB. The largest ordinary requests the app's own caps allow all fit: a split of 200 lines whose memos are 1,000
    /// characters of 3 bytes each, 624 KB; 5,000 ids (bulk, Checked), 39 bytes each, 195 KB; an order write sends each id
    /// twice, so it holds 13,000 accounts or categories. The YNAB import's body holds itself to 16 KB, and the sign-in icon to 64 KB.
    /// </summary>
    public const long Default = 1024 * 1024;

    /// <summary>
    /// 16 KiB, for whatever answers before sign-in. The largest is accepting an invite: a token of 200 characters, a username of 64, a
    /// name of 100 and a password of 1,024, which is 8.4 KB with every character sent as a six-byte escape.
    /// </summary>
    public const long Anonymous = 16 * 1024;

    /// <summary>
    /// 8 MiB for one ingest batch: 20,000 rows (its cap) at 419 bytes each. A row's own JSON is about 85 bytes, which leaves some
    /// 330 for its import id, payee and memo; a bank's row uses about a third of that. Rows with every field at its longest would
    /// be 92 MB, more than the server ever took; a feeder whose rows are that long sends fewer at a time.
    /// </summary>
    public const long IngestBatch = 8 * 1024 * 1024;

    /// <summary>The code of a 413 for a body over its endpoint's limit.</summary>
    public const string TooLargeCode = "request_too_large";

    public const string TooLargeTitle = "Too large";

    public const string TooLargeDetail = "This request is too large. Send less at a time.";

    public static TBuilder WithBodyLimit<TBuilder>(this TBuilder builder, long bytes) where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(new BodyLimit(bytes));

    /// <summary>
    /// A required JSON body read by hand, so a raised limit's body is read only after the budget filter. It refuses what binding
    /// refuses, in the same words; a body over the limit is the server's own 413.
    /// </summary>
    public static async Task<T> ReadJsonAsync<T>(HttpRequest request) where T : class
    {
        if (!request.HasJsonContentType())
            throw new BadHttpRequestException("Not JSON.", StatusCodes.Status415UnsupportedMediaType); // the message is never shown
        try
        {
            return await request.ReadFromJsonAsync<T>(request.HttpContext.RequestAborted) ?? throw ApiProblem.BadInput(RequestLog.UnreadableDetail);
        }
        catch (JsonException)
        {
            throw ApiProblem.BadInput(RequestLog.UnreadableDetail);
        }
    }
}

/// <summary>Sets <see cref="BodyLimits.Default"/> for the whole server, and the smaller limit for the single sign-on callback.</summary>
public sealed class BodyLimitsFeature : IFeature
{
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<KestrelServerOptions>(o => o.Limits.MaxRequestBodySize = BodyLimits.Default);
        services.AddSingleton<IStartupFilter, CallbackFilter>();
    }

    public void MapEndpoints(IEndpointRouteBuilder api) { }

    /// <summary>
    /// The callback is answered inside the authentication middleware, not by an endpoint, so it has no metadata to carry a limit;
    /// and the handler reads a form posted to it before it looks at anything else.
    /// </summary>
    private sealed class CallbackFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                if (context.Request.Path == AuthNames.OidcCallbackPath
                    && context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
                    size.MaxRequestBodySize = BodyLimits.Anonymous;
                return nextMiddleware(context);
            });
            next(app);
        };
    }
}
