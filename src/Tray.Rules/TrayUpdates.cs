namespace Budgeting.Tray.Rules;

/// <summary>
/// The seam for updates (docs/SPEC.md 4.35): checking the releases, the update that is ready, and applying it on Quit or
/// Restart to update. The tray asks only this: <see cref="TrayUpdates"/> for an installed tray, <see cref="NoUpdates"/>
/// otherwise, so Restart to update stays hidden and Quit applies nothing. No method throws.
/// </summary>
public interface IUpdates
{
    /// <summary>Raised on the tray's thread when an update has been downloaded and is ready (once per version).</summary>
    event Action? Ready;

    /// <summary>Whether an update is downloaded and ready to apply.</summary>
    bool IsReady { get; }

    /// <summary>The version of the update ready to apply, or null.</summary>
    string? ReadyVersion { get; }

    /// <summary>Whether this tray checks for updates at all; Check for updates is shown only while it does.</summary>
    bool Checks { get; }

    /// <summary>
    /// Whether a check (and its download) is under way. Restart to update waits for it, so it never applies an older
    /// ready update while a newer one is being fetched.
    /// </summary>
    bool IsChecking { get; }

    /// <summary>
    /// Checks for an update and downloads it quietly (at start, every 24 hours and on Check for updates), on the tray's
    /// thread only. A call while a check is under way answers that check's outcome rather than starting another. Never
    /// throws: a failed check or download logs the exception's type name only, answers
    /// <see cref="UpdateCheckOutcome.Failed"/> and is tried again at the next check.
    /// </summary>
    Task<UpdateCheckOutcome> CheckAsync();

    /// <summary>After the server has stopped, on Quit: starts applying the ready update once the tray has exited, without
    /// starting again. False when the updater could not be started (logged).</summary>
    bool ApplyAndExit();

    /// <summary>After the server has stopped, on Restart to update: starts applying the ready update once the tray has
    /// exited, then starts the tray again, opening the browser only when <paramref name="openBrowser"/> (a Restart to update
    /// the web page asked for opens none). False when the updater could not be started (logged).</summary>
    bool ApplyAndRestart(bool openBrowser);
}

/// <summary>
/// No updates: a hand run, a tray Velopack did not install, or update checks switched off. Given the data folder's
/// <c>config</c>, it removes an <c>update.json</c> an earlier run left, so the server offers nothing this tray cannot apply.
/// </summary>
public sealed class NoUpdates : IUpdates
{
    public NoUpdates(string? configFolder = null, ITrayLog? log = null)
    {
        if (configFolder is null) return;
        try { UpdateState.Clear(configFolder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            log?.Write("The ready update's file could not be removed: " + e.GetType().Name + ".");
        }
    }

    public event Action? Ready { add { } remove { } }

    public bool IsReady => false;

    public string? ReadyVersion => null;

    public bool Checks => false;

    public bool IsChecking => false;

    public Task<UpdateCheckOutcome> CheckAsync() => Task.FromResult(UpdateCheckOutcome.UpToDate);

    public bool ApplyAndExit() => false;

    public bool ApplyAndRestart(bool openBrowser) => false;
}

/// <summary>An update downloaded (or waiting from an earlier download), ready to apply.</summary>
public interface IReadyUpdate
{
    string Version { get; }
}

/// <summary>What a check found newer than the running version.</summary>
public interface IFoundUpdate
{
    /// <summary>The release it becomes once downloaded.</summary>
    IReadyUpdate Target { get; }
}

/// <summary>
/// The installer's three calls (Velopack, src/Tray): check, download and apply. Rules (one at a time, deadlines, what is
/// ready, <c>update.json</c>) are <see cref="TrayUpdates"/>'s.
/// </summary>
public interface IReleaseSource
{
    /// <summary>The releases' newest, or null when nothing is newer. Takes no cancellation (Velopack 1.2.161).</summary>
    Task<IFoundUpdate?> CheckForUpdatesAsync();

    /// <summary>Downloads what a check found; <paramref name="token"/> carries the download's deadline.</summary>
    Task DownloadAsync(IFoundUpdate found, CancellationToken token);

    /// <summary>An update downloaded earlier and waiting, or null.</summary>
    IReadyUpdate? PendingRestart { get; }

    /// <summary>
    /// Starts the updater, which waits for this process to exit; throws when it cannot be started. With
    /// <paramref name="restart"/> it then starts the tray with <paramref name="restartArguments"/>.
    /// </summary>
    void Apply(IReadyUpdate ready, bool restart, IReadOnlyList<string> restartArguments);
}

/// <summary>
/// Updates (docs/SPEC.md 4.35): the releases checked one check at a time and each within its deadlines, a newer one
/// downloaded quietly, <c>update.json</c> written for the server, and the notification once per version. Applying is only
/// Quit's and Restart to update's work, after the server has stopped.
/// </summary>
public sealed class TrayUpdates : IUpdates
{
    private readonly IReleaseSource source;
    private readonly string configFolder;
    private readonly ITrayLog log;
    private readonly TimeProvider time;
    private readonly OneAtATime<UpdateCheckOutcome> checks = new();
    private IReadyUpdate? ready;
    private string? announced;
    /// <summary>
    /// A check is downloading what it found: a check that joins it writes "downloading" again, and a failure now is the
    /// download's. Safe without a lock only because every continuation of a check runs on the tray's thread; it is cleared
    /// as soon as the download returns, before anything that writes the end.
    /// </summary>
    private bool downloading;
    private bool failedDownloading;

    /// <summary>
    /// An update already downloaded (after an apply that failed, the updater starts this old tray again) is ready at once,
    /// so Install and Restart to update need no check first, and <c>update.json</c> is written for it; with none, an
    /// <c>update.json</c> left by an earlier run is removed, so the server offers nothing this tray cannot apply.
    /// </summary>
    public TrayUpdates(IReleaseSource source, string configFolder, ITrayLog log, TimeProvider time)
    {
        this.source = source;
        this.configFolder = configFolder;
        this.log = log;
        this.time = time;
        IReadyUpdate? pending = null;
        try { pending = source.PendingRestart; }
        catch (Exception e) { log.Write("The downloaded update could not be read: " + e.GetType().Name + "."); }
        ready = pending;
        if (pending is null) Clear();
        else WriteReady(pending.Version);
    }

    public event Action? Ready;

    public bool IsReady => Volatile.Read(ref ready) is not null;

    public string? ReadyVersion => Volatile.Read(ref ready)?.Version;

    public bool Checks => true;

    public bool IsChecking => checks.IsRunning;

    /// <summary>
    /// Called on the tray's thread only: a check still under way is answered, not started again. A check that joins one
    /// downloading writes "downloading" again with a fresh moment, so a page that asked after that download began has a
    /// record at or after its press to wait on (docs/SPEC.md 4.36).
    /// </summary>
    public Task<UpdateCheckOutcome> CheckAsync()
    {
        if (checks.IsRunning && downloading) Record(UpdateState.Downloading);
        return checks.Run(RunAndRecordAsync);
    }

    /// <summary>A check, then its moment and outcome written for the server (docs/SPEC.md 4.36), after <c>update.json</c>.</summary>
    private async Task<UpdateCheckOutcome> RunAndRecordAsync()
    {
        failedDownloading = false;
        var outcome = await RunCheckAsync();
        if (outcome == UpdateCheckOutcome.Failed && failedDownloading) Record(UpdateState.DownloadFailed);
        else Record(outcome switch
        {
            UpdateCheckOutcome.UpToDate => "upToDate",
            UpdateCheckOutcome.Failed => "failed",
            _ => "found",
        });
        return outcome;
    }

    /// <summary>Writes a check record for the server; a failure is logged by type name and changes nothing else.</summary>
    private void Record(string word)
    {
        try
        {
            UpdateState.WriteCheck(configFolder, time.GetUtcNow(), word);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            log.Write("The check's outcome could not be written for the server: " + e.GetType().Name + ".");
        }
    }

    private async Task<UpdateCheckOutcome> RunCheckAsync()
    {
        try
        {
            var asset = await FindReadyAsync();
            Volatile.Write(ref ready, asset);
            if (asset is null)
            {
                Clear();
                return UpdateCheckOutcome.UpToDate;
            }

            var version = asset.Version;
            WriteReady(version);
            var outcome = UpdateRules.ReadyOutcome(announced, version);
            if (outcome == UpdateCheckOutcome.NewlyReady)
            {
                announced = version;
                Ready?.Invoke();
            }
            return outcome;
        }
        catch (Exception e)
        {
            failedDownloading = downloading;
            log.Write("The update check failed: " + e.GetType().Name + ".");
            return UpdateCheckOutcome.Failed;
        }
        finally
        {
            downloading = false;
        }
    }

    /// <summary>A newer release downloaded now, or one already downloaded and waiting; null when there is none.</summary>
    private async Task<IReadyUpdate?> FindReadyAsync()
    {
        // A check past its deadline throws TimeoutException (a failed check); the installer's own request is left to end.
        var found = await UpdateRules.Within(source.CheckForUpdatesAsync(), UpdateRules.CheckDeadline, time);
        if (found is null) return source.PendingRestart;
        // A page waiting on this check has words for a download (docs/SPEC.md 4.36): it is told before the download begins.
        downloading = true;
        Record(UpdateState.Downloading);
        using var deadline = new CancellationTokenSource(UpdateRules.DownloadDeadline, time);
        await source.DownloadAsync(found, deadline.Token);
        // Downloaded: whatever fails after this (update.json, a Ready handler) is the check's, never the download's.
        downloading = false;
        return found.Target;
    }

    private void WriteReady(string version)
    {
        try
        {
            UpdateState.WriteReady(configFolder, version);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // Written again at the next check; the update is still ready for Quit and Restart to update.
            log.Write("The ready update could not be written for the server: " + e.GetType().Name + ".");
        }
    }

    private void Clear()
    {
        try { UpdateState.Clear(configFolder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            log.Write("The ready update's file could not be removed: " + e.GetType().Name + ".");
        }
    }

    public bool ApplyAndExit() => Apply(restart: false, []);

    public bool ApplyAndRestart(bool openBrowser) => Apply(restart: true, openBrowser ? [] : [UpdateRules.NoBrowserArgument]);

    // Starts the updater, which waits for this process to end (60 seconds at most): the tray then closes as it always
    // does, so its message loop returns, the last log line is written and the single-instance lock is let go first.
    private bool Apply(bool restart, IReadOnlyList<string> restartArguments)
    {
        if (Volatile.Read(ref ready) is not { } asset) return false;
        try
        {
            source.Apply(asset, restart, restartArguments);
            return true;
        }
        catch (Exception e)
        {
            log.Write("The update could not be applied: " + e.GetType().Name + ".");
            return false;
        }
    }
}
