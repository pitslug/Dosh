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
/// Everything here runs on the tray's one thread; a server's exit, the quit event and a backup's end are posted to it.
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

    private static readonly TimeSpan Housekeeping = TimeSpan.FromHours(1);
    private static readonly TimeSpan UpdateCheckInterval = TimeSpan.FromHours(24);
    private static readonly TimeSpan FailureNoticeInterval = TimeSpan.FromHours(24);

    private readonly Arguments arguments;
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
    private readonly ToolStripMenuItem openItem, backUpNowItem, backupFolderItem, lastFailedItem, startAtSignInItem,
        resetItem, logsItem, startAgainItem, restartToUpdateItem, quitItem;
    private readonly System.Windows.Forms.Timer housekeeping = new() { Interval = (int)Housekeeping.TotalMilliseconds };

    private ServerProcess? server;
    private ServerState state = ServerState.Idle;
    private bool openBrowserWhenUp;
    private bool quitRequested;
    private bool exiting;
    private bool closed;
    private bool resetInProgress;
    private bool backupRunning;
    private bool askedAboutBackups;
    private DateTimeOffset? lastFailureNotice;
    private DateTime prunedOn = DateTime.Today;
    private DateTimeOffset lastUpdateCheck = DateTimeOffset.MinValue;

    public TrayApp(Arguments arguments, TrayPaths paths, string displayName, TrayLog log, EventWaitHandle quitEvent,
        IUpdates updates)
    {
        this.arguments = arguments;
        this.paths = paths;
        this.displayName = displayName;
        this.log = log;
        this.updates = updates;
        backups = new BackupRunner(paths.DatabaseFile, log);
        ui = SynchronizationContext.Current ?? throw new InvalidOperationException("The tray needs its thread's context.");
        openBrowserWhenUp = !arguments.StartedAtSignIn;

        openItem = new ToolStripMenuItem(TrayWords.Open, null, (_, _) => Open()) { Font = new Font(menu.Font, FontStyle.Bold) };
        backUpNowItem = new ToolStripMenuItem(TrayWords.BackUpNow, null, (_, _) => Fire(() => BackUpAsync(asked: true)));
        backupFolderItem = new ToolStripMenuItem(TrayWords.BackupFolder, null, (_, _) => ChooseBackupFolder());
        lastFailedItem = new ToolStripMenuItem(TrayWords.LastBackupFailed) { Enabled = false };
        startAtSignInItem = new ToolStripMenuItem(TrayWords.StartAtSignIn, null, (_, _) => ToggleStartAtSignIn());
        resetItem = new ToolStripMenuItem(TrayWords.ResetPassword, null, (_, _) => Fire(ResetAsync));
        logsItem = new ToolStripMenuItem(TrayWords.OpenLogsFolder, null, (_, _) => OpenLogsFolder());
        startAgainItem = new ToolStripMenuItem(TrayWords.StartAgain, null, (_, _) => StartAgain());
        restartToUpdateItem = new ToolStripMenuItem(TrayWords.RestartToUpdate, null, (_, _) => Fire(RestartToUpdateAsync));
        quitItem = new ToolStripMenuItem(TrayWords.Quit, null, (_, _) => Quit());
        // 4.34's order; Last backup failed sits under the backup entries, Start again under Open while stopped.
        menu.Items.AddRange([openItem, startAgainItem, backUpNowItem, backupFolderItem, lastFailedItem, startAtSignInItem,
            resetItem, logsItem, restartToUpdateItem, quitItem]);
        menu.Opening += (_, _) => RefreshMenu();

        icons = new TrayIcons(paths.ServerFolder);
        icon = new NotifyIcon { Icon = icons.Running, Text = displayName, ContextMenuStrip = menu, Visible = true };
        icon.DoubleClick += (_, _) => Open();

        updates.Ready += () => ui.Post(_ => OnUpdateReady(), null);

        quitWait = ThreadPool.RegisterWaitForSingleObject(quitEvent, (_, _) => ui.Post(_ =>
        {
            log.Write("The quit event was signalled.");
            Quit();
        }, null), null, Timeout.Infinite, executeOnlyOnce: false);

        SystemEvents.SessionEnding += OnSessionEnding;
        housekeeping.Tick += (_, _) => Housekeep();
        housekeeping.Start();

        RefreshMenu();
        ui.Post(_ => Fire(StartAndFollowAsync), null);
        ui.Post(_ => CheckForUpdates(), null);
    }

    // ---- The server -------------------------------------------------------------------------------------------------

    /// <summary>Starts the server and, once it answers, does what follows an answer.</summary>
    private async Task StartAndFollowAsync()
    {
        if (await StartServerAsync(reset: null)) AfterUp();
    }

    /// <summary>
    /// Chooses the port (asking when it is taken), starts the server and waits for it to answer. True when it answered;
    /// false when it ended first, could not start, or the person closed the port question.
    /// </summary>
    private async Task<bool> StartServerAsync(ResetPaths? reset)
    {
        if (exiting || server is { HasExited: false }) return false;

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
            var choice = PortDialog.Ask(displayName, shown, OpenLogsFolder);
            // A quit while the question was open (the uninstall's event) closed it: nothing more to do.
            if (exiting || quitRequested) return false;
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
        if (exiting || quitRequested) return false;

        ServerProcess run;
        try
        {
            run = ServerProcess.Start(paths.ServerExe, ServerEnvironment.For(paths.DataFolder, port,
                Environment.GetEnvironmentVariable, reset), paths.LogsFolder, (r, code) => ui.Post(_ => OnExitedOnItsOwn(r, code), null));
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
        if (quitRequested)
        {
            Fire(FinishQuitAsync);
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
        if (quitRequested)
        {
            Fire(FinishQuitAsync);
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
        var finished = await Task.Run(run.Stop);
        log.Write(finished ? "The server stopped." : "The server did not stop within 15 seconds and was ended.");
        if (server == run) server = null;
        run.Dispose();
        SetState(ServerState.Idle);
    }

    private void StartAgain()
    {
        if (state != ServerState.Stopped || exiting) return;
        log.Write("Start again.");
        SetState(ServerState.Idle);
        Fire(StartAndFollowAsync);
    }

    // ---- Quitting ---------------------------------------------------------------------------------------------------

    private void Quit()
    {
        if (exiting) return;
        quitRequested = true;
        log.Write("Quit.");
        if (state is ServerState.Starting or ServerState.Upgrading && server is { HasExited: false })
        {
            // Never cut a migration short: wait for the answer, then stop (AfterUp, or the reset, finishes the quit).
            Notify(string.Format(CultureInfo.InvariantCulture, TrayWords.UpgradingQuit, displayName));
            return;
        }
        // A reset between its steps checks for a quit after each one.
        if (resetInProgress) return;
        Fire(FinishQuitAsync);
    }

    private async Task FinishQuitAsync()
    {
        if (exiting) return;
        exiting = true;
        if (server is { } run)
        {
            SetState(ServerState.Stopping);
            var finished = await Task.Run(run.Stop);
            log.Write(finished ? "The server stopped." : "The server did not stop within 15 seconds and was ended.");
        }
        DeleteResetFiles();
        CloseTray();
        if (updates.IsReady)
        {
            log.Write("Applying the update.");
            updates.ApplyAndExit();
        }
    }

    private async Task RestartToUpdateAsync()
    {
        if (exiting || !updates.IsReady) return;
        exiting = true;
        log.Write("Restart to update.");
        if (server is { } run) await Task.Run(run.Stop);
        DeleteResetFiles();
        CloseTray();
        updates.ApplyAndRestart();
    }

    /// <summary>
    /// Windows signing out or shutting down: stop the server here and now (Windows waits for this handler), never apply
    /// an update.
    /// </summary>
    private void OnSessionEnding(object? sender, SessionEndingEventArgs e) => ui.Send(_ =>
    {
        if (exiting) return;
        exiting = true;
        log.Write("Windows is signing out or shutting down.");
        if (server is { } run)
        {
            var finished = run.Stop();
            log.Write(finished ? "The server stopped." : "The server did not stop within 15 seconds and was ended.");
        }
        DeleteResetFiles();
        CloseTray();
    }, null);

    private void CloseTray()
    {
        closed = true;
        housekeeping.Stop();
        icon.Visible = false;
        ExitThread();
    }

    // ---- Reset password ---------------------------------------------------------------------------------------------

    /// <summary>
    /// Reset password (docs/SPEC.md 4.34): the request file written, the server started once with it, the outcome read,
    /// both files deleted as soon as the server is up, and the server started again without them.
    /// </summary>
    private async Task ResetAsync()
    {
        if (resetInProgress || exiting || quitRequested || state is not (ServerState.Running or ServerState.Stopped)) return;
        if (ResetDialog.Ask(displayName) is not { } request) return;
        if (resetInProgress || exiting || quitRequested || state is not (ServerState.Running or ServerState.Stopped)) return;

        resetInProgress = true;
        var files = new ResetPaths(Path.Combine(paths.ConfigFolder, ResetRequest.RequestFileName),
            Path.Combine(paths.ConfigFolder, ResetRequest.OutcomeFileName));
        string? outcome = null;
        try
        {
            DeleteResetFiles();
            request.WriteTo(files.RequestFile, ResetRequest.NewNonce());
            log.Write("A password reset was asked for.");
            await StopServerAsync();
            if (!quitRequested && !exiting)
            {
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
        log.Write("The password reset's outcome: " + OutcomeForLog(outcome) + ".");

        await StopServerAsync();
        resetInProgress = false;
        if (exiting) return;
        if (quitRequested)
        {
            await FinishQuitAsync();
            return;
        }

        var restart = StartAndFollowAsync();
        MessageBox.Show(ResetRequest.OutcomeWords(outcome, request.Username), displayName, MessageBoxButtons.OK,
            MessageBoxIcon.Information, MessageBoxDefaultButton.Button1, MessageBoxOptions.DefaultDesktopOnly);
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

    private void DeleteResetFiles()
    {
        foreach (var file in Leftovers.ToDelete(paths.ConfigFolder))
        {
            try { File.Delete(file); }
            catch (IOException e) { log.Write("A password reset file could not be deleted: " + e.GetType().Name + "."); }
            catch (UnauthorizedAccessException e) { log.Write("A password reset file could not be deleted: " + e.GetType().Name + "."); }
        }
    }

    // ---- Backups ----------------------------------------------------------------------------------------------------

    /// <summary>The first start's question; Not now asks nothing again.</summary>
    private void AskAboutBackupsOnce()
    {
        if (askedAboutBackups || Settings().FirstStartDone) return;
        askedAboutBackups = true;
        var choice = Question.Ask(displayName, TrayWords.BackupAsk, [TrayWords.ChooseFolder, TrayWords.NotNow]);
        UpdateSettings(s => s with { FirstStartDone = true });
        if (choice == 0 && !exiting) ChooseBackupFolder();
    }

    private void ChooseBackupFolder()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = displayName + ": " + TrayWords.BackupFolder.TrimEnd('…'),
            UseDescriptionForTitle = true,
            ShowNewFolderButton = true,
        };
        if (Settings().BackupFolder is { } current) dialog.InitialDirectory = current;
        if (dialog.ShowDialog() != DialogResult.OK || exiting || !Path.IsPathFullyQualified(dialog.SelectedPath)) return;
        UpdateSettings(s => s with { BackupFolder = dialog.SelectedPath });
        log.Write("A backup folder was chosen.");
        RefreshMenu();
        BackUpIfDue();
    }

    private void BackUpIfDue()
    {
        var settings = Settings();
        if (state != ServerState.Running || settings.BackupFolder is null) return;
        if (!Backups.IsDue(settings.LastBackupAt, DateTimeOffset.Now)) return;
        Fire(() => BackUpAsync(asked: false));
    }

    /// <summary>
    /// Takes a copy, only while the server has answered (never during a migration). A failure is one notification a day,
    /// or at once when the person asked for the copy, and the menu says so until a copy succeeds.
    /// </summary>
    private async Task BackUpAsync(bool asked)
    {
        if (backupRunning || state != ServerState.Running) return;
        var settings = Settings();
        if (settings.BackupFolder is not { } folder || settings.InstallId is not { } id) return;

        backupRunning = true;
        try
        {
            var saved = await Task.Run(() => backups.Run(folder, id));
            var now = DateTimeOffset.Now;
            UpdateSettings(s => saved ? s with { LastBackupAt = now, LastBackupFailed = false } : s with { LastBackupFailed = true });
            if (!saved && (asked || lastFailureNotice is not { } last || now - last >= FailureNoticeInterval || now < last))
            {
                lastFailureNotice = now;
                Notify(TrayWords.BackupFailedNotice);
            }
        }
        finally
        {
            backupRunning = false;
            RefreshMenu();
        }
    }

    // ---- Menu, icon and the rest ------------------------------------------------------------------------------------

    private void Open()
    {
        if (Settings().Port is { } port) Program.OpenBrowser(port);
    }

    private void OpenLogsFolder()
    {
        try
        {
            using var _ = Process.Start(new ProcessStartInfo(paths.LogsFolder) { UseShellExecute = true });
        }
        catch (Win32Exception e) { log.Write("The logs folder could not be opened: " + e.GetType().Name + "."); }
    }

    private void ToggleStartAtSignIn()
    {
        try
        {
            var on = !StartAtSignIn.IsOn();
            StartAtSignIn.Set(on, StartAtSignIn.CommandFor(Environment.ProcessPath ?? Application.ExecutablePath,
                arguments.ServerExe, arguments.DataFolder));
            log.Write(on ? "Start at sign-in switched on." : "Start at sign-in switched off.");
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            log.Write("Start at sign-in could not be changed: " + e.GetType().Name + ".");
        }
        RefreshMenu();
    }

    private void OnUpdateReady()
    {
        if (exiting) return;
        log.Write("An update is ready.");
        Notify(string.Format(CultureInfo.InvariantCulture, TrayWords.UpdateReady, displayName));
        RefreshMenu();
    }

    private void CheckForUpdates()
    {
        lastUpdateCheck = DateTimeOffset.Now;
        Fire(updates.CheckAsync);
    }

    /// <summary>Hourly: yesterday's logs pruned once a day, a backup when one is due, the daily update check.</summary>
    private void Housekeep()
    {
        if (exiting) return;
        if (DateTime.Today != prunedOn)
        {
            prunedOn = DateTime.Today;
            log.Prune();
        }
        BackUpIfDue();
        var now = DateTimeOffset.Now;
        if (now - lastUpdateCheck >= UpdateCheckInterval || now < lastUpdateCheck) CheckForUpdates();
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
        var running = state == ServerState.Running && !exiting;
        backUpNowItem.Enabled = running && settings.BackupFolder is not null && !backupRunning;
        backupFolderItem.Text = settings.BackupFolder is null ? TrayWords.BackupNotSet : TrayWords.BackupFolder;
        backupFolderItem.ToolTipText = settings.BackupFolder;
        lastFailedItem.Visible = settings.LastBackupFailed;
        startAtSignInItem.Checked = StartAtSignInIsOn();
        resetItem.Enabled = !resetInProgress && !quitRequested && state is ServerState.Running or ServerState.Stopped;
        startAgainItem.Visible = state == ServerState.Stopped;
        restartToUpdateItem.Visible = updates.IsReady;
    }

    private static bool StartAtSignInIsOn()
    {
        try { return StartAtSignIn.IsOn(); }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException) { return false; }
    }

    private void Notify(string text)
    {
        if (closed) return;
        icon.ShowBalloonTip(10_000, displayName, text, ToolTipIcon.None);
    }

    private DesktopSettings Settings() => DesktopSettingsFile.Read(paths.SettingsFile);

    private void UpdateSettings(Func<DesktopSettings, DesktopSettings> change)
    {
        try { DesktopSettingsFile.Update(paths.SettingsFile, change); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log.Write("The tray's settings could not be saved: " + e.GetType().Name + ".");
        }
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
            SystemEvents.SessionEnding -= OnSessionEnding;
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
