using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;

namespace Budgeting.Api.Tests;

/// <summary>
/// Routes outside <c>/api</c> (docs/SPEC.md 4.17). Features map them only through
/// <c>IFeature.MapPublicEndpoints</c>; everything else outside <c>/api</c> is the web client, served by the SPA fallback.
/// Every route endpoint outside <c>/api</c> must be on <see cref="Allowed"/>, carry <see cref="IAllowAnonymous"/>, and leave
/// every web client route to the client. The two fallbacks are the only endpoints with the fallback order.
/// </summary>
public class PublicRoutesTests
{
    /// <summary>
    /// Route patterns allowed outside <c>/api</c>, as <see cref="RoutePattern.RawText"/>: the bank feed's public key set
    /// (docs/SPEC.md 4.17, <c>BankFeedFeature</c>), and the AI assistant's address with the 404 for any other well-known path
    /// (4.40, <c>AssistantFeature</c>), and the phone app's confirm page after single sign-on (4.41, <c>AuthFeature</c>).
    /// (<c>/signin-oidc</c> is answered by the OIDC handler inside the authentication middleware, not by an endpoint, so it
    /// never appears here.)
    /// </summary>
    private static readonly string[] Allowed = ["/.well-known/jwks.json", "/.well-known/{**rest}", "/mcp", "/app-sign-in"];

    /// <summary>Routes under <c>/api</c> mapped on the app itself rather than in the <c>/api</c> group: the health check.</summary>
    private static readonly string[] OutsideApiGroup = ["/api/health"];

    /// <summary>The fallbacks Program.cs maps: unknown <c>/api</c> paths, then the web client for everything else.</summary>
    private static readonly string[] Fallbacks = ["/api/{**rest}", "{*path:nonfile}"];

    /// <summary>
    /// The first path segment of every top-level route in <c>src/web/src/App.tsx</c> ("" is <c>/</c>). A root route whose
    /// first segment is one of these, or is a parameter, would take the page away from the web client.
    /// </summary>
    private static readonly string[] ClientRoots = ["", "login", "sign-in", "join", "budget", "accounts", "b", "settings"];

    private static IReadOnlyList<RouteEndpoint> RouteEndpoints()
    {
        using var host = new TestHost();
        return host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();
    }

    private static bool IsFallback(RouteEndpoint e) => e.Order == int.MaxValue;

    private static bool IsUnderApi(RoutePattern pattern) =>
        pattern.PathSegments.Count > 0
        && pattern.PathSegments[0].IsSimple
        && pattern.PathSegments[0].Parts[0] is RoutePatternLiteralPart { Content: var first }
        && string.Equals(first, "api", StringComparison.OrdinalIgnoreCase);

    private static IReadOnlyList<RouteEndpoint> OutsideApi(IEnumerable<RouteEndpoint> endpoints) =>
        endpoints.Where(e => !IsFallback(e) && !IsUnderApi(e.RoutePattern)).ToList();

    /// <summary>The client root a pattern would take, or null when it takes none.</summary>
    private static string? Shadows(RoutePattern pattern)
    {
        if (pattern.PathSegments.Count == 0) return "/";
        var first = pattern.PathSegments[0];
        if (!first.IsSimple || first.Parts[0] is not RoutePatternLiteralPart literal) return "every client route";
        return ClientRoots.FirstOrDefault(r => string.Equals(r, literal.Content, StringComparison.OrdinalIgnoreCase)) is { } root
            ? "/" + root
            : null;
    }

    [Fact]
    public void Routes_outside_api_are_exactly_the_allow_list()
    {
        var outside = OutsideApi(RouteEndpoints()).Select(e => e.RoutePattern.RawText ?? "").OrderBy(p => p, StringComparer.Ordinal);
        Assert.Equal(Allowed.OrderBy(p => p, StringComparer.Ordinal), outside);
    }

    [Fact]
    public void Every_route_outside_api_allows_anonymous_callers()
    {
        foreach (var endpoint in OutsideApi(RouteEndpoints()))
            Assert.True(endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null,
                $"{endpoint.RoutePattern.RawText} is outside /api and must call AllowAnonymous().");
    }

    [Fact]
    public void No_route_outside_api_takes_a_web_client_route()
    {
        foreach (var endpoint in OutsideApi(RouteEndpoints()))
            Assert.True(Shadows(endpoint.RoutePattern) is null,
                $"{endpoint.RoutePattern.RawText} takes the web client's {Shadows(endpoint.RoutePattern)}.");
    }

    [Fact]
    public void Every_route_under_api_carries_the_api_groups_authorisation()
    {
        // The /api group calls RequireAuthorization(), so its endpoints carry IAuthorizeData (anonymous ones add
        // IAllowAnonymous on top). A route mapped on the app itself under /api, through MapPublicEndpoints or anything
        // else, has none and would skip sign-in. The one exception is the container health check, mapped on the app in
        // Program.cs and anonymous on purpose.
        foreach (var endpoint in RouteEndpoints().Where(e => !IsFallback(e) && IsUnderApi(e.RoutePattern)))
        {
            if (OutsideApiGroup.Contains(endpoint.RoutePattern.RawText))
            {
                Assert.True(endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null, $"{endpoint.RoutePattern.RawText} must be anonymous.");
                continue;
            }
            Assert.True(endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Count > 0,
                $"{endpoint.RoutePattern.RawText} is under /api but not mapped in the /api group: it carries no authorisation.");
        }
    }

    [Fact]
    public void The_only_fallbacks_are_unknown_api_paths_and_the_web_client()
    {
        var fallbacks = RouteEndpoints().Where(IsFallback).Select(e => e.RoutePattern.RawText ?? "").OrderBy(p => p, StringComparer.Ordinal);
        Assert.Equal(Fallbacks.OrderBy(p => p, StringComparer.Ordinal), fallbacks);
    }

    [Fact]
    public void The_client_roots_listed_here_cover_every_top_level_route_in_the_web_client()
    {
        var web = Path.Combine(RepoRoot(), "src", "web", "src");
        var app = File.ReadAllText(Path.Combine(web, "App.tsx"));
        // Constants App.tsx names for its paths, resolved from the files that define them.
        var constants = new Dictionary<string, string>
        {
            ["SIGN_IN_PATH"] = ConstantIn(Path.Combine(web, "api", "http.ts"), "SIGN_IN_PATH"),
            ["JOIN_PATH"] = ConstantIn(Path.Combine(web, "settings", "logic.ts"), "JOIN_PATH"),
            ["SETTINGS_PATH"] = ConstantIn(Path.Combine(web, "settings", "logic.ts"), "SETTINGS_PATH"),
        };
        var paths = new List<string>();
        foreach (Match m in Regex.Matches(app, "path=(?:\"(?<lit>[^\"]*)\"|\\{(?<name>[A-Z_]+)\\})"))
        {
            if (m.Groups["lit"].Success) paths.Add(m.Groups["lit"].Value);
            else
            {
                Assert.True(constants.ContainsKey(m.Groups["name"].Value), $"App.tsx names a path constant this test does not know: {m.Groups["name"].Value}.");
                paths.Add(constants[m.Groups["name"].Value]);
            }
        }
        var roots = paths.Where(p => p.StartsWith('/')).Select(p => p.TrimStart('/').Split('/')[0]).Distinct().ToList();
        Assert.NotEmpty(roots);
        foreach (var root in roots)
            Assert.True(ClientRoots.Contains(root), $"The web client has a top-level route /{root} that ClientRoots leaves out.");
    }

    private static string ConstantIn(string file, string name)
    {
        var m = Regex.Match(File.ReadAllText(file), $"export const {name} = '(?<v>[^']*)'");
        Assert.True(m.Success, $"{name} not found in {file}.");
        return m.Groups["v"].Value;
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Budgeting.sln"))) dir = dir.Parent;
        Assert.True(dir is not null, "Could not find the repository root from " + AppContext.BaseDirectory);
        return dir!.FullName;
    }
}
