using Budgeting.Api.Infrastructure;
using Microsoft.AspNetCore.ResponseCompression;

namespace Budgeting.Api.WebClient;

/// <summary>
/// Compresses the large answers (docs/SPEC.md 7): a budget's reads, a register of ten thousand rows among them, and the web
/// client's hashed files, which a phone on mobile data would otherwise wait for. The framework's own middleware does it, at
/// its fastest level, for a client that asks, and leaves alone what is already compressed (images, the website's fonts).
/// <para>
/// What may be compressed is named here and everything else is not, over HTTPS above all: the length of a compressed answer
/// can give away a secret in it to someone who can put text of their own beside it. No budget read holds one. Sign-in,
/// people, invites, settings, <c>/mcp</c> and every write (one of them answers with an AI assistant's new key) stay as they
/// are, and a new route does too until it is named.
/// </para>
/// Added through an <see cref="IStartupFilter"/>, as the security headers are, so it is outside everything that writes a body.
/// </summary>
public sealed class CompressionFeature : IFeature
{
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddResponseCompression(o =>
        {
            // On HTTPS the middleware does nothing unless told to; MayCompress is what makes that safe.
            o.EnableForHttps = true;
            // The phone version's fonts are plain TrueType, which the framework leaves out.
            o.MimeTypes = [.. ResponseCompressionDefaults.MimeTypes, "application/x-font-ttf"];
        });
        services.AddSingleton<IStartupFilter, Filter>();
    }

    public void MapEndpoints(IEndpointRouteBuilder api) { }

    /// <summary>The whole list of what may be sent compressed.</summary>
    internal static bool MayCompress(HttpRequest request)
    {
        if (!HttpMethods.IsGet(request.Method)) return false;
        var path = request.Path;
        return path.StartsWithSegments("/api/budgets") || WebClientFeature.IsHashed(path);
    }

    private sealed class Filter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.UseWhen(context => MayCompress(context.Request), branch => branch.UseResponseCompression());
            next(app);
        };
    }
}
