using System.Globalization;

namespace Budgeting.Api.About;

/// <summary>
/// The Windows app allows only <c>127.0.0.1</c> as a host (docs/SPEC.md 4.34 "The server's environment"): <c>localhost</c>
/// may lead to <c>[::1]</c>, where this server does not listen and another account could. A request naming
/// <c>localhost:&lt;port&gt;</c> that reaches this server came through 127.0.0.1, so a GET or HEAD for it (a bookmark, or a
/// single sign-on return address from before) is sent on (307) to the same path and query on <c>127.0.0.1:&lt;port&gt;</c>.
/// It runs before host filtering (registered first among the start-up filters, so it is outermost); anything else naming
/// <c>localhost</c> goes on to host filtering and is refused. Registered only on the Windows app.
/// </summary>
public sealed class LocalhostRedirect : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use((context, nextMiddleware) =>
        {
            var request = context.Request;
            if (Target(request) is { } target)
            {
                context.Response.StatusCode = StatusCodes.Status307TemporaryRedirect;
                context.Response.Headers.Location = target;
                return Task.CompletedTask;
            }
            return nextMiddleware(context);
        });
        next(app);
    };

    /// <summary>Where a request is sent on to, or null when it goes on as it is.</summary>
    public static string? Target(HttpRequest request)
    {
        if (!(HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method))) return null;
        if (!string.Equals(request.Host.Host, "localhost", StringComparison.OrdinalIgnoreCase) || request.Host.Port is not { } port)
            return null;
        return "http://127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture)
            + request.PathBase.ToUriComponent() + request.Path.ToUriComponent() + request.QueryString.ToUriComponent();
    }
}
