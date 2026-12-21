using Budgeting.Api.Infrastructure;
using Microsoft.Net.Http.Headers;

namespace Budgeting.Api.WebClient;

/// <summary>
/// The headers every answer carries (docs/SPEC.md 4.17): the page cannot be framed (<c>frame-ancestors 'none'</c> and
/// <c>X-Frame-Options: DENY</c>), it loads and posts nothing from or to another site (the web client's fonts, scripts and
/// styles are its own files; images may be <c>data:</c>), the browser never guesses a type, the address is never sent to
/// another site as a referrer, and nothing under <c>/api</c> is kept by a browser or a proxy (<c>no-store</c>). The web
/// client's fetches are to its own origin, so <c>default-src 'self'</c> covers <c>connect-src</c>; single sign-on leaves by a
/// redirect, never by a form, so <c>form-action 'self'</c> stands.
/// <para>
/// Added through an <see cref="IStartupFilter"/>, so it is the outermost middleware and Program.cs is unchanged, and set as the
/// response starts, so it covers every answer, a refusal written before any endpoint and a 500 included (the request log
/// clears headers before it writes one). Each header is set only when the answer has none of its own: the sign-in icon's
/// sandboxing policy, the phone app's confirm page's policy, and any endpoint's own caching keep winning.
/// </para>
/// </summary>
public sealed class SecurityHeadersFeature : IFeature
{
    public const string ContentSecurityPolicy =
        "default-src 'self'; img-src 'self' data:; style-src 'self' 'unsafe-inline'; frame-ancestors 'none'; base-uri 'self'; form-action 'self'";

    public void AddServices(IServiceCollection services, IConfiguration configuration) =>
        services.AddSingleton<IStartupFilter, Filter>();

    public void MapEndpoints(IEndpointRouteBuilder api) { }

    private sealed class Filter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                context.Response.OnStarting(Apply, context);
                return nextMiddleware(context);
            });
            next(app);
        };
    }

    // Registered first, so it runs after every OnStarting an endpoint registers (they run last-registered first).
    private static Task Apply(object state)
    {
        var context = (HttpContext)state;
        var headers = context.Response.Headers;
        if (!headers.ContainsKey(HeaderNames.ContentSecurityPolicy)) headers.ContentSecurityPolicy = ContentSecurityPolicy;
        if (!headers.ContainsKey(HeaderNames.XContentTypeOptions)) headers.XContentTypeOptions = "nosniff";
        if (!headers.ContainsKey("Referrer-Policy")) headers["Referrer-Policy"] = "same-origin";
        if (!headers.ContainsKey(HeaderNames.XFrameOptions)) headers.XFrameOptions = "DENY";
        if (context.Request.Path.StartsWithSegments("/api") && !headers.ContainsKey(HeaderNames.CacheControl)) headers.CacheControl = "no-store";
        return Task.CompletedTask;
    }
}
