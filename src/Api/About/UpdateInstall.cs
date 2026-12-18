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
    /// Asks the tray to Restart to update and waits a short while for its answer: taken, with the version it installs now,
    /// or checking (it does nothing). Null when it gave no answer (it refused, could not be reached, did not answer in time),
    /// or when the request was cancelled before the ask, which then asks nothing and touches no file. Once the tray is asked
    /// the exchange runs to its end (the answer, or the wait running out) whatever becomes of the request: a cancel does not
    /// withdraw the ask. Never throws, a cancelled request included.
    /// </summary>
    Task<TrayAnswer?> AskAsync(CancellationToken cancellationToken);
}

/// <summary>The tray's answer to an update request (docs/SPEC.md 4.36): checking, or taken with the version it installs.</summary>
public sealed record TrayAnswer(bool Checking, string? Version)
{
    public static TrayAnswer Taken(string version) => new(false, version);

    public static readonly TrayAnswer CheckingNow = new(true, null);
}

/// <summary>
/// The tray's answer file, <c>update-answer.json</c> in the data directory beside <c>update.json</c> (docs/SPEC.md 4.36),
/// written by the tray before it sets the answered event: <c>{ "answer": "taken", "version": "X.Y.Z", "request": id }</c> or
/// <c>{ "answer": "checking", "request": id }</c>, echoing the id the server wrote to <see cref="RequestFileName"/> for this
/// ask. Read as <c>update.json</c> is: at most 1 KiB, a version of 4.16's release or test shape, this ask's id, anything
/// else no answer, never throwing; a read that finds the file held is tried once more after <see cref="RetryAfter"/>.
/// </summary>
public static class TrayAnswerFile
{
    public const string FileName = "update-answer.json";
    public const string RequestFileName = "update-request.txt";

    /// <summary>How long the one retry waits after a read finds the file held.</summary>
    public static readonly TimeSpan RetryAfter = TimeSpan.FromMilliseconds(200);

    /// <summary>A new request id: 32 random lowercase hex characters, which the tray echoes in its answer.</summary>
    public static string NewRequestId() => Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

    /// <summary>Writes the request id for the tray to echo. Throws as <see cref="File.WriteAllText(string, string?)"/>.</summary>
    public static void WriteRequest(string dataDir, string id) => File.WriteAllText(Path.Combine(dataDir, RequestFileName), id);

    public static async Task<TrayAnswer?> ReadAsync(string dataDir, string request)
    {
        try { return ReadOnce(dataDir, request); }
        catch (IOException) when (File.Exists(Path.Combine(dataDir, FileName)))
        {
            await Task.Delay(RetryAfter);
            try { return ReadOnce(dataDir, request); }
            catch (IOException) { return null; }
        }
    }

    /// <summary>One read; throws <see cref="IOException"/> only for a file there but held, never for anything else.</summary>
    private static TrayAnswer? ReadOnce(string dataDir, string request)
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
            using var document = System.Text.Json.JsonDocument.Parse(buffer.AsMemory(0, read));
            var root = document.RootElement;
            if (root.ValueKind != System.Text.Json.JsonValueKind.Object
                || !root.TryGetProperty("answer", out var answer) || answer.ValueKind != System.Text.Json.JsonValueKind.String
                || !root.TryGetProperty("request", out var echoed) || echoed.ValueKind != System.Text.Json.JsonValueKind.String
                || echoed.GetString() != request) return null;
            switch (answer.GetString())
            {
                case "checking":
                    return TrayAnswer.CheckingNow;
                case "taken":
                    if (!root.TryGetProperty("version", out var version) || version.ValueKind != System.Text.Json.JsonValueKind.String) return null;
                    var text = version.GetString();
                    return text is not null && (ReleaseVersions.IsRelease(text) || ReleaseVersions.IsTest(text)) ? TrayAnswer.Taken(text) : null;
                default:
                    return null;
            }
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException
            or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            // GetString throws InvalidOperationException, not JsonException, on a lone surrogate escape (AGENTS.md).
            return null;
        }
    }

    /// <summary>Removes an answer left from an earlier request; false when one is there and cannot be removed.</summary>
    public static bool Clear(string dataDir)
    {
        try
        {
            File.Delete(Path.Combine(dataDir, FileName));
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }
}

/// <summary>
/// The tray's two update events (docs/SPEC.md 4.35 and 4.36): <c>Local\Dosh-update-&lt;SID&gt;</c>, named in this process's
/// environment by the tray (<see cref="EventVariable"/>, read with <see cref="Environment.GetEnvironmentVariable(string)"/>,
/// never from configuration, which a settings file or switch could set), and <c>Local\Dosh-update-answered-&lt;SID&gt;</c>,
/// which the tray sets once it has written its answer (<see cref="TrayAnswerFile"/>). A name of any other shape (the tray's
/// <c>InstallIds.UpdateEventName</c>) is ignored: there is then no tray to ask. Each ask opens both afresh, removes an answer
/// file and drops an answered event left from an earlier ask, writes a new request id, sets the first, waits up to
/// <see cref="AcceptWait"/> for the second and then reads the answer, taking it only when it echoes that id.
/// </summary>
public sealed partial class NamedEventUpdateSignal : IUpdateSignal
{
    /// <summary>The environment variable the tray names its update event in.</summary>
    public const string EventVariable = "UPDATE_INSTALL_EVENT";

    /// <summary>How long the server waits for the tray to take a request.</summary>
    public static readonly TimeSpan AcceptWait = TimeSpan.FromSeconds(2);

    private const string Prefix = "Local\\Dosh-update-";
    private const string AnsweredPrefix = "Local\\Dosh-update-answered-";

    // Longer than any Windows account's SID; a name past it is not the tray's.
    private const int MaxNameLength = 200;

    private readonly string? name;
    private readonly string answerFolder;
    private readonly TimeSpan wait;

    /// <param name="answerFolder">Where the tray writes its answer: the data directory, beside <c>update.json</c>.</param>
    public NamedEventUpdateSignal(string? name, string answerFolder, TimeSpan? acceptWait = null)
    {
        this.name = name is { Length: <= MaxNameLength } && TrayShape().IsMatch(name) ? name : null;
        this.answerFolder = answerFolder;
        wait = acceptWait ?? AcceptWait;
    }

    /// <summary>The real signal, by the name in this process's environment.</summary>
    public static NamedEventUpdateSignal FromEnvironment(string dataDir) => new(Environment.GetEnvironmentVariable(EventVariable), dataDir);

    /// <summary>The update-answered event's name for an update event's name of the tray's shape.</summary>
    public static string AnsweredNameFor(string updateEventName) => AnsweredPrefix + updateEventName[Prefix.Length..];

    // Local\Dosh-update- and a SID as Windows writes it (revision 1, then its numbers), as the tray's InstallIds makes it.
    [System.Text.RegularExpressions.GeneratedRegex("^Local\\\\Dosh-update-S-1(-[0-9]+)+\\z", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex TrayShape();

    public bool Available => name is not null;

    public async Task<TrayAnswer?> AskAsync(CancellationToken cancellationToken)
    {
        if (name is null || !OperatingSystem.IsWindows()) return null;
        EventWaitHandle? ask = null, answered = null;
        try
        {
            if (!EventWaitHandle.TryOpenExisting(name, out ask)) return null;
            if (!EventWaitHandle.TryOpenExisting(AnsweredNameFor(name), out answered)) return null;
            // A request already cancelled (the person left while it waited its turn) asks nothing and touches no file.
            cancellationToken.ThrowIfCancellationRequested();
            if (!TrayAnswerFile.Clear(answerFolder)) return null;
            var request = TrayAnswerFile.NewRequestId();
            TrayAnswerFile.WriteRequest(answerFolder, request);
            answered.WaitOne(0);
            ask.Set();
            // Once asked, the exchange runs to its end whatever becomes of the request: Install holds its gate until then, so
            // no other ask clears the answer file or drops the answered event while the tray may still answer this one.
            var done = answered;
            return await Task.Run(() => done.WaitOne(wait))
                ? await TrayAnswerFile.ReadAsync(answerFolder, request)
                : null;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or ArgumentException or OperationCanceledException
            or WaitHandleCannotBeOpenedException or ObjectDisposedException or PlatformNotSupportedException)
        {
            return null;
        }
        finally
        {
            ask?.Dispose();
            answered?.Dispose();
        }
    }
}

/// <summary>
/// Install (docs/SPEC.md 4.36): <c>POST /api/update/install</c>, administrators only. On Windows, with an update the tray
/// has downloaded (<c>update.json</c>) newer than the running version, it asks the tray to Restart to update through
/// <see cref="IUpdateSignal"/> and answers 202 with <c>{ from, version }</c> (<see cref="InstallAnswer"/>: this server's
/// running version, and the version the tray says it installs) only once the tray has taken the request; the page then
/// watches the server go and come back. A tray that is checking answers 409 <see cref="CheckingCode"/>; anything else is a
/// 409 with a fixed code and words. A request whose caller has gone (while it waited its turn, or while the tray was asked)
/// is answered at once with status <see cref="StatusCodes.Status499ClientClosedRequest"/>, never a 500 or an Error event. A
/// 499 after the ask does not withdraw it: the exchange runs to its end holding the gate, and when the tray takes it the app
/// restarts and <c>Install asked of the tray</c> is logged all the same.
/// </summary>
public static class UpdateInstall
{
    public const string NotWindowsCode = "update_not_windows";
    public const string NotWindowsDetail = "Only the Windows app installs updates from here.";
    public const string NotReadyCode = "update_not_ready";
    public const string NotReadyDetail = "No update is ready to install.";
    public const string NoTrayCode = "update_no_tray";
    public const string NoTrayDetail = "The update could not be started. Choose Restart to update in the tray instead.";
    public const string CheckingCode = "update_checking";
    public static string CheckingDetail(string appName) => appName + " is checking for updates. Try again in a moment.";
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
        // One ask at a time: the tray's answer file and events serve one request at once.
        var gate = services.GetRequiredService<UpdateAskGate>();
        if (!await gate.EnterAsync(context.RequestAborted)) return CallerGone();
        // The gate is held for the whole exchange with the tray, not for this request (review, 19 December 2026).
        var exchange = AskHoldingAsync(signal, gate, context.RequestAborted);
        var userId = AuthPrincipal.UserId(context.User);
        if (!await EndsBeforeCallerGoesAsync(exchange, context.RequestAborted))
        {
            _ = AfterCallerWentAsync(exchange, logger, userId);
            return CallerGone();
        }
        var answer = await exchange;
        if (answer is null)
        {
            if (context.RequestAborted.IsCancellationRequested) return CallerGone();
            AppEvents.UpdateInstallNotTaken(logger);
            return Refused(NotTakenCode, NotTakenDetail);
        }
        if (answer.Checking)
            return Refused(CheckingCode, CheckingDetail(services.GetRequiredService<IOptions<AuthSettings>>().Value.AppName));
        AppEvents.UpdateInstallAsked(logger, userId);
        // The tray's answer is the one authority on the version it installs; the page waits for it.
        return Results.Json(new InstallAnswer(running, answer.Version!), statusCode: StatusCodes.Status202Accepted);
    }

    /// <summary>Nobody is there to read an answer: the request log writes the status at Information.</summary>
    private static IResult CallerGone() => Results.StatusCode(StatusCodes.Status499ClientClosedRequest);

    /// <summary>The whole exchange with the tray, which leaves the gate only when it ends.</summary>
    private static async Task<TrayAnswer?> AskHoldingAsync(IUpdateSignal signal, UpdateAskGate gate, CancellationToken cancellationToken)
    {
        try { return await signal.AskAsync(cancellationToken); }
        finally { gate.Exit(); }
    }

    /// <summary>True when the exchange ends first; false when the caller goes first.</summary>
    private static async Task<bool> EndsBeforeCallerGoesAsync(Task exchange, CancellationToken cancellationToken)
    {
        var gone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using (cancellationToken.Register(() => gone.TrySetResult()))
            return await Task.WhenAny(exchange, gone.Task) == exchange;
    }

    /// <summary>A 499 does not withdraw the ask: when the tray takes it the app restarts, and the event says why.</summary>
    private static async Task AfterCallerWentAsync(Task<TrayAnswer?> exchange, ILogger logger, Guid? userId)
    {
        if (await exchange is { Checking: false }) AppEvents.UpdateInstallAsked(logger, userId);
    }

    private static IResult Refused(string code, string detail) =>
        Results.Problem(title: "The update cannot be installed", detail: detail, statusCode: StatusCodes.Status409Conflict,
            extensions: new Dictionary<string, object?> { ["code"] = code });
}

/// <summary>
/// Install's answer (docs/SPEC.md 4.36), every fact the page judges on stated by the process that owns it: <c>from</c>, this
/// server's own running version, and <c>version</c>, the one the tray says it installs.
/// </summary>
public sealed record InstallAnswer(string From, string Version);

/// <summary>Serialises Install's asks of the tray (one answer file and one pair of events serve one ask at a time).</summary>
public sealed class UpdateAskGate
{
    private readonly SemaphoreSlim semaphore = new(1, 1);

    /// <summary>Tests: called when a request finds the gate held and starts to wait its turn.</summary>
    internal Action? Waiting { get; set; }

    /// <summary>
    /// Waits for the gate; false, never throwing, when the caller's request is cancelled first (the person has gone), and
    /// the gate is then not held. True when held: the caller ends with <see cref="Exit"/>.
    /// </summary>
    public async Task<bool> EnterAsync(CancellationToken cancellationToken)
    {
        if (semaphore.Wait(0)) return true;
        Waiting?.Invoke();
        try
        {
            await semaphore.WaitAsync(cancellationToken);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    public void Exit() => semaphore.Release();
}
