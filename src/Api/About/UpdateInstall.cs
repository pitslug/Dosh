using Budgeting.Api.Auth;
using Budgeting.Api.Logging;
using Microsoft.Extensions.Options;

namespace Budgeting.Api.About;

/// <summary>
/// The Windows app's tray, as the server reaches it to ask for Restart to update (docs/SPEC.md 4.36). The real one is
/// <see cref="NamedEventUpdateSignal"/>; tests use a fake.
/// </summary>
public interface IUpdateSignal
{
    /// <summary>Whether there is a tray to ask: the tray gave this server its update event's name.</summary>
    bool Available { get; }

    /// <summary>Asks the tray to Restart to update. False when no tray could be reached. Never throws.</summary>
    bool TrySignal();
}

/// <summary>
/// The tray's update event (docs/SPEC.md 4.35 and 4.36), opened by the name the tray put in this server's environment
/// (<see cref="EventVariable"/>, from <c>ServerEnvironment.For</c>), never one the server works out. Each signal opens the
/// event afresh, so a tray started again after this server is still reached, and a tray that has gone is not.
/// </summary>
public sealed class NamedEventUpdateSignal(string? name) : IUpdateSignal
{
    /// <summary>The environment variable the tray names its update event in.</summary>
    public const string EventVariable = "UPDATE_INSTALL_EVENT";

    // The tray's names are Local\<package>-update-<SID>; anything far longer is not one of them.
    private const int MaxNameLength = 200;

    private readonly string? name = string.IsNullOrWhiteSpace(name) || name.Length > MaxNameLength ? null : name;

    public bool Available => name is not null;

    public bool TrySignal()
    {
        if (name is null || !OperatingSystem.IsWindows()) return false;
        try
        {
            if (!EventWaitHandle.TryOpenExisting(name, out var handle)) return false;
            using (handle) return handle.Set();
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or ArgumentException
            or WaitHandleCannotBeOpenedException or ObjectDisposedException or PlatformNotSupportedException)
        {
            return false;
        }
    }
}

/// <summary>
/// Install (docs/SPEC.md 4.36): <c>POST /api/update/install</c>, administrators only. On Windows, with an update the tray
/// has downloaded (<c>update.json</c>) newer than the running version, it asks the tray to Restart to update through
/// <see cref="IUpdateSignal"/> and answers 202 with no body; the page then watches the server go and come back. Anything
/// else is a 409 with a fixed code and words; nothing is asked of the tray then.
/// </summary>
public static class UpdateInstall
{
    public const string NotWindowsCode = "update_not_windows";
    public const string NotWindowsDetail = "Only the Windows app installs updates from here.";
    public const string NotReadyCode = "update_not_ready";
    public const string NotReadyDetail = "No update is ready to install.";
    public const string NoTrayCode = "update_no_tray";
    public const string NoTrayDetail = "The update could not be started. Choose Restart to update in the tray instead.";

    /// <summary>
    /// Whether the person reading may press Install now: the Windows app, a tray to ask, an update ready that is newer than
    /// the running version, and an administrator. The version read's <c>canInstall</c>.
    /// </summary>
    public static bool CanInstall(VersionView view, IUpdateSignal signal, bool isAdmin) =>
        view.InstallKind == "windows" && view.Latest is not null && signal.Available && isAdmin;

    public static void Map(IEndpointRouteBuilder api) =>
        api.MapPost("/update/install", (Delegate)InstallAsync).RequireAuthorization(AuthNames.AdminPolicy);

    private static Task<IResult> InstallAsync(HttpContext context)
    {
        var services = context.RequestServices;
        var install = services.GetRequiredService<InstallSettings>();
        if (install.Kind != InstallKind.Windows) return Task.FromResult(Refused(NotWindowsCode, NotWindowsDetail));

        var running = services.GetRequiredService<RunningVersion>().Value;
        var dataDir = services.GetRequiredService<IOptions<AuthSettings>>().Value.DataDir;
        if (ReleaseVersions.Newer(running, UpdateFile.Read(dataDir)) is null)
            return Task.FromResult(Refused(NotReadyCode, NotReadyDetail));

        var signal = services.GetRequiredService<IUpdateSignal>();
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(UpdateInstall).FullName!);
        if (!signal.Available || !signal.TrySignal())
        {
            AppEvents.UpdateInstallNoTray(logger);
            return Task.FromResult(Refused(NoTrayCode, NoTrayDetail));
        }
        AppEvents.UpdateInstallAsked(logger, AuthPrincipal.UserId(context.User));
        return Task.FromResult(Results.Accepted());
    }

    private static IResult Refused(string code, string detail) =>
        Results.Problem(title: "The update cannot be installed", detail: detail, statusCode: StatusCodes.Status409Conflict,
            extensions: new Dictionary<string, object?> { ["code"] = code });
}
