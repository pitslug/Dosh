using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Budgeting.Tray.Rules;
using Microsoft.Win32;

namespace Budgeting.Tray;

/// <summary>
/// The tray's Windows shell (docs/SPEC.md 4.34): the icon and its menu, drawn from <see cref="TrayCore"/>'s
/// <see cref="MenuState"/>, with every press, the quit event, Windows ending the session and the hourly timer handed to the
/// core. Every rule is the core's (Tray.Rules, tested there); this supplies its Windows ports.
/// </summary>
internal sealed class TrayApp : ApplicationContext, ITrayDesktop, ITrayThread
{
    private readonly TrayPaths paths;
    private readonly string displayName;
    private readonly TrayLog log;
    private readonly SynchronizationContext ui;
    private readonly RegisteredWaitHandle quitWait;
    private readonly System.Security.Principal.SecurityIdentifier user;
    // The open event and its wait: given up while the tray leaves, made again if it stays (TakeOpenRequests).
    private EventWaitHandle? openEvent;
    private RegisteredWaitHandle? openWait;
    private readonly RegisteredWaitHandle updateWait;
    private readonly RegisteredWaitHandle checkWait;
    private readonly EventWaitHandle updateAnswered;
    private readonly TrayIcons icons;
    private readonly NotifyIcon icon;
    private readonly ContextMenuStrip menu = new();
    private readonly ToolStripMenuItem openItem, startAgainItem, restartToUpdateItem, lastFailedItem, moreItem, quitItem,
        checkItem, resetItem, backupFolderItem, logsItem;
    private readonly System.Windows.Forms.Timer housekeeping = new() { Interval = (int)TrayCore.HousekeepingInterval.TotalMilliseconds };
    private readonly TrayCore core;
    private volatile bool closed;

    public TrayApp(TrayArguments arguments, TrayPaths paths, string displayName, TrayLog log,
        System.Security.Principal.SecurityIdentifier user, EventWaitHandle quitEvent, EventWaitHandle openEvent, EventWaitHandle updateEvent, EventWaitHandle updateAnswered, string updateEventName, EventWaitHandle checkEvent,
        string checkEventName, IUpdates updates)
    {
        this.paths = paths;
        this.user = user;
        this.openEvent = openEvent;
        this.updateAnswered = updateAnswered;
        this.displayName = displayName;
        this.log = log;
        ui = SynchronizationContext.Current ?? throw new InvalidOperationException("The tray needs its thread's context.");
        // First, so every handler below has it; it calls no port until Start, at the end, once the menu and icon exist.
        core = new TrayCore(new TrayOptions(displayName, paths.DataFolder, arguments.StartedAtSignIn)
        {
            NoBrowser = arguments.NoBrowser,
            UpdateEventName = updateEventName,
            UpdateCheckEventName = checkEventName,
        }, new TrayPorts(
            Server: new ServerLauncher(paths),
            Updates: updates,
            Backups: new BackupRunner(paths.DatabaseFile, log),
            Dialogs: new TrayDialogs(displayName, OpenLogsFolder),
            Desktop: this,
            Settings: new DesktopSettingsStore(paths.SettingsFile),
            Log: log,
            Thread: this,
            Time: TimeProvider.System,
            EnvironmentVariable: Environment.GetEnvironmentVariable));

        openItem = new ToolStripMenuItem(TrayWords.Open, null, (_, _) => core.Open()) { Font = new Font(menu.Font, FontStyle.Bold) };
        startAgainItem = new ToolStripMenuItem(TrayWords.StartAgain, null, (_, _) => core.StartAgain());
        restartToUpdateItem = new ToolStripMenuItem(TrayWords.RestartToUpdate, null, (_, _) => core.RestartToUpdate());
        lastFailedItem = new ToolStripMenuItem(TrayWords.LastBackupFailed) { Enabled = false };
        moreItem = new ToolStripMenuItem(TrayWords.More);
        quitItem = new ToolStripMenuItem(TrayWords.Quit, null, (_, _) => core.Quit());
        checkItem = new ToolStripMenuItem(TrayWords.CheckForUpdates, null, (_, _) => core.CheckForUpdatesPressed());
        resetItem = new ToolStripMenuItem(TrayWords.ResetPassword, null, (_, _) => core.ResetPressed());
        backupFolderItem = new ToolStripMenuItem(TrayWords.BackupFolder, null, (_, _) => core.BackupFolderPressed());
        logsItem = new ToolStripMenuItem(TrayWords.OpenLogsFolder, null, (_, _) => OpenLogsFolder());
        // 4.34's order: what a day needs at the top, Start again under Open while stopped, Last backup failed above More;
        // the rest under More.
        moreItem.DropDownItems.AddRange([checkItem, resetItem, backupFolderItem, logsItem]);
        menu.Items.AddRange([openItem, startAgainItem, restartToUpdateItem, lastFailedItem, moreItem, quitItem]);
        menu.Opening += (_, _) => core.RefreshMenu();
        moreItem.DropDownOpening += (_, _) => core.RefreshMenu();

        icons = new TrayIcons(paths.ServerFolder);
        icon = new NotifyIcon { Icon = icons.Running, Text = displayName, ContextMenuStrip = menu, Visible = true };
        icon.DoubleClick += (_, _) => core.Open();
        // A click on a notification opens the pages (docs/SPEC.md 4.35): Windows cannot say which notification it was.
        icon.BalloonTipClicked += (_, _) => core.NoticeClicked();

        // The core posts it to the tray's thread.
        quitWait = ThreadPool.RegisterWaitForSingleObject(quitEvent, (_, _) => core.QuitEventSignalled(), null,
            Timeout.Infinite, executeOnlyOnce: false);
        // A second start asking for the pages (docs/SPEC.md 4.34); posted to the tray's thread too.
        openWait = WaitForOpen(openEvent);
        // The web page's Install, through the server (docs/SPEC.md 4.36); the core posts it to the tray's thread too.
        updateWait = ThreadPool.RegisterWaitForSingleObject(updateEvent, (_, _) => core.UpdateEventSignalled(), null,
            Timeout.Infinite, executeOnlyOnce: false);
        // The web page's Check for updates, through the server; posted to the tray's thread as well.
        checkWait = ThreadPool.RegisterWaitForSingleObject(checkEvent, (_, _) => core.UpdateCheckEventSignalled(), null,
            Timeout.Infinite, executeOnlyOnce: false);

        // Only a session that is really ending: SessionEnding can still be cancelled by another program (SPEC 4.34).
        SystemEvents.SessionEnded += OnSessionEnded;
        housekeeping.Tick += (_, _) => core.Housekeep();
        housekeeping.Start();

        core.Start();
    }

    /// <summary>Windows signing out or shutting down: the core's, on the tray's thread, while Windows waits on this call.</summary>
    private void OnSessionEnded(object? sender, SessionEndedEventArgs e) => RunOnUi(core.SessionEnded);

    // ---- ITrayDesktop -----------------------------------------------------------------------------------------------

    void ITrayDesktop.ShowIcon(TrayLook look, string text) => (icon.Icon, icon.Text) = (look switch
    {
        TrayLook.Upgrading => icons.Upgrading,
        TrayLook.Stopped => icons.Stopped,
        _ => icons.Running,
    }, text);

    void ITrayDesktop.Draw(MenuState state)
    {
        backupFolderItem.Enabled = state.BackupFolderEnabled;
        backupFolderItem.Text = state.BackupFolderText;
        backupFolderItem.ToolTipText = state.BackupFolderToolTip;
        lastFailedItem.Visible = state.LastBackupFailedVisible;
        resetItem.Enabled = state.ResetPasswordEnabled;
        checkItem.Visible = state.CheckForUpdatesVisible;
        checkItem.Enabled = state.CheckForUpdatesEnabled;
        startAgainItem.Visible = state.StartAgainVisible;
        startAgainItem.Enabled = state.StartAgainEnabled;
        restartToUpdateItem.Visible = state.RestartToUpdateVisible;
        restartToUpdateItem.Enabled = state.RestartToUpdateEnabled;
    }

    void ITrayDesktop.Notify(string text) => icon.ShowBalloonTip(10_000, displayName, text, ToolTipIcon.None);

    void ITrayDesktop.OpenBrowser(string address) => Program.OpenBrowser(address);

    void ITrayDesktop.UpdateRequestAnswered()
    {
        try { updateAnswered.Set(); }
        catch (ObjectDisposedException) { }
    }

    string? ITrayDesktop.DocumentsFolder => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

    bool ITrayDesktop.PortIsFree(int port)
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

    bool ITrayDesktop.PortHeldElsewhere(int port, int serverProcess) => PortConnections.HeldElsewhere(ConnectionTable.Read(), port, serverProcess);

    void ITrayDesktop.TakeOpenRequests(bool take)
    {
        if (!take)
        {
            // Closing this handle lets the name go (the start's own handle is closed with it): a second start then finds no
            // open event and waits for the lock.
            openWait?.Unregister(null);
            openWait = null;
            openEvent?.Dispose();
            openEvent = null;
            return;
        }
        if (openEvent is not null) return;
        openEvent = KernelEvents.CreateOwned(InstallIds.OpenEventName(user.Value), user);
        if (openEvent is null)
        {
            log.Write("The open event could not be made again; a second start will wait for the lock.");
            return;
        }
        openWait = WaitForOpen(openEvent);
    }

    private RegisteredWaitHandle WaitForOpen(EventWaitHandle handle) =>
        ThreadPool.RegisterWaitForSingleObject(handle, (_, _) => core.OpenEventSignalled(), null, Timeout.Infinite,
            executeOnlyOnce: false);

    void ITrayDesktop.Close()
    {
        closed = true;
        quitWait.Unregister(null);
        openWait?.Unregister(null);
        updateWait.Unregister(null);
        checkWait.Unregister(null);
        housekeeping.Stop();
        icon.Visible = false;
        ExitThread();
    }

    // ---- ITrayThread ------------------------------------------------------------------------------------------------

    /// <summary>The core's one <c>Post</c> helper calls this; it checks that the tray is open and ignores a context gone.</summary>
    void ITrayThread.Post(Action action) => ui.Post(_ => action(), null);

    // ---- The rest ---------------------------------------------------------------------------------------------------

    private void OpenLogsFolder()
    {
        try
        {
            using var _ = Process.Start(new ProcessStartInfo(paths.LogsFolder) { UseShellExecute = true });
        }
        catch (Win32Exception e) { log.Write("The logs folder could not be opened: " + e.GetType().Name + "."); }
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

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            SystemEvents.SessionEnded -= OnSessionEnded;
            quitWait.Unregister(null);
            openWait?.Unregister(null);
            openEvent?.Dispose();
            updateWait.Unregister(null);
            checkWait.Unregister(null);
            housekeeping.Dispose();
            icon.Dispose();
            menu.Dispose();
            icons.Dispose();
            core.Dispose();
        }
        base.Dispose(disposing);
    }
}
