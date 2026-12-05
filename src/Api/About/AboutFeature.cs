using System.Reflection;
using Budgeting.Api.Infrastructure;

namespace Budgeting.Api.About;

/// <summary>The running version, as the side panel shows it (docs/SPEC.md 4.16).</summary>
public sealed record VersionView(string Version);

/// <summary>
/// <c>GET /api/version</c>: the version of the running app, for signed-in people only (the group's default), so nobody
/// outside can tell which version an instance runs. It says the version and nothing else.
/// </summary>
public sealed class AboutFeature : IFeature
{
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
    }

    public void MapEndpoints(IEndpointRouteBuilder api) =>
        api.MapGet("/version", () => new VersionView(AppVersion.Current));
}

/// <summary>
/// The version the build was given: <c>X.Y.Z</c> for an image built from a release tag, <c>X.Y.(Z+1)-dev.n+sha</c> for one
/// built from any other commit (<c>0.0.0-dev+sha</c> before the first release), both worked out by
/// <c>.github/scripts/version.mjs</c>; and <c>0.0.0-dev</c> for a build given none (a local build).
/// It is the assembly's informational version (<c>-p:InformationalVersion</c> in the Dockerfile). The start-up line and the
/// version read both take it from here.
/// </summary>
public static class AppVersion
{
    public const string Unversioned = "0.0.0-dev";

    public static string Current { get; } = From(typeof(AppVersion).Assembly);

    /// <summary>An assembly's informational version, or <see cref="Unversioned"/> when it carries none or an empty one.</summary>
    public static string From(Assembly assembly) =>
        assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion is { Length: > 0 } v ? v : Unversioned;
}
