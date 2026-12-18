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
    /// <summary>Whether there is a tray to ask: the tray gave this process its update event's name.</summary>
    bool Available { get; }

    /// <summary>
    /// Asks the tray to Restart to update and waits a short while for it to take the request. True only once the tray has
    /// taken it; false when it refused (it then takes nothing), could not be reached, or did not answer in time. Never throws.
    /// </summary>
    Task<bool> AskAsync(CancellationToken cancellationToken);
}

/// <summary>
/// The tray's two update events (docs/SPEC.md 4.35 and 4.36): <c>Local\Dosh-update-&lt;SID&gt;</c>, named in this process's
/// environment by the tray (<see cref="EventVariable"/>, read with <see cref="Environment.GetEnvironmentVariable(string)"/>,
/// never from configuration, which a settings file or switch could set), and <c>Local\Dosh-update-accepted-&lt;SID&gt;</c>,
/// which the tray sets when it takes the request. A name of any other shape (the tray's <c>InstallIds.UpdateEventName</c>)
/// is ignored: there is then no tray to ask. Each ask opens both afresh, drops an acceptance left from an earlier ask that
/// was not waited for, sets the first and waits up to <see cref="AcceptWait"/> for the second.
/// </summary>
public sealed partial class NamedEventUpdateSignal : IUpdateSignal
{
    /// <summary>The environment variable the tray names its update event in.</summary>
    public const string EventVariable = "UPDATE_INSTALL_EVENT";

    /// <summary>How long the server waits for the tray to take a request.</summary>
    public static readonly TimeSpan AcceptWait = TimeSpan.FromSeconds(2);

    private const string Prefix = "Local\\Dosh-update-";
    private const string AcceptedPrefix = "Local\\Dosh-update-accepted-";

    // Longer than any Windows account's SID; a name past it is not the tray's.
    private const int MaxNameLength = 200;

    private readonly string? name;
    private readonly TimeSpan wait;

    public NamedEventUpdateSignal(string? name, TimeSpan? acceptWait = null)
    {
        this.name = name is { Length: <= MaxNameLength } && TrayShape().IsMatch(name) ? name : null;
        wait = acceptWait ?? AcceptWait;
    }

    /// <summary>The real signal, by the name in this process's environment.</summary>
    public static NamedEventUpdateSignal FromEnvironment() => new(Environment.GetEnvironmentVariable(EventVariable));

    /// <summary>The update-accepted event's name for an update event's name of the tray's shape.</summary>
    public static string AcceptedNameFor(string updateEventName) => AcceptedPrefix + updateEventName[Prefix.Length..];

    // Local\Dosh-update- and a SID as Windows writes it (revision 1, then its numbers), as the tray's InstallIds makes it.
    [System.Text.RegularExpressions.GeneratedRegex("^Local\\\\Dosh-update-S-1(-[0-9]+)+\\z", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex TrayShape();

    public bool Available => name is not null;

    public async Task<bool> AskAsync(CancellationToken cancellationToken)
    {
        if (name is null || !OperatingSystem.IsWindows()) return false;
        EventWaitHandle? ask = null, accepted = null;
        try
        {
            if (!EventWaitHandle.TryOpenExisting(name, out ask)) return false;
            if (!EventWaitHandle.TryOpenExisting(AcceptedNameFor(name), out accepted)) return false;
            accepted.WaitOne(0);
            ask.Set();
            var taken = accepted;
            return await Task.Run(() => taken.WaitOne(wait), cancellationToken);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or ArgumentException
            or WaitHandleCannotBeOpenedException or ObjectDisposedException or PlatformNotSupportedException)
        {
            return false;
        }
        finally
        {
            ask?.Dispose();
            accepted?.Dispose();
        }
    }
}

/// <summary>
/// Install (docs/SPEC.md 4.36): <c>POST /api/update/install</c>, administrators only. On Windows, with an update the tray
/// has downloaded (<c>update.json</c>) newer than the running version, it asks the tray to Restart to update through
/// <see cref="IUpdateSignal"/> and answers 202 with no body only once the tray has taken the request; the page then watches
/// the server go and come back. Anything else is a 409 with a fixed code and words.
/// </summary>
public static class UpdateInstall
{
    public const string NotWindowsCode = "update_not_windows";
    public const string NotWindowsDetail = "Only the Windows app installs updates from here.";
    public const string NotReadyCode = "update_not_ready";
    public const string NotReadyDetail = "No update is ready to install.";
    public const string NoTrayCode = "update_no_tray";
    public const string NoTrayDetail = "The update could not be started. Choose Restart to update in the tray instead.";
    public const string NotTakenCode = "update_not_started";
    public const string NotTakenDetail = "The update could not be started. Try again in a moment, or choose Restart to update in the tray.";

    /// <summary>
    /// Whether the person reading may press Install now: the Windows app, a tray to ask, an update ready that is newer than
    /// the running version, and an administrator. The version read's <c>canInstall</c>.
    /// </summary>
    public static bool CanInstall(VersionView view, IUpdateSignal signal, bool isAdmin) =>
        view.InstallKind == "windows" && view.Latest is not null && signal.Available && isAdmin;

    public static void Map(IEndpointRouteBuilder api) =>
        api.MapPost("/update/install", (Delegate)InstallAsync).RequireAuthorization(AuthNames.AdminPolicy);

    private static async Task<IResult> InstallAsync(HttpContext context)
    {
        var services = context.RequestServices;
        var install = services.GetRequiredService<InstallSettings>();
        if (install.Kind != InstallKind.Windows) return Refused(NotWindowsCode, NotWindowsDetail);

        var running = services.GetRequiredService<RunningVersion>().Value;
        var dataDir = services.GetRequiredService<IOptions<AuthSettings>>().Value.DataDir;
        if (ReleaseVersions.Newer(running, UpdateFile.Read(dataDir)) is null) return Refused(NotReadyCode, NotReadyDetail);

        var signal = services.GetRequiredService<IUpdateSignal>();
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(UpdateInstall).FullName!);
        if (!signal.Available)
        {
            AppEvents.UpdateInstallNoTray(logger);
            return Refused(NoTrayCode, NoTrayDetail);
        }
        if (!await signal.AskAsync(context.RequestAborted))
        {
            AppEvents.UpdateInstallNotTaken(logger);
            return Refused(NotTakenCode, NotTakenDetail);
        }
        AppEvents.UpdateInstallAsked(logger, AuthPrincipal.UserId(context.User));
        return Results.Accepted();
    }

    private static IResult Refused(string code, string detail) =>
        Results.Problem(title: "The update cannot be installed", detail: detail, statusCode: StatusCodes.Status409Conflict,
            extensions: new Dictionary<string, object?> { ["code"] = code });
}
