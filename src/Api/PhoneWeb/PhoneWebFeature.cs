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
/// Its page answers every path under <c>/phone/</c> that names no file, through <c>MapFallbackToFile(pattern, file)</c>,
/// the overload with no options of its own, so <c>WebClientFeature</c>'s caching applies to it as to the website's. A path
/// that names a file the export does not hold matches neither this fallback nor the website's (both are <c>nonfile</c>), so it
/// is a 404, never a page. With no phone page in the web root (the Windows app ships none) the fallback finds no file and
/// answers 404, never the website, and so does the manifest. <c>/phone</c> without its slash is sent on to <c>/phone/</c>
/// (302, GET and HEAD), so the page is only ever served inside the manifest's scope.
/// </para>
/// </summary>
public sealed class PhoneWebFeature : IFeature
{
    public const string PagePath = "/phone";

    /// <summary>The page's own address: where a home-screen icon opens it, and where its single sign-on comes back to.</summary>
    public const string Start = PagePath + "/";

    public const string ManifestPath = "/phone/manifest.webmanifest";

    /// <summary>The phone page, relative to the web root.</summary>
    public const string PageFile = "phone/index.html";

    /// <summary>The phone app's colour, copied from <c>src/phone/app.json</c> (<c>backgroundColor</c>).</summary>
    public const string Colour = "#14262d";

    private const string NoPhoneVersion = "There is no phone version here.";

    private static readonly string[] GetAndHead = [HttpMethods.Get, HttpMethods.Head];

    /// <summary>
    /// Whether this server holds a phone version: its page is in the web root (the Windows app ships none). Read on every
    /// call, by the routes here and by <c>GET /auth/config</c>'s <c>phoneVersion</c>.
    /// </summary>
    public static bool Holds(IWebHostEnvironment environment) => environment.WebRootFileProvider.GetFileInfo(PageFile).Exists;

    public void AddServices(IServiceCollection services, IConfiguration configuration) { }

    public void MapEndpoints(IEndpointRouteBuilder api) { }

    public void MapPublicEndpoints(IEndpointRouteBuilder root)
    {
        root.MapMethods(ManifestPath, GetAndHead, ManifestAsync).AllowAnonymous();
        // Routing ignores a trailing slash, so this endpoint takes /phone/ as well as /phone: the slashed form is the page,
        // served exactly as the fallback serves it; the bare form is sent on to it.
        var page = PageDelegate(root);
        // With no phone version it writes the route's own 404 (4.17), as the manifest does.
        root.MapMethods(PagePath, GetAndHead, (HttpContext http, IWebHostEnvironment environment) =>
        {
            if (http.Request.Path.Value?.EndsWith('/') != true)
            {
                http.Response.Redirect(http.Request.PathBase + PagePath + "/" + http.Request.QueryString, permanent: false);
                return Task.CompletedTask;
            }
            return Holds(environment) ? page(http) : BankFeedPublicEndpoints.NotFoundAsync(http, NoPhoneVersion);
        }).AllowAnonymous();
        root.MapFallbackToFile(PagePath + "/{*path:nonfile}", PageFile).AllowAnonymous();
    }

    /// <summary>
    /// The page as <c>MapFallbackToFile(pattern, file)</c> serves it: the path rewritten to the file, then the parameterless
    /// <c>UseStaticFiles()</c>, so <c>WebClientFeature</c>'s caching, the ETag and a missing file's 404 are the same.
    /// </summary>
    private static RequestDelegate PageDelegate(IEndpointRouteBuilder root)
    {
        var app = root.CreateApplicationBuilder();
        app.Use(next => context =>
        {
            context.Request.Path = "/" + PageFile;
            context.SetEndpoint(null);
            return next(context);
        });
        app.UseStaticFiles();
        return app.Build();
    }

    private static async Task ManifestAsync(HttpContext http, IWebHostEnvironment environment, IOptions<AuthSettings> settings)
    {
        if (!Holds(environment))
        {
            http.Response.Headers.CacheControl = "no-store";
            await BankFeedPublicEndpoints.NotFoundAsync(http, NoPhoneVersion);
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
        ["start_url"] = Start,
        ["scope"] = Start,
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
