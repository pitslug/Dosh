using System.Text.Json.Nodes;
using Budgeting.Api.Auth;
using Budgeting.Api.BankFeed;
using Budgeting.Api.Infrastructure;
using Microsoft.Extensions.Options;

namespace Budgeting.Api.PhoneWeb;

/// <summary>
/// The phone version on the web (docs/SPEC.md 4.44): the Android app's code exported for the web into <c>wwwroot/phone/</c>,
/// served at <c>/phone/</c> so a phone opens the server's address and adds it to its home screen.
/// <para>
/// Its page answers <c>/phone</c> and every path under it that names no file, through <c>MapFallbackToFile(pattern, file)</c>,
/// the overload with no options of its own, so <c>WebClientFeature</c>'s caching applies to it as to the website's. A path
/// that names a file the export does not hold matches neither this fallback nor the website's (both are <c>nonfile</c>), so it
/// is a 404, never a page. With no phone page in the web root (the Windows app ships none) the fallback finds no file and
/// answers 404, never the website, and so does the manifest.
/// </para>
/// </summary>
public sealed class PhoneWebFeature : IFeature
{
    public const string PagePath = "/phone";
    public const string ManifestPath = "/phone/manifest.webmanifest";

    /// <summary>The phone page, relative to the web root.</summary>
    public const string PageFile = "phone/index.html";

    /// <summary>The phone app's colour, copied from <c>src/phone/app.json</c> (<c>backgroundColor</c>).</summary>
    public const string Colour = "#14262d";

    private static readonly string[] GetAndHead = [HttpMethods.Get, HttpMethods.Head];

    public void AddServices(IServiceCollection services, IConfiguration configuration) { }

    public void MapEndpoints(IEndpointRouteBuilder api) { }

    public void MapPublicEndpoints(IEndpointRouteBuilder root)
    {
        root.MapMethods(ManifestPath, GetAndHead, ManifestAsync).AllowAnonymous();
        root.MapFallbackToFile(PagePath, PageFile).AllowAnonymous();
        root.MapFallbackToFile(PagePath + "/{*path:nonfile}", PageFile).AllowAnonymous();
    }

    private static async Task ManifestAsync(HttpContext http, IWebHostEnvironment environment, IOptions<AuthSettings> settings)
    {
        if (!environment.WebRootFileProvider.GetFileInfo(PageFile).Exists)
        {
            http.Response.Headers.CacheControl = "no-store";
            await BankFeedPublicEndpoints.NotFoundAsync(http, "There is no phone version here.");
            return;
        }

        http.Response.Headers.CacheControl = "no-cache";
        http.Response.ContentType = "application/manifest+json";
        if (HttpMethods.IsHead(http.Request.Method)) return;
        await http.Response.WriteAsync(Manifest(settings.Value.AppName), http.RequestAborted);
    }

    /// <summary>The web app manifest: the server's app name (ground rule 6), the phone version as start and scope, its icons.</summary>
    public static string Manifest(string appName) => new JsonObject
    {
        ["name"] = appName,
        ["short_name"] = appName,
        ["start_url"] = PagePath + "/",
        ["scope"] = PagePath + "/",
        ["display"] = "standalone",
        ["background_color"] = Colour,
        ["theme_color"] = Colour,
        ["icons"] = new JsonArray(Icon(192), Icon(512)),
    }.ToJsonString();

    private static JsonObject Icon(int size) => new()
    {
        ["src"] = $"{PagePath}/icon-{size}.png",
        ["sizes"] = $"{size}x{size}",
        ["type"] = "image/png",
    };
}
