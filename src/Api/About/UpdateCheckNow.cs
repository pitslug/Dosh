using System.Text.Json;
using System.Text.RegularExpressions;
using Budgeting.Api.Auth;
using Budgeting.Api.Logging;
using Microsoft.Extensions.Options;

namespace Budgeting.Api.About;

/// <summary>
/// The last check for updates, as the version read gives it to an administrator (docs/SPEC.md 4.36): when it ended (or, for
/// <c>downloading</c>, when it was last said), to the millisecond, and <c>upToDate</c>, <c>found</c> or <c>failed</c>; on
/// Windows also <c>downloading</c> or <c>downloadFailed</c>, which a server never gives.
/// </summary>
public sealed record LastCheckView(DateTimeOffset At, string Outcome)
{
    public const string UpToDate = "upToDate";
    public const string Found = "found";
    public const string Failed = "failed";
    /// <summary>On Windows only (the tray's): a newer version was found and is being downloaded.</summary>
    public const string Downloading = "downloading";
    /// <summary>On Windows only (the tray's): a newer version was found but its download failed.</summary>
    public const string DownloadFailed = "downloadFailed";

    /// <summary>Whether a word is one of the five outcomes.</summary>
    public static bool IsOutcome(string? word) => word is UpToDate or Found or Failed or Downloading or DownloadFailed;
}

/// <summary>
/// Check for updates (docs/SPEC.md 4.36): when the last check was asked for or began, held in memory only, so a press is
/// asked of GitHub or the tray at most once a minute (<see cref="MinimumGap"/>, judged on the wall clock, so a clock set back
/// never holds a check off); and, on a server, when the release check (<see cref="UpdateCheck"/>) last ended and whether it
/// read an answer. A singleton, thread-safe. Every moment it gives is UTC, cut to the millisecond (<see cref="Moment"/>), and
/// on a server later than every moment it gave before (<see cref="Stamp"/>), so a check always ends after the press it serves
/// and a press is after every check before it, whatever the clock does. On Windows the tray writes the end with the wall
/// clock, so a press's moment there is the wall clock's too.
/// </summary>
public sealed class UpdateCheckState(TimeProvider time)
{
    /// <summary>A press within this long of the last check's start asks for nothing more and answers that check's moment.</summary>
    public static readonly TimeSpan MinimumGap = TimeSpan.FromMinutes(1);

    private readonly object _gate = new();
    private TaskCompletionSource _wake = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _pending;
    private DateTimeOffset? _began;
    private DateTimeOffset _beganWall;
    private DateTimeOffset _lastStamp = DateTimeOffset.MinValue;
    private (DateTimeOffset At, bool Succeeded)? _last;

    /// <summary>A moment as given out: UTC, cut to the millisecond.</summary>
    public static DateTimeOffset Moment(DateTimeOffset at)
    {
        var utc = at.ToUniversalTime();
        return new DateTimeOffset(utc.Ticks - utc.Ticks % TimeSpan.TicksPerMillisecond, TimeSpan.Zero);
    }

    /// <summary>Now, cut to the millisecond, or a millisecond after the last moment given when that is not before it. Under the lock.</summary>
    private DateTimeOffset Stamp(DateTimeOffset wall)
    {
        var now = Moment(wall);
        if (now <= _lastStamp) now = _lastStamp.AddMilliseconds(1);
        return _lastStamp = now;
    }

    private bool WithinGap(DateTimeOffset wall) => _began is not null && wall >= _beganWall && wall - _beganWall < MinimumGap;

    /// <summary>
    /// A press: within <see cref="MinimumGap"/> of the last check's start (and not before it on the wall clock), that start and
    /// not started; otherwise a new moment, started, and on a server the release check is woken. <paramref name="endedHere"/>:
    /// the check's end is written by this server (a server), so the moment goes forward from every earlier one; otherwise
    /// (Windows, the tray writes the end) it is the wall clock's.
    /// </summary>
    public (DateTimeOffset Since, bool Started) Ask(bool endedHere = true)
    {
        var wall = time.GetUtcNow();
        lock (_gate)
        {
            if (WithinGap(wall)) return (_began!.Value, false);
            // On a server the end is written here too, so both go forward together; on Windows the tray writes the end with
            // the wall clock, so since is the wall clock's as well: one clock line for what the page compares.
            var since = endedHere ? Stamp(wall) : Moment(wall);
            _began = since;
            _beganWall = wall;
            _pending = true;
            _wake.TrySetResult();
            return (since, true);
        }
    }

    /// <summary>A press whose ask did not reach the tray: forgotten, so the next press asks again at once.</summary>
    public void Withdraw(DateTimeOffset since)
    {
        lock (_gate)
        {
            if (_began != since) return;
            _began = null;
            _pending = false;
        }
    }

    /// <summary>When the release check last ended and whether it read an answer; null before any check has ended.</summary>
    public (DateTimeOffset At, bool Succeeded)? Last
    {
        get { lock (_gate) return _last; }
    }

    /// <summary>Whether a press has asked for a check the release check has not yet started.</summary>
    internal bool AskPending
    {
        get { lock (_gate) return _pending; }
    }

    /// <summary>Completes once a press asks for a check; a new one is handed out after <see cref="Starting"/> takes the ask.</summary>
    internal Task Asked
    {
        get { lock (_gate) return _wake.Task; }
    }

    /// <summary>
    /// The release check is woken (by its timer, a press, or both): takes any press waiting, which that one check serves, and
    /// says whether to run. A press always runs (its start is already marked); the timer alone runs unless a check began
    /// within <see cref="MinimumGap"/>, and then marks its start, so a press within a minute of it asks nothing more.
    /// </summary>
    internal bool Starting()
    {
        var wall = time.GetUtcNow();
        lock (_gate)
        {
            var pressed = _pending;
            _pending = false;
            if (_wake.Task.IsCompleted) _wake = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (pressed) return true;
            if (WithinGap(wall)) return false;
            _began = Stamp(wall);
            _beganWall = wall;
            return true;
        }
    }

    /// <summary>The injected clock's now, for reading the tray's record.</summary>
    internal DateTimeOffset Now => time.GetUtcNow();

    /// <summary>The release check ended now, having read an answer or not.</summary>
    internal void Ended(bool succeeded)
    {
        var wall = time.GetUtcNow();
        lock (_gate) _last = (Stamp(wall), succeeded);
    }

    /// <summary>The version read's <c>lastCheck</c> on a server: found while the read names a newer release.</summary>
    internal LastCheckView? View(bool newerHeld) => Last is { } last
        ? new LastCheckView(last.At, !last.Succeeded ? LastCheckView.Failed : newerHeld ? LastCheckView.Found : LastCheckView.UpToDate)
        : null;
}

/// <summary>
/// The Windows app's tray, as the server reaches it to ask for a check (docs/SPEC.md 4.36). The real one is
/// <see cref="NamedEventCheckSignal"/>; tests use a fake.
/// </summary>
public interface IUpdateCheckSignal
{
    /// <summary>Whether there is a tray to ask: the tray gave this process its update check event's name.</summary>
    bool Available { get; }

    /// <summary>Sets the tray's update check event; nothing answers it. False when it could not be set. Never throws.</summary>
    bool Signal();
}

/// <summary>
/// The tray's update check event, <c>Local\Dosh-update-check-&lt;SID&gt;</c> (docs/SPEC.md 4.35 and 4.36), named in this
/// process's environment by the tray (<see cref="EventVariable"/>, read with
/// <see cref="Environment.GetEnvironmentVariable(string)"/>, never from configuration). A name of any other shape, or longer
/// than 200 characters, is ignored: there is then no tray to ask. Each signal opens the event afresh.
/// </summary>
public sealed partial class NamedEventCheckSignal(string? name) : IUpdateCheckSignal
{
    /// <summary>The environment variable the tray names its update check event in.</summary>
    public const string EventVariable = "UPDATE_CHECK_EVENT";

    private const int MaxNameLength = 200;

    private readonly string? _name = name is { Length: <= MaxNameLength } && TrayShape().IsMatch(name) ? name : null;

    /// <summary>The real signal, by the name in this process's environment.</summary>
    public static NamedEventCheckSignal FromEnvironment() => new(Environment.GetEnvironmentVariable(EventVariable));

    // Local\Dosh-update-check- and a SID as Windows writes it, as the tray's InstallIds makes it.
    [GeneratedRegex("^Local\\\\Dosh-update-check-S-1(-[0-9]+)+\\z", RegexOptions.CultureInvariant)]
    private static partial Regex TrayShape();

    public bool Available => _name is not null;

    public bool Signal()
    {
        if (_name is null || !OperatingSystem.IsWindows()) return false;
        try
        {
            if (!EventWaitHandle.TryOpenExisting(_name, out var check)) return false;
            using (check) return check.Set();
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or ArgumentException
            or WaitHandleCannotBeOpenedException or ObjectDisposedException or PlatformNotSupportedException)
        {
            return false;
        }
    }
}

/// <summary>
/// The tray's last check, <c>update-check.json</c> in the data directory beside <c>update.json</c> (docs/SPEC.md 4.36),
/// written only by the tray: <c>{ "at": moment, "outcome": word }</c>, at the end of every check (<c>upToDate</c>, <c>found</c>,
/// <c>failed</c>) and at each phase of its download (<c>downloading</c>, written again when a check joins one, and
/// <c>downloadFailed</c>).
/// Read on each version read on Windows, as <c>update.json</c> is: at most <see cref="UpdateFile.MaxBytes"/>, anything else
/// (no file, too long, not JSON, another shape, a moment later than now) read as no check, and nothing here ever throws.
/// </summary>
public static class UpdateCheckFile
{
    public const string FileName = "update-check.json";

    private static ReadOnlySpan<byte> Bom => [0xEF, 0xBB, 0xBF];

    public static LastCheckView? Read(string dataDir, DateTimeOffset now)
    {
        try
        {
            using var stream = new FileStream(Path.Combine(dataDir, FileName), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var buffer = new byte[UpdateFile.MaxBytes + 1];
            var read = 0;
            while (read < buffer.Length)
            {
                var n = stream.Read(buffer, read, buffer.Length - read);
                if (n == 0) break;
                read += n;
            }
            if (read > UpdateFile.MaxBytes) return null;

            var body = buffer.AsMemory(0, read);
            if (body.Span.StartsWith(Bom)) body = body[3..];
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (!root.TryGetProperty("at", out var at) || at.ValueKind != JsonValueKind.String || !at.TryGetDateTimeOffset(out var moment)) return null;
            if (!root.TryGetProperty("outcome", out var outcome) || outcome.ValueKind != JsonValueKind.String) return null;
            var word = outcome.GetString();
            // A moment later than now was written before the clock went back: it serves no press made now.
            if (moment > now) return null;
            return LastCheckView.IsOutcome(word) ? new LastCheckView(UpdateCheckState.Moment(moment), word!) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException
            or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            // GetString throws InvalidOperationException, not JsonException, on a lone surrogate escape (AGENTS.md).
            return null;
        }
    }
}

/// <summary>
/// Check for updates (docs/SPEC.md 4.36, owner 19 December 2026): <c>POST /api/update/check</c>, administrators only. It asks
/// for a check (the release check on a server, the tray on Windows) at most once a minute (<see cref="UpdateCheckState"/>)
/// and answers 202 with <c>{ since }</c>, this server's moment for the check that serves the press; the page then reads the
/// version until its <c>lastCheck</c> ended at or after it. Otherwise a 409 with a fixed code and words.
/// </summary>
public static class UpdateCheckNow
{
    public const string OffCode = "update_check_off";
    public static string OffDetail(string appName) => appName + " is set not to check for updates.";
    public const string NotStartedCode = "update_check_not_started";
    public const string NotStartedDetail = "Could not check for updates. Try again later.";

    /// <summary>
    /// Whether the person reading may press Check for updates: an administrator, on a server with the check on, or on Windows
    /// with a tray to ask. The version read's <c>canCheck</c>.
    /// </summary>
    public static bool CanCheck(InstallSettings install, IUpdateCheckSignal signal, bool isAdmin) =>
        isAdmin && (install.Kind == InstallKind.Windows ? signal.Available : install.ChecksForUpdates);

    /// <summary>The version read's <c>lastCheck</c>, for an administrator only; null before any check, or for anyone else.</summary>
    public static LastCheckView? LastCheck(VersionView view, InstallSettings install, UpdateCheckState state, string dataDir, bool isAdmin)
    {
        if (!isAdmin) return null;
        return install.Kind == InstallKind.Windows ? UpdateCheckFile.Read(dataDir, state.Now) : state.View(view.Latest is not null);
    }

    public static void Map(IEndpointRouteBuilder api) =>
        api.MapPost("/update/check", (Delegate)CheckAsync).RequireAuthorization(AuthNames.AdminPolicy);

    private static Task<IResult> CheckAsync(HttpContext context)
    {
        var services = context.RequestServices;
        var install = services.GetRequiredService<InstallSettings>();
        var signal = services.GetRequiredService<IUpdateCheckSignal>();
        var appName = services.GetRequiredService<IOptions<AuthSettings>>().Value.AppName;
        // The endpoint's policy already holds: an administrator.
        if (!CanCheck(install, signal, isAdmin: true)) return Task.FromResult(Refused(OffCode, OffDetail(appName)));

        var state = services.GetRequiredService<UpdateCheckState>();
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(UpdateCheckNow).FullName!);
        var (since, started) = state.Ask(endedHere: install.Kind != InstallKind.Windows);
        if (started && install.Kind == InstallKind.Windows && !signal.Signal())
        {
            state.Withdraw(since);
            AppEvents.UpdateCheckNotSignalled(logger);
            return Task.FromResult(Refused(NotStartedCode, NotStartedDetail));
        }
        if (started) AppEvents.UpdateCheckAsked(logger, AuthPrincipal.UserId(context.User));
        return Task.FromResult(Results.Json(new CheckAnswer(since), statusCode: StatusCodes.Status202Accepted));
    }

    private static IResult Refused(string code, string detail) =>
        Results.Problem(title: "Could not check for updates", detail: detail, statusCode: StatusCodes.Status409Conflict,
            extensions: new Dictionary<string, object?> { ["code"] = code });
}

/// <summary>Check for updates' answer (docs/SPEC.md 4.36): the server's moment for the check that serves this press.</summary>
public sealed record CheckAnswer(DateTimeOffset Since);
