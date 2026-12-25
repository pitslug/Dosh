using System.ComponentModel;
using System.Globalization;

namespace Budgeting.Tray.Rules;

/// <summary>Where the server is, as the tray sees it.</summary>
public enum ServerState
{
    /// <summary>No server, and nothing to say about it (between a stop and the next start).</summary>
    Idle,
    Starting,
    /// <summary>Started more than 30 seconds ago and not answering yet: migrating.</summary>
    Upgrading,
    Running,
    Stopping,
    /// <summary>Gave up (restarts used up, the port question closed, the server could not start): Start again.</summary>
    Stopped,
}

/// <summary>
/// The tray's behaviour (docs/SPEC.md 4.34 and 4.35): the server's runs, what the menu shows and what each entry does,
/// backups, the password reset, updates, quitting and restarting to update. Everything outside it is a port
/// (<see cref="TrayPorts"/>), so src/Tray is the Windows shell only and this is tested with fakes.
/// Every member runs on the tray's one thread, except <see cref="QuitEventSignalled"/>, <see cref="UpdateEventSignalled"/> and
/// <see cref="UpdateCheckEventSignalled"/>; a server's exit, the three events and a ready update are posted to it through
/// <see cref="Post"/>.
/// </summary>
public sealed class TrayCore : IDisposable
{
    /// <summary>What the tray does once the server may be stopped: nothing yet, quit, or restart to update.</summary>
    private enum PendingExit { None, Quit, RestartToUpdate }

    /// <summary>How often the shell calls <see cref="Housekeep"/>.</summary>
    public static readonly TimeSpan HousekeepingInterval = TimeSpan.FromHours(1);

    private static readonly TimeSpan UpdateCheckInterval = TimeSpan.FromHours(24);

    private readonly string displayName;
    private readonly string dataFolder;
    private readonly string configFolder;
    private readonly IServerLauncher launcher;
    private readonly IUpdates updates;
    private readonly IBackupCopier backups;
    private readonly ITrayDialogs dialogs;
    private readonly ITrayDesktop desktop;
    private readonly ISettingsFile settingsFile;
    private readonly ITrayLog log;
    private readonly ITrayThread thread;
    private readonly TimeProvider time;
    private readonly Func<string, string?> environmentVariable;
    private readonly RestartLimiter restarts;
    private readonly string? updateEventName;
    private readonly string? updateCheckEventName;

    private IServerRun? server;
    private ServerState state = ServerState.Idle;
    private PendingExit pendingExit = PendingExit.None;
    private bool openBrowserWhenUp;
    private bool exiting;
    private bool applyOnQuit = true;
    private bool quitWhileExiting;
    private volatile bool closed;
    private bool resetInProgress;
    private bool resetFilesLeft;
    private bool backupRunning;
    private bool checkPressed;
    private bool copyAsked;
    private bool askedAboutBackups;
    /// <summary>Raised by every Quit and Restart to update that closes the tray's questions (see <see cref="ClosedByLeaving"/>).</summary>
    private int leaves;
    private int dialogsOpen;
    private DesktopSettings lastSettings = DesktopSettings.Empty;
    private DateTimeOffset? lastFailureNotice;
    private DateTime prunedOn;
    private DateTimeOffset lastUpdateCheck = DateTimeOffset.MinValue;

    public TrayCore(TrayOptions options, TrayPorts ports)
    {
        displayName = options.DisplayName;
        dataFolder = options.DataFolder;
        configFolder = Path.Combine(dataFolder, "config");
        launcher = ports.Server;
        updates = ports.Updates;
        backups = ports.Backups;
        dialogs = ports.Dialogs;
        desktop = ports.Desktop;
        settingsFile = ports.Settings;
        log = ports.Log;
        thread = ports.Thread;
        time = ports.Time;
        environmentVariable = ports.EnvironmentVariable;
        restarts = new RestartLimiter(time);
        prunedOn = Today;
        openBrowserWhenUp = !options.StartedAtSignIn && !options.NoBrowser;
        updateEventName = options.UpdateEventName;
        updateCheckEventName = options.UpdateCheckEventName;
        updates.Ready += () => Post(OnUpdateReady);
    }

    /// <summary>Where the server is now.</summary>
    public ServerState State => state;

    /// <summary>The menu as last drawn.</summary>
    public MenuState? Menu { get; private set; }

    /// <summary>Draws the menu, then starts the server and the first update check.</summary>
    public void Start()
    {
        // A folder chosen in an earlier run whose copy never ran: asked for again, kept until a copy starts.
        var settings = Settings();
        copyAsked = Backups.FolderHasNoCopyYet(settings.BackupFolder, settings.LastBackupFolder);
        RefreshMenu();
        Post(() => Fire(StartAndFollowAsync));
        Post(CheckForUpdates);
    }

    /// <summary>
    /// A question of the tray's own is open, or the server is starting, upgrading or stopping, or a reset is under way.
    /// Start again, Check for updates, Reset password… and Backup folder… wait for it.
    /// </summary>
    private bool Busy => dialogsOpen > 0 || ServerBusy;

    /// <summary>The server's part of <see cref="Busy"/>: what a reset's OK is judged on while its own dialog is open.</summary>
    private bool ServerBusy => resetInProgress || state is ServerState.Starting or ServerState.Upgrading or ServerState.Stopping;

    private DateTimeOffset Now => time.GetLocalNow();

    private DateTime Today => time.GetLocalNow().Date;

    /// <summary>Quit or Restart to update has been asked, or the tray is already leaving.</summary>
    private bool Leaving => exiting || pendingExit != PendingExit.None;

    // ---- The server -------------------------------------------------------------------------------------------------

    /// <summary>Starts the server and, once it answers, does what follows an answer.</summary>
    private async Task StartAndFollowAsync()
    {
        if (await StartServerAsync(reset: null)) AfterUp();
        else if (pendingExit != PendingExit.None) Fire(FinishPendingAsync);
    }

    /// <summary>
    /// Chooses the port (asking when it is taken), starts the server and waits for it to answer. True when it answered;
    /// false when it ended first, could not start, the person closed the port question, or a quit came first.
    /// </summary>
    private async Task<bool> StartServerAsync(ResetPaths? reset)
    {
        if (Leaving || server is { HasExited: false }) return false;

        int port;
        while (true)
        {
            if (ChoosePort() is { } chosen && desktop.PortIsFree(chosen))
            {
                port = chosen;
                break;
            }
            var shown = Settings().Port ?? Ports.First;
            log.Write("Port " + shown.ToString(CultureInfo.InvariantCulture) + " is taken.");
            var choice = Modal(() => dialogs.AskPort(shown));
            // A quit while the question was open closed it: nothing more to do here.
            if (Leaving) return false;
            switch (choice)
            {
                case PortChoice.Retry:
                    continue;
                case PortChoice.UseAnotherPort:
                    if (Ports.NextFree(shown, desktop.PortIsFree) is { } next)
                    {
                        UpdateSettings(s => s with { Port = next });
                        log.Write("Port " + next.ToString(CultureInfo.InvariantCulture) + " chosen instead.");
                    }
                    else if (!desktop.PortIsFree(shown))
                    {
                        // Owner, 18 December 2026: say why the question comes back rather than repeat it silently.
                        // NextFree never offers the shown port, so it is checked too: freed meanwhile, it is used.
                        log.Write("No port in the range is free.");
                        Notify(string.Format(CultureInfo.InvariantCulture, TrayWords.NoFreePort, Ports.First, Ports.Last));
                    }
                    continue;
                default:
                    SetState(ServerState.Stopped);
                    return false;
            }
        }

        // A new proof for each start: only an answer carrying it is this run's (docs/SPEC.md 4.34).
        var proof = ServerHealth.NewProof();
        IServerRun run;
        try
        {
            // The check event only while this tray checks: otherwise the page's check has nothing to run (docs/SPEC.md 4.36).
            run = launcher.Start(ServerEnvironment.For(dataFolder, port, environmentVariable, reset, proof, updateEventName,
                    updates.Checks ? updateCheckEventName : null),
                (r, code) => Post(() => OnExitedOnItsOwn(r, code)));
        }
        catch (Exception e) when (e is Win32Exception or IOException or InvalidOperationException or ArgumentException)
        {
            log.Write("The server could not be started: " + e.GetType().Name + ".");
            SetState(ServerState.Stopped);
            Notify(string.Format(CultureInfo.InvariantCulture, TrayWords.Stopped, displayName));
            return false;
        }
        server = run;
        log.Write("The server started (process " + run.Id.ToString(CultureInfo.InvariantCulture) + ", port "
            + port.ToString(CultureInfo.InvariantCulture) + (reset is null ? ")." : ", with a password reset)."));
        SetState(ServerState.Starting);

        var answered = await run.WaitForHealthAsync(port, proof, () =>
        {
            if (server != run || state != ServerState.Starting) return;
            log.Write("The server has not answered after 30 seconds: upgrading.");
            SetState(ServerState.Upgrading);
        });
        if (!answered || server != run) return false;
        log.Write("The server answered.");
        SetState(ServerState.Running);
        return true;
    }

    /// <summary>The stored port; on the first start, the first free one of the range, stored.</summary>
    private int? ChoosePort()
    {
        if (Settings().Port is { } stored) return stored;
        if (Ports.FirstFree(desktop.PortIsFree) is not { } first) return null;
        UpdateSettings(s => s.Port is null ? s with { Port = first } : s);
        log.Write("Port " + first.ToString(CultureInfo.InvariantCulture) + " chosen.");
        return Settings().Port;
    }

    /// <summary>What follows the server's answer on an ordinary start.</summary>
    private void AfterUp()
    {
        if (pendingExit != PendingExit.None)
        {
            Fire(FinishPendingAsync);
            return;
        }
        if (openBrowserWhenUp)
        {
            openBrowserWhenUp = false;
            OpenPages(Settings().Port ?? Ports.First, asked: false);
        }
        AskAboutBackupsOnce();
        BackUpIfDue();
    }

    /// <summary>
    /// Opens the pages in the browser, the server having answered: the one place that does. Not while another program still
    /// holds a connection a browser made at the port, which the browser could send the page's request over
    /// (docs/SPEC.md 4.34 "Pages left behind"): then it says so, in a question of its own to someone who has just
    /// <paramref name="asked"/>, since Windows may show no notification.
    /// </summary>
    private void OpenPages(int port, bool asked)
    {
        try
        {
            if (server is { } run && desktop.PortHeldElsewhere(port, run.Id))
            {
                log.Write("The browser was not opened: another program holds a connection at the server's port.");
                var words = string.Format(CultureInfo.InvariantCulture, TrayWords.PortHeldElsewhere, displayName);
                if (!asked || dialogsOpen > 0) Notify(words);
                else Modal(() => { dialogs.Tell(words); return true; });
                return;
            }
        }
        catch (System.ComponentModel.Win32Exception)
        {
            log.Write("Windows did not say who holds connections at the server's port.");
        }
        log.Write("Opening the browser.");
        desktop.OpenBrowser(PageAddress.New(port));
    }

    private void OnExitedOnItsOwn(IServerRun run, int code)
    {
        if (run != server) return;
        log.Write("The server exited by itself (code " + code.ToString(CultureInfo.InvariantCulture) + ").");
        if (exiting) return;
        if (pendingExit != PendingExit.None)
        {
            Fire(FinishPendingAsync);
            return;
        }
        // A reset's own start ending early is the reset's to handle.
        if (resetInProgress) return;

        server = null;
        run.Dispose();
        if (state is ServerState.Starting or ServerState.Upgrading)
        {
            // It never answered: its database held by another server, its port taken, a migration that failed. Starting it
            // again would end the same way, so it stays stopped with Start again (docs/SPEC.md 4.34).
            log.Write("The server exited before it answered; it stays stopped.");
            SetState(ServerState.Stopped);
            Notify(string.Format(CultureInfo.InvariantCulture, TrayWords.Stopped, displayName));
            return;
        }
        if (restarts.TryRestart())
        {
            Notify(string.Format(CultureInfo.InvariantCulture, TrayWords.RestartedNotice, displayName));
            SetState(ServerState.Idle);
            Fire(StartAndFollowAsync);
        }
        else
        {
            log.Write("The server stopped three times in five minutes; it stays stopped.");
            SetState(ServerState.Stopped);
            Notify(string.Format(CultureInfo.InvariantCulture, TrayWords.Stopped, displayName));
        }
    }

    /// <summary>Stops the server (its input closed, up to 15 seconds, then ended) off the tray's thread.</summary>
    private async Task StopServerAsync()
    {
        if (server is not { } run) return;
        SetState(ServerState.Stopping);
        LogStop(await run.StopAsync(ServerStops.QuitWait), ServerStops.QuitWait);
        if (server == run) server = null;
        run.Dispose();
        SetState(ServerState.Idle);
    }

    private void LogStop(bool finished, TimeSpan wait) => log.Write(finished
        ? "The server stopped."
        : "The server did not stop within " + ((int)wait.TotalSeconds).ToString(CultureInfo.InvariantCulture) + " seconds and was ended.");

    /// <summary>Start again: only while stopped.</summary>
    public void StartAgain()
    {
        if (state != ServerState.Stopped || Leaving || Busy) return;
        log.Write("Start again.");
        SetState(ServerState.Idle);
        Fire(StartAndFollowAsync);
    }

    // ---- Quitting and restarting to update ----------------------------------------------------------------------------

    /// <summary>True while the server has been started and has not answered: it may be migrating and is never stopped.</summary>
    private bool WaitingForAnswer => state is ServerState.Starting or ServerState.Upgrading && server is { HasExited: false };

    /// <summary>Quit, from the menu or the quit event.</summary>
    public void Quit()
    {
        if (exiting)
        {
            // Honoured if Restart to update then fails to start the updater: the tray quits instead of staying.
            quitWhileExiting = true;
            return;
        }
        StopOpenRequests();
        pendingExit = PendingExit.Quit;
        log.Write("Quit.");
        // A question of the tray's own (the port question of a start or a reset, the reset dialog) answers as closed.
        leaves++;
        dialogs.CloseAll();
        if (WaitingForAnswer)
        {
            // Never cut a migration short: AfterUp, or the reset, finishes the quit once the server answers. "Upgrading"
            // only once the 30 seconds have passed (owner, 18 December 2026); before that it is only starting.
            var words = state == ServerState.Upgrading ? TrayWords.UpgradingQuit : TrayWords.StartingQuit;
            Notify(string.Format(CultureInfo.InvariantCulture, words, displayName));
            return;
        }
        // A reset between its steps finishes the quit after its next one.
        if (resetInProgress) return;
        Post(() => Fire(FinishPendingAsync));
    }

    /// <summary>
    /// The uninstall's quit event, from any thread: posted, and answered as Quit except that a ready update is never
    /// applied on the way out of an uninstall.
    /// </summary>
    public void QuitEventSignalled() => Post(() =>
    {
        log.Write("The quit event was signalled.");
        applyOnQuit = false;
        Quit();
    });

    /// <summary>
    /// The update event, from any thread: the web page's Install (docs/SPEC.md 4.36), through the server, which writes its
    /// request id (<see cref="UpdateState.RequestFileName"/>), sets the event and waits 2 seconds for the tray's answer
    /// (<c>update-answer.json</c>, echoing the id, then <see cref="ITrayDesktop.UpdateRequestAnswered"/>). The moment is taken
    /// here, off the tray's thread, on the monotonic clock; a request older than <see cref="UpdateRules.RequestFreshFor"/>
    /// when judged, or once its answer is written (the answer is then taken back), is ignored: the server has stopped
    /// waiting. Busy checking means no (owner, 19 December 2026): during a check the answer is "checking" and nothing is
    /// done, then or later. While a Restart to update is already under way the answer is "taken" with the version it installs,
    /// and nothing more is done. Otherwise the tray takes a request only when it acts on it at once: "taken" with the version
    /// it installs, then Restart to update with all its rules. Leaving, a password reset, no update ready, no readable request id, or an answer that cannot be written: no answer at all.
    /// </summary>
    public void UpdateEventSignalled()
    {
        var signalledAt = time.GetTimestamp();
        Post(() =>
        {
            log.Write("The update event was signalled.");
            bool Late() => time.GetElapsedTime(signalledAt) > UpdateRules.RequestFreshFor;
            if (Late())
            {
                log.Write("The update the page asked for was ignored: it came too late.");
                return;
            }
            if (UpdateState.ReadRequest(configFolder) is not { } request)
            {
                log.Write("The update the page asked for was refused: its request could not be read.");
                return;
            }
            var restarting = pendingExit == PendingExit.RestartToUpdate;
            if (restarting && updates.ReadyVersion is { } installing)
            {
                if (!Answer(() => UpdateState.WriteTaken(configFolder, installing, request), Late)) return;
                log.Write("The update the page asked for is already being installed.");
                return;
            }
            if (Leaving || resetInProgress)
            {
                log.Write("The update the page asked for was refused: the tray is busy.");
                return;
            }
            if (updates.IsChecking)
            {
                if (Answer(() => UpdateState.WriteChecking(configFolder, request), Late))
                    log.Write("The update the page asked for was refused: a check is under way.");
                return;
            }
            if (updates.ReadyVersion is not { } version)
            {
                log.Write("The update the page asked for was refused: no update is ready.");
                return;
            }
            if (!Answer(() => UpdateState.WriteTaken(configFolder, version, request), Late)) return;
            RestartToUpdate();
        });
    }

    /// <summary>
    /// The update check event, from any thread: the web page's Check for updates (docs/SPEC.md 4.36), through the server,
    /// which waits for nothing. Posted, then the same check as the daily one (the one under way when there is one), which
    /// writes <see cref="UpdateState.CheckFileName"/> when it ends; nothing while the tray is leaving.
    /// </summary>
    public void UpdateCheckEventSignalled() => Post(() =>
    {
        log.Write("The update check event was signalled.");
        if (Leaving) return;
        CheckForUpdates();
    });

    /// <summary>
    /// Writes an answer, then, unless the request has turned late meanwhile (the answer is then taken back), sets the
    /// answered event. False (logged) when the answer cannot be written or came too late.
    /// </summary>
    private bool Answer(Action write, Func<bool> late)
    {
        try { write(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            log.Write("The answer to the page's update request could not be written: " + e.GetType().Name + ".");
            return false;
        }
        if (late())
        {
            try { UpdateState.ClearAnswer(configFolder); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                log.Write("A late answer to the page's update request could not be removed: " + e.GetType().Name + ".");
            }
            log.Write("The update the page asked for was ignored: it came too late.");
            return false;
        }
        desktop.UpdateRequestAnswered();
        return true;
    }

    /// <summary>
    /// A click on a notification. Windows cannot say which one was clicked (an older one, or one in the notification
    /// centre), so a click never restarts: it is Open, the pages where the update box is (docs/SPEC.md 4.35).
    /// </summary>
    public void NoticeClicked() => Open();

    /// <summary>
    /// The open event, from any thread: a second start of the tray for this account asking for the pages (docs/SPEC.md 4.34
    /// "Starting and stopping"). Posted, then Open, as the menu's: now, or once the server answers. While the server is
    /// stopped the person who started the app again wants it, so it is Start again with the pages opened once the server
    /// answers; if the tray is busy then, it says so rather than doing nothing visible.
    /// </summary>
    public void OpenEventSignalled() => Post(() =>
    {
        log.Write("A second start asked for the pages.");
        if (state != ServerState.Stopped)
        {
            Open();
            return;
        }
        if (Leaving) return;
        if (Busy)
        {
            Notify(string.Format(CultureInfo.InvariantCulture, TrayWords.Busy, displayName));
            return;
        }
        openBrowserWhenUp = true;
        StartAgain();
    });

    /// <summary>Called as the tray starts to leave: a second start then waits for the lock rather than ask this tray.</summary>
    private void StopOpenRequests()
    {
        if (!Leaving && !closed) desktop.TakeOpenRequests(false);
    }

    /// <summary>Restart to update, from the menu or the Update ready notice: only while an update is ready and no check runs.</summary>
    public void RestartToUpdate()
    {
        if (Leaving || !updates.IsReady || updates.IsChecking) return;
        StopOpenRequests();
        pendingExit = PendingExit.RestartToUpdate;
        log.Write("Restart to update.");
        leaves++;
        dialogs.CloseAll();
        // Waits silently for a server that has not answered; AfterUp, or the reset, finishes it.
        if (WaitingForAnswer || resetInProgress) return;
        Post(() => Fire(FinishPendingAsync));
    }

    /// <summary>Stops the server and then quits (applying a ready update) or restarts to update.</summary>
    private async Task FinishPendingAsync()
    {
        if (exiting) return;
        exiting = true;
        var pending = pendingExit;
        if (server is { } run)
        {
            SetState(ServerState.Stopping);
            LogStop(await run.StopAsync(ServerStops.QuitWait), ServerStops.QuitWait);
        }
        DeleteResetFiles();
        // The updater is started before the tray closes, and waits for it to exit.
        if (pending == PendingExit.RestartToUpdate)
        {
            log.Write("Applying the update and starting again.");
            if (!updates.ApplyAndRestart())
            {
                if (quitWhileExiting)
                {
                    // A quit (the uninstall's included) came while the server stopped: quit, applying nothing.
                    log.Write("Restart to update could not start the update; quitting as asked meanwhile.");
                    CloseTray();
                    return;
                }
                // Keep the tray and start the server again; the update stays ready for Quit or the next start.
                log.Write("Restart to update could not start the update; the server starts again.");
                exiting = false;
                pendingExit = PendingExit.None;
                // The pages open all the same: a page that asked for the update has stopped, and says one will.
                openBrowserWhenUp = true;
                desktop.TakeOpenRequests(true);
                server?.Dispose();
                server = null;
                SetState(ServerState.Idle);
                Notify(string.Format(CultureInfo.InvariantCulture, TrayWords.UpdateFailed, displayName));
                Fire(StartAndFollowAsync);
                return;
            }
        }
        else if (applyOnQuit && updates.IsReady)
        {
            log.Write("Applying the update.");
            // A failed apply just quits (logged); the update is tried again at the next start.
            updates.ApplyAndExit();
        }
        CloseTray();
    }

    /// <summary>
    /// Windows signing out or shutting down, once the session is really ending (SPEC 4.34), on the tray's thread: close
    /// the server's input and wait as long as Windows allows a program without a window, then end it. Never applies an
    /// update.
    /// </summary>
    public void SessionEnded()
    {
        if (closed || exiting) return;
        StopOpenRequests();
        exiting = true;
        log.Write("Windows is signing out or shutting down.");
        if (server is { } run) LogStop(run.Stop(ServerStops.SessionEndWait), ServerStops.SessionEndWait);
        DeleteResetFiles();
        CloseTray();
    }

    private void CloseTray()
    {
        closed = true;
        desktop.Close();
    }

    // ---- Reset password ---------------------------------------------------------------------------------------------

    private bool MayReset => !Leaving && !ServerBusy
        && state is ServerState.Running or ServerState.Stopped;

    /// <summary>Reset password….</summary>
    public void ResetPressed() => Fire(ResetAsync);

    /// <summary>
    /// Reset password (docs/SPEC.md 4.34): the old server stopped, the request file written, the server started once with
    /// it, the outcome read, both files deleted as soon as the server is up, and the server started again without them.
    /// </summary>
    private async Task ResetAsync()
    {
        if (Busy || !MayReset) return;
        // Judged again on OK: a crash's restart or a quit may have come while the dialog was open.
        var request = Modal(() => dialogs.AskReset(
            () => MayReset ? null : string.Format(CultureInfo.InvariantCulture, TrayWords.Busy, displayName)));
        if (request is null || !MayReset) return;

        resetInProgress = true;
        RefreshMenu();
        var files = new ResetPaths(Path.Combine(configFolder, ResetRequest.RequestFileName),
            Path.Combine(configFolder, ResetRequest.OutcomeFileName));
        string? outcome = null;
        try
        {
            await StopServerAsync();
            if (!Leaving)
            {
                // Written only now the old server has stopped, so it never sits beside a server that will not read it.
                DeleteResetFiles();
                request.WriteTo(files.RequestFile, ResetRequest.NewNonce());
                log.Write("A password reset was asked for.");
                await StartServerAsync(files);
                outcome = ReadOutcome(files.OutcomeFile);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log.Write("The password reset could not be made: " + e.GetType().Name + ".");
        }
        finally
        {
            DeleteResetFiles();
        }

        await StopServerAsync();
        DeleteResetFiles();
        resetInProgress = false;
        if (exiting) return;
        if (pendingExit != PendingExit.None)
        {
            await FinishPendingAsync();
            return;
        }
        log.Write("The password reset's outcome: " + OutcomeForLog(outcome) + ".");

        var restart = StartAndFollowAsync();
        var words = ResetRequest.OutcomeWords(outcome, request.Username);
        Modal(() =>
        {
            dialogs.Tell(words);
            return true;
        });
        await restart;
    }

    private static string? ReadOutcome(string path)
    {
        try
        {
            var info = new FileInfo(path);
            // One word; anything larger is not the server's.
            return info.Exists && info.Length <= 64 ? File.ReadAllText(path) : null;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    // Only the server's own words are logged, never what else a file might hold.
    private static string OutcomeForLog(string? outcome) => outcome?.Trim() switch
    {
        null => "no outcome file",
        "applied" or "applied_turned_off" or "applied_password_off" or "unknown_user" or "invalid" or "missing" or "already_applied"
            => outcome.Trim(),
        _ => "unreadable",
    };

    /// <summary>Deletes both reset files; one that cannot be deleted is tried again every hour until it goes.</summary>
    private void DeleteResetFiles()
    {
        var left = false;
        foreach (var file in Leftovers.ToDelete(configFolder))
        {
            try { File.Delete(file); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                left = true;
                log.Write("A password reset file could not be deleted: " + e.GetType().Name + ".");
            }
        }
        resetFilesLeft = left;
    }

    // ---- Backups ----------------------------------------------------------------------------------------------------

    /// <summary>
    /// The first start's question; Not now asks nothing again. It offers Documents\Dosh Backups, where OneDrive and File
    /// History look by default (docs/SPEC.md 4.34); with no Documents folder it asks for a folder instead.
    /// </summary>
    private void AskAboutBackupsOnce()
    {
        if (askedAboutBackups || Settings().FirstStartDone) return;
        askedAboutBackups = true;
        var leftBefore = leaves;
        var documents = desktop.DocumentsFolder;
        var suggested = Backups.DefaultFolder(documents);
        if (suggested is null)
        {
            var choice = Modal(() => dialogs.Ask(TrayWords.BackupAsk, [TrayWords.ChooseFolder, TrayWords.NotNow]));
            if (ClosedByLeaving(leftBefore)) return;
            if (choice == 0) ChooseBackupFolder(null);
        }
        else
        {
            var question = string.Format(CultureInfo.InvariantCulture, TrayWords.BackupAskDefault, InstallIds.DefaultBackupFolderShown);
            var answer = Modal(() => dialogs.Ask(question, [TrayWords.UseThisFolder, TrayWords.ChooseAnother, TrayWords.NotNow]));
            if (ClosedByLeaving(leftBefore)) return;
            if (answer == 0) UseBackupFolder(suggested, documents!);
            else if (answer == 1) ChooseBackupFolder(documents);
        }
        // The folder picker a choice opened, closed by leaving, is no answer either; anything else is. A folder set is an
        // answer whatever left meanwhile: Windows' folder picker is not one of the tray's forms, so CloseAll leaves it open.
        if (Settings().BackupFolder is null && ClosedByLeaving(leftBefore)) return;
        UpdateSettings(s => s with { FirstStartDone = true });
    }

    /// <summary>
    /// The backup question (or the folder picker it opened) was closed by Quit or Restart to update, not answered: it is
    /// asked again at the next start (owner, 18 December 2026), and again in this run if a failed Restart to update
    /// starts the server once more. Judged on <see cref="leaves"/> as well as the flags, because in Windows a posted
    /// finish can run inside the closing question's own message loop, so a failed Restart to update may be over (its
    /// flags clear again) before the question returns.
    /// </summary>
    private bool ClosedByLeaving(int leftBefore)
    {
        if (leaves == leftBefore && !Leaving) return false;
        askedAboutBackups = false;
        return true;
    }

    /// <summary>Use this folder: makes the folder and sets it; if it cannot be made, the folder picker opens.</summary>
    private void UseBackupFolder(string folder, string documents)
    {
        try
        {
            Directory.CreateDirectory(folder);
        }
        catch (Exception e)
        {
            log.Write("The suggested backup folder could not be made: " + e.GetType().Name + ".");
            ChooseBackupFolder(documents);
            return;
        }
        SetBackupFolder(folder);
    }

    /// <summary>Backup folder….</summary>
    public void BackupFolderPressed()
    {
        if (Busy || Leaving) return;
        ChooseBackupFolder(null);
    }

    /// <summary>The folder picker, at the folder set now, else at <paramref name="startAt"/> when given.</summary>
    private void ChooseBackupFolder(string? startAt)
    {
        var openAt = Settings().BackupFolder ?? startAt;
        var chosen = Modal(() => dialogs.ChooseFolder(openAt));
        if (chosen is null || exiting || !Path.IsPathFullyQualified(chosen)) return;
        SetBackupFolder(chosen);
    }

    /// <summary>
    /// A folder chosen asks for a copy, due or not, whose failure is said at once (docs/SPEC.md 4.34). The ask is kept until
    /// a copy starts: one already running into the old folder, or a server not yet running, only puts it off.
    /// </summary>
    private void SetBackupFolder(string folder)
    {
        UpdateSettings(s => s with { BackupFolder = folder });
        log.Write("A backup folder was chosen.");
        copyAsked = true;
        RefreshMenu();
        BackUpIfDue();
    }

    private void BackUpIfDue()
    {
        var settings = Settings();
        if (exiting || state != ServerState.Running || settings.BackupFolder is null) return;
        if (!Backups.CopiesNow(copyAsked, settings.LastBackupAt, Now)) return;
        Fire(BackUpAsync);
    }

    /// <summary>
    /// Takes a copy, only while the server has answered (never during a migration). A failure is one notification a day,
    /// or at once for a copy into a folder just chosen (<see cref="Backups.AnnouncesFailure"/>), and the menu says so
    /// until a copy succeeds.
    /// </summary>
    private async Task BackUpAsync()
    {
        if (backupRunning || state != ServerState.Running) return;
        var settings = Settings();
        if (settings.BackupFolder is not { } folder || settings.InstallId is not { } id) return;

        // This copy reads the folder now, so it serves an ask made before it started.
        var asked = copyAsked;
        copyAsked = false;
        backupRunning = true;
        try
        {
            var saved = await backups.CopyAsync(folder, id);
            var now = Now;
            UpdateSettings(s => saved ? s with { LastBackupAt = now, LastBackupFailed = false, LastBackupFolder = folder } : s with { LastBackupFailed = true });
            if (!saved && Backups.AnnouncesFailure(asked, lastFailureNotice, now))
            {
                lastFailureNotice = now;
                Notify(TrayWords.BackupFailedNotice);
            }
        }
        finally
        {
            backupRunning = false;
            RefreshMenu();
            // A folder chosen while this copy ran: its copy now.
            if (copyAsked) BackUpIfDue();
        }
    }

    // ---- Menu, icon and the rest ------------------------------------------------------------------------------------

    /// <summary>Open: the pages now when the server answers, once it answers while it starts, nothing while stopped.</summary>
    public void Open()
    {
        if (exiting) return;
        switch (state)
        {
            case ServerState.Running:
                if (Settings().Port is { } port) OpenPages(port, asked: true);
                break;
            case ServerState.Stopped:
                break;
            default:
                openBrowserWhenUp = true;
                break;
        }
    }

    private void OnUpdateReady()
    {
        if (exiting) return;
        log.Write("An update is ready.");
        Notify(string.Format(CultureInfo.InvariantCulture, TrayWords.UpdateReady, displayName));
        RefreshMenu();
    }

    /// <summary>The update check; <see cref="IUpdates.CheckAsync"/> never throws, and a failure is logged by type name all the same.</summary>
    private void CheckForUpdates()
    {
        lastUpdateCheck = Now;
        Fire(async () =>
        {
            await CheckOnceAsync();
            RefreshMenu();
        });
        // After the check has begun (Fire runs to its first wait), so Restart to update is greyed while it runs.
        RefreshMenu();
    }

    private async Task<UpdateCheckOutcome> CheckOnceAsync()
    {
        try { return await updates.CheckAsync(); }
        catch (Exception e)
        {
            log.Write("The update check failed: " + e.GetType().Name + ".");
            return UpdateCheckOutcome.Failed;
        }
    }

    /// <summary>
    /// Check for updates (docs/SPEC.md 4.35): the same check at once, or the one under way, then what it found in words
    /// (<see cref="UpdateRules.CheckWords"/>). Greyed while its answer is awaited, so a press is answered once.
    /// </summary>
    public void CheckForUpdatesPressed()
    {
        if (Busy || Leaving || checkPressed || !updates.Checks) return;
        checkPressed = true;
        lastUpdateCheck = Now;
        Fire(async () =>
        {
            UpdateCheckOutcome outcome;
            try { outcome = await CheckOnceAsync(); }
            finally
            {
                checkPressed = false;
                RefreshMenu();
            }
            if (exiting) return;
            if (UpdateRules.CheckWords(outcome) is { } words)
                Notify(string.Format(CultureInfo.InvariantCulture, words, displayName));
        });
        // After the check has begun: the entry and Restart to update are greyed while it runs.
        RefreshMenu();
    }

    /// <summary>
    /// Hourly: logs pruned once a day, a reset file that could not be deleted tried again, a backup when one is due, the
    /// daily update check.
    /// </summary>
    public void Housekeep()
    {
        if (exiting) return;
        if (Today != prunedOn)
        {
            prunedOn = Today;
            log.Prune();
        }
        if (resetFilesLeft && !resetInProgress) DeleteResetFiles();
        BackUpIfDue();
        var now = Now;
        // Not while Quit or Restart to update waits: a newer update fetched under it would be passed over.
        if (pendingExit == PendingExit.None && (now - lastUpdateCheck >= UpdateCheckInterval || now < lastUpdateCheck))
            CheckForUpdates();
    }

    private void SetState(ServerState next)
    {
        state = next;
        if (closed) return;
        var (look, text) = next switch
        {
            ServerState.Upgrading => (TrayLook.Upgrading, TrayWords.Upgrading),
            ServerState.Stopped => (TrayLook.Stopped, string.Format(CultureInfo.InvariantCulture, TrayWords.Stopped, displayName)),
            _ => (TrayLook.Running, displayName),
        };
        desktop.ShowIcon(look, text);
        RefreshMenu();
    }

    /// <summary>Works out what the menu shows and draws it; the shell calls it as the menu opens too.</summary>
    public void RefreshMenu()
    {
        if (closed) return;
        var settings = Settings();
        var idle = !Busy && !Leaving;
        var menu = new MenuState(
            StartAgainVisible: state == ServerState.Stopped,
            StartAgainEnabled: idle,
            RestartToUpdateVisible: updates.IsReady,
            // Greyed while a check runs: a newer update may be on its way, and the older one must not be applied under it.
            RestartToUpdateEnabled: !updates.IsChecking,
            LastBackupFailedVisible: settings.LastBackupFailed,
            CheckForUpdatesVisible: updates.Checks,
            CheckForUpdatesEnabled: idle && !checkPressed,
            ResetPasswordEnabled: idle && MayReset,
            BackupFolderEnabled: idle,
            BackupFolderText: settings.BackupFolder is null ? TrayWords.BackupNotSet : TrayWords.BackupFolder,
            BackupFolderToolTip: settings.BackupFolder);
        Menu = menu;
        desktop.Draw(menu);
    }

    private void Notify(string text)
    {
        if (closed) return;
        desktop.Notify(text);
    }

    /// <summary>The settings file; when it cannot be read, the last settings that were (logged by type name).</summary>
    private DesktopSettings Settings()
    {
        try
        {
            return lastSettings = settingsFile.Read();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log.Write("The tray's settings could not be read: " + e.GetType().Name + ".");
            return lastSettings;
        }
    }

    private void UpdateSettings(Func<DesktopSettings, DesktopSettings> change)
    {
        try { lastSettings = settingsFile.Update(change); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log.Write("The tray's settings could not be saved: " + e.GetType().Name + ".");
        }
    }

    /// <summary>Shows one of the tray's modal questions, counted in <see cref="Busy"/> while it is open.</summary>
    private T Modal<T>(Func<T> show)
    {
        dialogsOpen++;
        RefreshMenu();
        try { return show(); }
        finally
        {
            dialogsOpen--;
            RefreshMenu();
        }
    }

    /// <summary>
    /// Every post to the tray's thread goes through here: nothing once the tray has closed, and a thread already gone is
    /// ignored.
    /// </summary>
    private void Post(Action action)
    {
        if (closed) return;
        try
        {
            thread.Post(() =>
            {
                if (!closed) action();
            });
        }
        catch (InvalidOperationException) { }
    }

    /// <summary>The server's process handle, when the tray is disposed (the process itself is stopped by its input closing).</summary>
    public void Dispose() => server?.Dispose();

    /// <summary>Runs work started from an event; an unexpected failure is logged by type name and then ends the tray.</summary>
    private async void Fire(Func<Task> work)
    {
        try
        {
            await work();
        }
        catch (Exception e)
        {
            log.Write("Unexpected error: " + e.GetType().Name + ".");
            throw;
        }
    }
}
