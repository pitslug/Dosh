using System.Reflection;
using Budgeting.Api.Auth;
using Budgeting.Api.Infrastructure;
using Budgeting.Api.Logging;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Budgeting.Api.About;

/// <summary>
/// The version read (docs/SPEC.md 4.16 and 4.36): the running version; <c>latest</c>, a newer release or test version when
/// there is one above it (otherwise null); <c>releaseUrl</c>, where that release is described (null for a test version);
/// <c>installKind</c>, <c>server</c> or <c>windows</c>; <c>canInstall</c>, whether the person reading may press Install
/// now (<see cref="UpdateInstall.CanInstall"/>); <c>canCheck</c>, whether they may press Check for updates
/// (<see cref="UpdateCheckNow.CanCheck"/>); <c>lastCheck</c>, the last check's end and outcome, for an administrator only; and
/// <c>oldestApp</c>, the oldest phone app this server works with (<see cref="AppVersion.OldestPhoneApp"/>).
/// </summary>
public sealed record VersionView(string Version, string? Latest, string? ReleaseUrl, string InstallKind, bool CanInstall = false,
    bool CanCheck = false, LastCheckView? LastCheck = null, string OldestApp = AppVersion.OldestPhoneApp);

/// <summary>
/// <c>GET /api/version</c>: the version of the running app and whether a newer release exists, for signed-in people only
/// (the group's default), so nobody outside can tell which version an instance runs. On a server the newer release is what
/// the release check (<see cref="UpdateCheck"/>) holds; on Windows it is what the tray wrote to <c>update.json</c>
/// (<see cref="UpdateFile"/>), read on each request.
/// </summary>
public sealed class AboutFeature : IFeature
{
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton(sp => InstallSettings.Read(sp.GetRequiredService<IConfiguration>(),
            sp.GetRequiredService<ILoggerFactory>().CreateLogger(StartupSummary.Category)));
        services.AddHostedService<InstallStartup>();
        // The Windows app's health proof, echoed by /api/health (docs/SPEC.md 4.34).
        services.AddSingleton(sp => HealthProof.From(sp.GetRequiredService<IConfiguration>(), sp.GetRequiredService<InstallSettings>()));
        services.AddSingleton<RunningVersion>();
        services.AddSingleton<LatestRelease>();
        services.AddSingleton<GitHubHttpHandlerFactory>();
        // The tray's update event, by the name the tray gave this server (docs/SPEC.md 4.36); none on a server.
        services.AddSingleton<UpdateAskGate>();
        services.AddSingleton<UpdateCheckState>();
        // The tray's update check event, likewise (docs/SPEC.md 4.36).
        services.AddSingleton<IUpdateCheckSignal>(_ => NamedEventCheckSignal.FromEnvironment());
        services.AddSingleton<IUpdateSignal>(sp =>
            NamedEventUpdateSignal.FromEnvironment(sp.GetRequiredService<IOptions<AuthSettings>>().Value.DataDir));
        services.TryAddSingleton(TimeProvider.System);

        // The Windows app sends localhost on to 127.0.0.1 before host filtering (docs/SPEC.md 4.34): first, so outermost.
        if (InstallSettings.Parse(configuration, out _) is { Kind: InstallKind.Windows })
            services.Insert(0, ServiceDescriptor.Transient<IStartupFilter, LocalhostRedirect>());

        // Only a server with the check on asks GitHub. A bad value registers nothing here; InstallStartup then stops start-up.
        if (InstallSettings.Parse(configuration, out _) is { ChecksForUpdates: true })
            services.AddHostedService<UpdateCheck>();
    }

    public void MapEndpoints(IEndpointRouteBuilder api)
    {
        api.MapGet("/version", async (HttpContext context, RunningVersion running, InstallSettings install, LatestRelease latest,
            IOptions<AuthSettings> auth, IUpdateSignal signal, IUpdateCheckSignal checkSignal, UpdateCheckState checks,
            IAuthorizationService authorization) =>
        {
            var view = Read(running.Value, install, latest, auth.Value.DataDir);
            var isAdmin = (await authorization.AuthorizeAsync(context.User, AuthNames.AdminPolicy)).Succeeded;
            return view with
            {
                CanInstall = UpdateInstall.CanInstall(view, signal, isAdmin),
                CanCheck = UpdateCheckNow.CanCheck(install, checkSignal, isAdmin),
                LastCheck = UpdateCheckNow.LastCheck(view, install, checks, auth.Value.DataDir, isAdmin),
            };
        });
        UpdateInstall.Map(api);
        UpdateCheckNow.Map(api);
    }

    /// <summary>The version read for this install.</summary>
    public static VersionView Read(string running, InstallSettings install, LatestRelease latest, string dataDir)
    {
        if (install.Kind == InstallKind.Windows)
        {
            var downloaded = ReleaseVersions.Newer(running, UpdateFile.Read(dataDir));
            var page = downloaded is not null && ReleaseVersions.IsRelease(downloaded)
                ? "https://github.com/" + install.Repository + "/releases/tag/v" + downloaded
                : null;
            return new VersionView(running, downloaded, page, install.KindWord);
        }

        var held = latest.Current;
        var newer = ReleaseVersions.Newer(running, held?.Version);
        return new VersionView(running, newer, newer is null ? null : held?.Url, install.KindWord);
    }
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

    /// <summary>
    /// The oldest release of the phone app this server still works with (docs/SPEC.md 4.41): an older one asks to be updated.
    /// Raising it is the owner's decision, because it stops apps people have on their phones. Taking a line out of
    /// <c>src/phone/contract.json</c>, or changing one, needs it raised above the last release (<c>.github/scripts/phone-contract.mjs</c>).
    /// </summary>
    public const string OldestPhoneApp = "1.2.0";

    public static string Current { get; } = From(typeof(AppVersion).Assembly);

    /// <summary>An assembly's informational version, or <see cref="Unversioned"/> when it carries none or an empty one.</summary>
    public static string From(Assembly assembly) =>
        assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion is { Length: > 0 } v ? v : Unversioned;
}
