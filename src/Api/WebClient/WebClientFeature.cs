using Budgeting.Api.Infrastructure;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Net.Http.Headers;

namespace Budgeting.Api.WebClient;

/// <summary>
/// How the browser keeps the web client's files (docs/SPEC.md 7, owner 18 December 2026). The page, and any file
/// without a build hash in its name, is checked with the server on every load (<c>no-cache</c>, answered from its ETag),
/// so a page loaded after an update, a Docker pull or a Windows Restart to update, gets the new client. Vite writes
/// every other file under <c>/assets/</c> with a hash of its content in its name, so those never change and are kept for
/// a year; the phone version's export (docs/SPEC.md 4.44) does the same under <c>/phone/_expo/</c> and
/// <c>/phone/assets/</c>, and everything else under <c>/phone/</c> is checked like the page. With no header at all, a
/// browser guesses a lifetime from the file's age, often an hour or more, which is what showed the old Bank feed settings
/// after an update. Two limits: a browser still holding a page from before this
/// header uses it until its guessed lifetime runs out (one Ctrl+F5 after the first update onto this), and a tab left
/// open across an update runs what it loaded until it reloads. Static files are served only through the parameterless
/// <c>UseStaticFiles()</c> and <c>MapFallbackToFile(string)</c>, which read these options; an overload taking its own
/// options would bypass them.
/// </summary>
public sealed class WebClientFeature : IFeature
{
    /// <summary>The header for the page and every file whose name does not change with its content.</summary>
    public const string Revalidate = "no-cache";

    /// <summary>The header for the hashed build files (Vite's, and Expo's for the phone version).</summary>
    public const string KeepForever = "public, max-age=31536000, immutable";

    public void AddServices(IServiceCollection services, IConfiguration configuration) =>
        // Both UseStaticFiles() and the client fallback (MapFallbackToFile) read these options, so Program.cs is unchanged.
        services.Configure<StaticFileOptions>(o => o.OnPrepareResponse = Apply);

    public void MapEndpoints(IEndpointRouteBuilder api) { }

    /// <summary>The folders whose files are named by their content: the website's, and the phone version's (4.44).</summary>
    private static readonly string[] HashedFolders = ["/assets", "/phone/_expo", "/phone/assets"];

    /// <summary>Whether the path is in a folder whose files are named by their content.</summary>
    internal static bool IsHashed(PathString path) =>
        HashedFolders.Any(folder => path.StartsWithSegments(folder, StringComparison.OrdinalIgnoreCase));

    private static void Apply(StaticFileResponseContext context)
    {
        // The fallback rewrites the request's path to the page before this runs, so a client route gets the page's header.
        var path = context.Context.Request.Path;
        context.Context.Response.Headers[HeaderNames.CacheControl] = IsHashed(path) ? KeepForever : Revalidate;
    }
}
