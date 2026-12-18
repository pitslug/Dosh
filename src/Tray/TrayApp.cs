using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Budgeting.Tray.Rules;
using Microsoft.Win32;

namespace Budgeting.Tray;

/// <summary>
/// The tray (docs/SPEC.md 4.34): the icon and its menu, the server's runs, backups, the password reset, and quitting.
/// Everything here runs on the tray's one thread; a server's exit, the quit event and a backup's end are posted to it
/// through <see cref="Post"/>.
/// </summary>
internal sealed class TrayApp : ApplicationContext
{
    private enum ServerState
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

    /// <summary>What the tray does once the server may be stopped: nothing yet, quit, or restart to update.</summary>
    private enum PendingExit { None, Quit, RestartToUpdate }

    private static readonly TimeSpan Housekeeping = TimeSpan.FromHours(1);
    private static readonly TimeSpan UpdateCheckInterval = TimeSpan.FromHours(24);

    private readonly TrayPaths paths;
    private readonly string displayName;
    private readonly TrayLog log;
    private readonly IUpdates updates;
    private readonly BackupRunner backups;
    private readonly RestartLimiter restarts = new(TimeProvider.System);
    private readonly SynchronizationContext ui;
    private readonly RegisteredWaitHandle quitWait;
    private readonly TrayIcons icons;
    private readonly NotifyIcon icon;
    private readonly ContextMenuStrip menu = new();
    private readonly ToolStripMenuItem openItem, startAgainItem, restartToUpdateItem, lastFailedItem, moreItem, quitItem,
        checkItem, resetItem, backupFolderItem, logsItem;
    private readonly System.Windows.Forms.Timer housekeeping = new() { Interval = (int)Housekeeping.TotalMilliseconds };

    private ServerProcess? server;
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
    private int dialogsOpen;
    private DesktopSettings lastSettings = DesktopSettings.Empty;
    private DateTimeOffset? lastFailureNotice;
    private DateTime prunedOn = DateTime.Today;
    private DateTimeOffset lastUpdateCheck = DateTimeOffset.MinValue;

    public TrayApp(Arguments arguments, TrayPaths paths, string displayName, TrayLog log, EventWaitHandle quitEvent,
        IUpdates updates)
    {
        this.paths = paths;
        this.displayName = displayName;
        this.log = log;
        this.updates = updates;
        backups = new BackupRunner(paths.DatabaseFile, log);
        ui = SynchronizationContext.Current ?? throw new InvalidOperationException("The tray needs its thread's context.");
        openBrowserWhenUp = !arguments.StartedAtSignIn;

        openItem = new ToolStripMenuItem(TrayWords.Open, null, (_, _) => Open()) { Font = new Font(menu.Font, FontStyle.Bold) };
        startAgainItem = new ToolStripMenuItem(TrayWords.StartAgain, null, (_, _) => StartAgain());
        restartToUpdateItem = new ToolStripMenuItem(TrayWords.RestartToUpdate, null, (_, _) => RestartToUpdate());
        lastFailedItem = new ToolStripMenuItem(TrayWords.LastBackupFailed) { Enabled = false };
        moreItem = new ToolStripMenuItem(TrayWords.More);
        quitItem = new ToolStripMenuItem(TrayWords.Quit, null, (_, _) => Quit());
        checkItem = new ToolStripMenuItem(TrayWords.CheckForUpdates, null, (_, _) => CheckForUpdatesPressed());
        resetItem = new ToolStripMenuItem(TrayWords.ResetPassword, null, (_, _) => Fire(ResetAsync));
        backupFolderItem = new ToolStripMenuItem(TrayWords.BackupFolder, null, (_, _) => BackupFolderPressed());
        logsItem = new ToolStripMenuItem(TrayWords.OpenLogsFolder, null, (_, _) => OpenLogsFolder());
        // 4.34's order: what a day needs at the top, Start again under Open while stopped, Last backup failed above More;
        // the rest under More.
        moreItem.DropDownItems.AddRange([checkItem, resetItem, backupFolderItem, logsItem]);
        menu.Items.AddRange([openItem, startAgainItem, restartToUpdateItem, lastFailedItem, moreItem, quitItem]);
        menu.Opening += (_, _) => RefreshMenu();
        moreItem.DropDownOpening += (_, _) => RefreshMenu();

        icons = new TrayIcons(paths.ServerFolder);
        icon = new NotifyIcon { Icon = icons.Running, Text = displayName, ContextMenuStrip = menu, Visible = true };
        icon.DoubleClick += (_, _) => Open();

        updates.Ready += () => Post(OnUpdateReady);

        quitWait = ThreadPool.RegisterWaitForSingleObject(quitEvent, (_, _) => Post(() =>
        {
            log.Write("The quit event was signalled.");
            // The uninstall asks this: a ready update is never applied on the way out of an uninstall.
            applyOnQuit = false;
            Quit();
        }), null, Timeout.Infinite, executeOnlyOnce: false);

        // Only a session that is really ending: SessionEnding can still be cancelled by another program (SPEC 4.34).
        SystemEvents.SessionEnded += OnSessionEnded;
        housekeeping.Tick += (_, _) => Housekeep();
        housekeeping.Start();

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
        if (exiting || pendingExit != PendingExit.None || server is { HasExited: false }) return false;

        int port;
        while (true)
        {
            if (ChoosePort() is { } chosen && PortIsFree(chosen))
            {
                port = chosen;
                break;
            }
            var shown = Settings().Port ?? Ports.First;
            log.Write("Port " + shown.ToString(CultureInfo.InvariantCulture) + " is taken.");
            var choice = Modal(() => PortDialog.Ask(displayName, shown, OpenLogsFolder));
            // A quit while the question was open closed it: nothing more to do here.
            if (exiting || pendingExit != PendingExit.None) return false;
            switch (choice)
            {
                case PortChoice.Retry:
                    continue;
                case PortChoice.UseAnotherPort:
                    if (Ports.NextFree(shown, PortIsFree) is { } next)
                    {
                        UpdateSettings(s => s with { Port = next });
                        log.Write("Port " + next.ToString(CultureInfo.InvariantCulture) + " chosen instead.");
                    }
                    continue;
                default:
                    SetState(ServerState.Stopped);
                    return false;
            }
        }

        ServerProcess run;
        try
        {
            run = ServerProcess.Start(paths.ServerExe, ServerEnvironment.For(paths.DataFolder, port,
                Environment.GetEnvironmentVariable, reset), paths.LogsFolder, (r, code) => Post(() => OnExitedOnItsOwn(r, code)));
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

        var answered = await run.WaitForHealthAsync(port, () =>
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
        if (Ports.FirstFree(PortIsFree) is not { } first) return null;
        UpdateSettings(s => s.Port is null ? s with { Port = first } : s);
        log.Write("Port " + first.ToString(CultureInfo.InvariantCulture) + " chosen.");
        return Settings().Port;
    }

    private static bool PortIsFree(int port)
    {
        try
        {
            var listener = new TcpListener(IPAddress.Loopback, port) { ExclusiveAddressUse = true };
            listener.Start();
            listener.Stop();
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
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
            log.Write("Opening the browser.");
            Program.OpenBrowser(Settings().Port ?? Ports.First);
        }
        AskAboutBackupsOnce();
        BackUpIfDue();
    }

    private void OnExitedOnItsOwn(ServerProcess run, int code)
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
        LogStop(await Task.Run(() => run.Stop(ServerStops.QuitWait)), ServerStops.QuitWait);
        if (server == run) server = null;
        run.Dispose();
        SetState(ServerState.Idle);
    }

    private void LogStop(bool finished, TimeSpan wait) => log.Write(finished
        ? "The server stopped."
        : "The server did not stop within " + ((int)wait.TotalSeconds).ToString(CultureInfo.InvariantCulture) + " seconds and was ended.");

    private void StartAgain()
    {
        if (state != ServerState.Stopped || exiting || pendingExit != PendingExit.None || Busy) return;
        log.Write("Start again.");
        SetState(ServerState.Idle);
        Fire(StartAndFollowAsync);
    }

    // ---- Quitting and restarting to update ----------------------------------------------------------------------------

    /// <summary>True while the server has been started and has not answered: it may be migrating and is never stopped.</summary>
    private bool WaitingForAnswer => state is ServerState.Starting or ServerState.Upgrading && server is { HasExited: false };

    private void Quit()
    {
        if (exiting)
        {
            // Honoured if Restart to update then fails to start the updater: the tray quits instead of staying.
            quitWhileExiting = true;
            return;
        }
        pendingExit = PendingExit.Quit;
        log.Write("Quit.");
        // A question of the tray's own (the port question of a start or a reset, the reset dialog) answers as closed.
        OpenDialogs.CloseAll();
        if (WaitingForAnswer)
        {
            // Never cut a migration short: AfterUp, or the reset, finishes the quit once the server answers.
            Notify(string.Format(CultureInfo.InvariantCulture, TrayWords.UpgradingQuit, displayName));
            return;
        }
        // A reset between its steps finishes the quit after its next one.
        if (resetInProgress) return;
        Post(() => Fire(FinishPendingAsync));
    }

    private void RestartToUpdate()
    {
        if (exiting || pendingExit != PendingExit.None || !updates.IsReady || updates.IsChecking) return;
        pendingExit = PendingExit.RestartToUpdate;
        log.Write("Restart to update.");
        OpenDialogs.CloseAll();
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
            LogStop(await Task.Run(() => run.Stop(ServerStops.QuitWait)), ServerStops.QuitWait);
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
    /// Windows signing out or shutting down, once the session is really ending (SPEC 4.34): close the server's input and
    /// wait as long as Windows allows a program without a window, then end it. Never applies an update.
    /// </summary>
    private void OnSessionEnded(object? sender, SessionEndedEventArgs e) => RunOnUi(() =>
    {
        if (exiting) return;
        exiting = true;
        log.Write("Windows is signing out or shutting down.");
        if (server is { } run) LogStop(run.Stop(ServerStops.SessionEndWait), ServerStops.SessionEndWait);
        DeleteResetFiles();
        CloseTray();
    });

    private void CloseTray()
    {
        closed = true;
        quitWait.Unregister(null);
        housekeeping.Stop();
        icon.Visible = false;
        ExitThread();
    }

    // ---- Reset password ---------------------------------------------------------------------------------------------

    private bool MayReset => !exiting && pendingExit == PendingExit.None && !ServerBusy
        && state is ServerState.Running or ServerState.Stopped;

    /// <summary>
    /// Reset password (docs/SPEC.md 4.34): the old server stopped, the request file written, the server started once with
    /// it, the outcome read, both files deleted as soon as the server is up, and the server started again without them.
    /// </summary>
    private async Task ResetAsync()
    {
        if (Busy || !MayReset) return;
        // Judged again on OK: a crash's restart or a quit may have come while the dialog was open.
        var request = Modal(() => ResetDialog.Ask(displayName,
            () => MayReset ? null : string.Format(CultureInfo.InvariantCulture, TrayWords.Busy, displayName)));
        if (request is null || !MayReset) return;

        resetInProgress = true;
        RefreshMenu();
        var files = new ResetPaths(Path.Combine(paths.ConfigFolder, ResetRequest.RequestFileName),
            Path.Combine(paths.ConfigFolder, ResetRequest.OutcomeFileName));
        string? outcome = null;
        try
        {
            await StopServerAsync();
            if (pendingExit == PendingExit.None && !exiting)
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
        Modal(() => MessageBox.Show(words, displayName, MessageBoxButtons.OK, MessageBoxIcon.Information));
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
        "applied" or "unknown_user" or "invalid" or "missing" or "already_applied" => outcome.Trim(),
        _ => "unreadable",
    };

    /// <summary>Deletes both reset files; one that cannot be deleted is tried again every hour until it goes.</summary>
    private void DeleteResetFiles()
    {
        var left = false;
        foreach (var file in Leftovers.ToDelete(paths.ConfigFolder))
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
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var suggested = Backups.DefaultFolder(documents);
        if (suggested is null)
        {
            var choice = Modal(() => Question.Ask(displayName, TrayWords.BackupAsk, [TrayWords.ChooseFolder, TrayWords.NotNow]));
            if (exiting) return;
            UpdateSettings(s => s with { FirstStartDone = true });
            if (choice == 0) ChooseBackupFolder(null);
            return;
        }

        var question = string.Format(TrayWords.BackupAskDefault, InstallIds.DefaultBackupFolderShown);
        var answer = Modal(() => Question.Ask(displayName, question, [TrayWords.UseThisFolder, TrayWords.ChooseAnother, TrayWords.NotNow]));
        if (exiting) return;
        UpdateSettings(s => s with { FirstStartDone = true });
        if (answer == 0) UseBackupFolder(suggested, documents);
        else if (answer == 1) ChooseBackupFolder(documents);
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

    private void BackupFolderPressed()
    {
        if (Busy || exiting || pendingExit != PendingExit.None) return;
        ChooseBackupFolder(null);
    }

    /// <summary>The folder picker, at the folder set now, else at <paramref name="startAt"/> when given.</summary>
    private void ChooseBackupFolder(string? startAt)
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = displayName + ": " + TrayWords.BackupFolder.TrimEnd('…'),
            UseDescriptionForTitle = true,
            ShowNewFolderButton = true,
        };
        if (Settings().BackupFolder is { } current) dialog.InitialDirectory = current;
        else if (startAt is not null) dialog.InitialDirectory = startAt;
        var answer = Modal(dialog.ShowDialog);
        if (answer != DialogResult.OK || exiting || !Path.IsPathFullyQualified(dialog.SelectedPath)) return;
        SetBackupFolder(dialog.SelectedPath);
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
        if (!Backups.CopiesNow(copyAsked, settings.LastBackupAt, DateTimeOffset.Now)) return;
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
            var saved = await Task.Run(() => backups.Run(folder, id));
            var now = DateTimeOffset.Now;
            UpdateSettings(s => saved ? s with { LastBackupAt = now, LastBackupFailed = false } : s with { LastBackupFailed = true });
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
    private void Open()
    {
        if (exiting) return;
        switch (state)
        {
            case ServerState.Running:
                if (Settings().Port is { } port) Program.OpenBrowser(port);
                break;
            case ServerState.Stopped:
                break;
            default:
                openBrowserWhenUp = true;
                break;
        }
    }

    private void OpenLogsFolder()
    {
        try
        {
            using var _ = Process.Start(new ProcessStartInfo(paths.LogsFolder) { UseShellExecute = true });
        }
        catch (Win32Exception e) { log.Write("The logs folder could not be opened: " + e.GetType().Name + "."); }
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
        lastUpdateCheck = DateTimeOffset.Now;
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
    private void CheckForUpdatesPressed()
    {
        if (Busy || exiting || pendingExit != PendingExit.None || checkPressed || !updates.Checks) return;
        checkPressed = true;
        lastUpdateCheck = DateTimeOffset.Now;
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
    private void Housekeep()
    {
        if (exiting) return;
        if (DateTime.Today != prunedOn)
        {
            prunedOn = DateTime.Today;
            log.Prune();
        }
        if (resetFilesLeft && !resetInProgress) DeleteResetFiles();
        BackUpIfDue();
        var now = DateTimeOffset.Now;
        // Not while Quit or Restart to update waits: a newer update fetched under it would be passed over.
        if (pendingExit == PendingExit.None && (now - lastUpdateCheck >= UpdateCheckInterval || now < lastUpdateCheck))
            CheckForUpdates();
    }

    private void SetState(ServerState next)
    {
        state = next;
        if (closed) return;
        (icon.Icon, icon.Text) = next switch
        {
            ServerState.Upgrading => (icons.Upgrading, TrayWords.Upgrading),
            ServerState.Stopped => (icons.Stopped, string.Format(CultureInfo.InvariantCulture, TrayWords.Stopped, displayName)),
            _ => (icons.Running, displayName),
        };
        RefreshMenu();
    }

    private void RefreshMenu()
    {
        if (closed) return;
        var settings = Settings();
        var idle = !Busy && !exiting && pendingExit == PendingExit.None;
        backupFolderItem.Enabled = idle;
        backupFolderItem.Text = settings.BackupFolder is null ? TrayWords.BackupNotSet : TrayWords.BackupFolder;
        backupFolderItem.ToolTipText = settings.BackupFolder;
        lastFailedItem.Visible = settings.LastBackupFailed;
        resetItem.Enabled = idle && MayReset;
        checkItem.Visible = updates.Checks;
        checkItem.Enabled = idle && !checkPressed;
        startAgainItem.Visible = state == ServerState.Stopped;
        startAgainItem.Enabled = idle;
        restartToUpdateItem.Visible = updates.IsReady;
        // Greyed while a check runs: a newer update may be on its way, and the older one must not be applied under it.
        restartToUpdateItem.Enabled = !updates.IsChecking;
    }

    private void Notify(string text)
    {
        if (closed) return;
        icon.ShowBalloonTip(10_000, displayName, text, ToolTipIcon.None);
    }

    /// <summary>The settings file; when it cannot be read, the last settings that were (logged by type name).</summary>
    private DesktopSettings Settings()
    {
        try
        {
            return lastSettings = DesktopSettingsFile.Read(paths.SettingsFile);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log.Write("The tray's settings could not be read: " + e.GetType().Name + ".");
            return lastSettings;
        }
    }

    private void UpdateSettings(Func<DesktopSettings, DesktopSettings> change)
    {
        try { lastSettings = DesktopSettingsFile.Update(paths.SettingsFile, change); }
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
    /// Every post to the tray's thread goes through here: nothing once the tray has closed, and a context already gone
    /// is ignored.
    /// </summary>
    private void Post(Action action)
    {
        if (closed) return;
        try
        {
            ui.Post(_ =>
            {
                if (!closed) action();
            }, null);
        }
        catch (InvalidOperationException) { }
    }

    /// <summary>Runs <paramref name="action"/> on the tray's thread and waits for it (Windows waits on the caller).</summary>
    private void RunOnUi(Action action)
    {
        if (closed) return;
        if (SynchronizationContext.Current == ui)
        {
            action();
            return;
        }
        try { ui.Send(_ => action(), null); }
        catch (InvalidOperationException) { }
    }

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

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            SystemEvents.SessionEnded -= OnSessionEnded;
            quitWait.Unregister(null);
            housekeeping.Dispose();
            icon.Dispose();
            menu.Dispose();
            icons.Dispose();
            server?.Dispose();
        }
        base.Dispose(disposing);
    }
}
