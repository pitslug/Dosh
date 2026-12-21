using System.Diagnostics;
using System.Globalization;
using System.Security.Principal;
using Budgeting.Tray.Rules;
using Velopack;

namespace Budgeting.Tray;

/// <summary>Where everything is for this run.</summary>
internal sealed record TrayPaths(string ServerExe, string DataFolder)
{
    public string ConfigFolder => Path.Combine(DataFolder, "config");
    public string LogsFolder => Path.Combine(DataFolder, "logs");
    public string SettingsFile => Path.Combine(DataFolder, DesktopSettingsFile.FileName);
    public string DatabaseFile => Path.Combine(DataFolder, "budget.db");
    public string ServerFolder => Path.GetDirectoryName(ServerExe)!;
}

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // Read before VelopackApp.Run(), which clears it: a start the updater made after an apply never applies again.
        var restartedByUpdater = UpdateRules.IsRestart(Environment.GetEnvironmentVariable(UpdateRules.RestartedVariable));

        // First of all: Velopack runs its install and uninstall hooks here and ends the process (docs/SPEC.md 4.35).
        VelopackApp.Build()
            // A downloaded update is applied by the tray that holds the single-instance lock, never by a second start
            // (VelopackUpdates.ApplyPendingAtStart).
            .SetAutoApplyOnStartup(false)
            .OnAfterInstallFastCallback(_ => InstallHooks.AfterInstall())
            .OnBeforeUninstallFastCallback(_ => InstallHooks.BeforeUninstall())
            .Run();

        Application.SetHighDpiMode(HighDpiMode.SystemAware);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        var arguments = TrayArguments.Parse(args, out var refusal);
        if (arguments is null)
        {
            MessageBox.Show(refusal, AppName.Default, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 2;
        }

        var paths = new TrayPaths(
            arguments.ServerExe ?? Path.Combine(AppContext.BaseDirectory, "server", "Budgeting.Api.exe"),
            arguments.DataFolder ?? InstallIds.DataFolder(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)));
        var displayName = AppName.FromServerFolder(paths.ServerFolder);

        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User!;

        // One tray per Windows account: a lock file in the data folder, which only this account can make or hold
        // (Tray.Rules' SingleInstance), never a kernel object's name another account could make first.
        if (!TryTakeLock(paths, displayName, out var instance)) return 1;
        if (instance is null)
        {
            // Started again while one runs: ask it for the pages (never for a start at sign-in) through an event only this
            // account can own, and leave it alone. No port is read and trusted here.
            if (!arguments.OpensBrowser || AskRunningTrayToOpen(user)) return 0;
            // No open event: that tray is leaving (it gives its event up first). Wait for it to go, then start as a first
            // start would (docs/SPEC.md 4.34).
            var deadline = DateTime.UtcNow + LeavingTrayWait;
            while (instance is null && DateTime.UtcNow < deadline)
            {
                Thread.Sleep(200);
                if (!TryTakeLock(paths, displayName, out instance)) return 1;
            }
            if (instance is null)
            {
                TryLog(paths, "A second start found the tray's lock held and no open event, and the tray did not leave; nothing was opened.");
                return 0;
            }
        }
        using (instance)
        {
            // The single-instance mutex of 1.3.1 and before: an older tray left running across the upgrade is a tray running.
            if (KernelEvents.MutexOwnedExists(InstallIds.LegacyMutexName(user.Value), user))
            {
                TryLog(paths, "A tray of an earlier version is running; this one did not start.");
                return 0;
            }
            return Run(arguments, args, restartedByUpdater, paths, displayName, user);
        }
    }

    /// <summary>How long a second start waits for a tray that has only just started to make its open event.</summary>
    private static readonly TimeSpan OpenEventWait = TimeSpan.FromSeconds(5);

    /// <summary>How long a second start waits for a leaving tray to let go of its lock: its Quit waits up to 15 seconds.</summary>
    private static readonly TimeSpan LeavingTrayWait = TimeSpan.FromSeconds(20);

    /// <summary>
    /// <see cref="SingleInstance.TryTake"/>; any failure other than the lock being held (the folder or file unusable) shows
    /// the tray's words for it and answers false.
    /// </summary>
    private static bool TryTakeLock(TrayPaths paths, string displayName, out SingleInstance? instance)
    {
        try
        {
            instance = SingleInstance.TryTake(paths.DataFolder);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            instance = null;
            TryLog(paths, "The tray's lock could not be taken: " + e.GetType().Name + ".");
            MessageBox.Show(string.Format(CultureInfo.InvariantCulture, TrayWords.CouldNotStart, displayName), displayName,
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }

    /// <summary>Sets the running tray's open event, waiting a moment for a tray that has only just started; false when there is none.</summary>
    private static bool AskRunningTrayToOpen(SecurityIdentifier user)
    {
        var deadline = DateTime.UtcNow + OpenEventWait;
        EventWaitHandle? open;
        while ((open = KernelEvents.OpenOwned(InstallIds.OpenEventName(user.Value), user)) is null && DateTime.UtcNow < deadline)
            Thread.Sleep(100);
        if (open is null) return false;
        using (open) open.Set();
        return true;
    }

    private static void TryLog(TrayPaths paths, string line)
    {
        try
        {
            if (Directory.Exists(paths.LogsFolder)) new TrayLog(paths.LogsFolder).Write(line);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static int Run(TrayArguments arguments, string[] args, bool restartedByUpdater, TrayPaths paths, string displayName,
        SecurityIdentifier user)
    {
        var sid = user.Value;
        Directory.CreateDirectory(paths.DataFolder);
        Directory.CreateDirectory(paths.ConfigFolder);
        Directory.CreateDirectory(paths.LogsFolder);

        var log = new TrayLog(paths.LogsFolder);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            log.Write("The tray ended on an unexpected error: " + e.ExceptionObject.GetType().Name + ".");
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);

        log.Write("The tray started" + (arguments.StartedAtSignIn ? " at sign-in." : arguments.NoBrowser ? " after an update the page asked for." : "."));
        log.Prune();

        // Only here, holding the single-instance lock and before the server starts: the updater swaps the program once
        // this process has ended and starts the tray again with the same arguments.
        if (VelopackUpdates.ApplyPendingAtStart(arguments, args, restartedByUpdater, log))
        {
            log.Write("The tray stopped to apply the update.");
            return 0;
        }

        // A crash mid-reset never leaves a password on disk past the next start.
        foreach (var leftover in Leftovers.ToDelete(paths.ConfigFolder))
        {
            try
            {
                File.Delete(leftover);
                log.Write("A password reset file left by an earlier run was deleted.");
            }
            catch (IOException e) { log.Write("A password reset file could not be deleted: " + e.GetType().Name + "."); }
            catch (UnauthorizedAccessException e) { log.Write("A password reset file could not be deleted: " + e.GetType().Name + "."); }
        }

        try
        {
            DesktopSettingsFile.Update(paths.SettingsFile,
                s => s.InstallId is null ? s with { InstallId = DesktopSettingsFile.NewInstallId() } : s);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Backups wait for an id; the next start makes one.
            log.Write("The tray's settings could not be saved: " + e.GetType().Name + ".");
        }

        // Each event is made owned by this account and granting only it, or taken only when this account already owns it
        // (KernelEvents); a name held by another account stops the tray. The uninstall asks a running tray to quit through
        // the first (docs/SPEC.md 4.35); a second start asks for the pages through the second (4.34).
        var updateEventName = InstallIds.UpdateEventName(sid);
        var checkEventName = InstallIds.UpdateCheckEventName(sid);
        string[] names =
        [
            InstallIds.QuitEventName(sid), InstallIds.OpenEventName(sid),
            // The server asks for Restart to update through this one when an administrator presses Install (docs/SPEC.md
            // 4.36); its name reaches the server only through the environment the tray gives it.
            updateEventName,
            // Set once the tray has written its answer to that request; the server waits on it before it answers the page.
            InstallIds.UpdateAnsweredEventName(sid),
            // The server asks for a check through this one when an administrator presses Check for updates (4.36).
            checkEventName,
        ];
        var events = new List<EventWaitHandle>();
        try
        {
            foreach (var name in names)
            {
                if (KernelEvents.CreateOwned(name, user) is not { } made)
                {
                    log.Write("One of the tray's event names is held by another account; the tray did not start.");
                    MessageBox.Show(string.Format(CultureInfo.InvariantCulture, TrayWords.NameHeldElsewhere, displayName), displayName,
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return 1;
                }
                events.Add(made);
            }

            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            using var app = new TrayApp(arguments, paths, displayName, log, user, quitEvent: events[0], openEvent: events[1],
                updateEvent: events[2], updateAnswered: events[3], updateEventName, checkEvent: events[4], checkEventName,
                VelopackUpdates.For(arguments, paths, log));
            Application.Run(app);
            log.Write("The tray stopped.");
            return 0;
        }
        finally
        {
            foreach (var made in events) made.Dispose();
        }
    }

    /// <summary>Opens the pages in the default browser.</summary>
    public static void OpenBrowser(int port)
    {
        try
        {
            using var _ = Process.Start(new ProcessStartInfo("http://127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture) + "/")
            {
                UseShellExecute = true,
            });
        }
        catch (System.ComponentModel.Win32Exception) { }
    }
}
