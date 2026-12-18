using System.Diagnostics;
using System.Globalization;
using System.Security.AccessControl;
using System.Security.Principal;
using Budgeting.Tray.Rules;
using Velopack;

namespace Budgeting.Tray;

/// <summary>
/// The tray's command line: <c>--at-sign-in</c>, <c>--no-browser</c> (the start after a Restart to update the web page asked
/// for, docs/SPEC.md 4.35), and for a hand run <c>--server &lt;exe&gt; --data &lt;folder&gt;</c>.
/// </summary>
internal sealed record Arguments(bool StartedAtSignIn, string? ServerExe, string? DataFolder, bool NoBrowser = false)
{
    public const string AtSignIn = "--at-sign-in";
    public const string NoBrowserArgument = UpdateRules.NoBrowserArgument;
    public const string Server = "--server";
    public const string Data = "--data";

    /// <summary>
    /// Reads the arguments. <c>--server</c> needs <c>--data</c>, so a hand run never touches the real data folder.
    /// Arguments it does not know are left alone (an installer may add its own).
    /// </summary>
    public static Arguments? Parse(IReadOnlyList<string> args, out string? refusal)
    {
        var atSignIn = false;
        var noBrowser = false;
        string? server = null, data = null;
        for (var i = 0; i < args.Count; i++)
        {
            switch (args[i])
            {
                case AtSignIn:
                    atSignIn = true;
                    break;
                case NoBrowserArgument:
                    noBrowser = true;
                    break;
                case Server or Data when i + 1 >= args.Count || args[i + 1].Length == 0:
                    refusal = args[i] + " needs a path after it.";
                    return null;
                case Server:
                    server = FullPath(args[++i]);
                    break;
                case Data:
                    data = FullPath(args[++i]);
                    break;
            }
        }
        if (server is not null && data is null)
        {
            refusal = Server + " needs " + Data + " <folder> too, so a hand run never uses the real data folder.";
            return null;
        }
        refusal = null;
        return new Arguments(atSignIn, server, data, noBrowser);
    }

    private static string FullPath(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
}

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
            // A downloaded update is applied by the tray that holds the single-instance name, never by a second start
            // (VelopackUpdates.ApplyPendingAtStart).
            .SetAutoApplyOnStartup(false)
            .OnAfterInstallFastCallback(_ => InstallHooks.AfterInstall())
            .OnBeforeUninstallFastCallback(_ => InstallHooks.BeforeUninstall())
            .Run();

        Application.SetHighDpiMode(HighDpiMode.SystemAware);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        var arguments = Arguments.Parse(args, out var refusal);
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
        var sid = user.Value;

        // One tray per Windows account; the mutex grants only this account, so another cannot hold it first.
        var security = new MutexSecurity();
        security.AddAccessRule(new MutexAccessRule(user, MutexRights.FullControl, AccessControlType.Allow));
        Mutex mutex;
        bool owned;
        try
        {
            mutex = MutexAcl.Create(initiallyOwned: true, InstallIds.MutexName(sid), out owned, security);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or WaitHandleCannotBeOpenedException)
        {
            // Another Windows account created the name first, with an access list of its own.
            Directory.CreateDirectory(paths.LogsFolder);
            new TrayLog(paths.LogsFolder).Write("The single-instance name is held by another account; the tray did not start.");
            MessageBox.Show(string.Format(CultureInfo.InvariantCulture, TrayWords.NameHeldElsewhere, displayName), displayName,
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
        using (mutex)
        {
            if (!owned)
            {
                try { owned = mutex.WaitOne(0); }
                catch (AbandonedMutexException) { owned = true; } // the last tray ended without releasing it
            }
            if (!owned)
            {
                // Started again while one runs: open the pages (never for a start at sign-in) and leave the running tray
                // alone.
                if (!arguments.StartedAtSignIn && !arguments.NoBrowser && ReadPort(paths.SettingsFile) is { } port) OpenBrowser(port);
                return 0;
            }

            try
            {
                return Run(arguments, args, restartedByUpdater, paths, displayName, sid);
            }
            finally
            {
                mutex.ReleaseMutex();
            }
        }
    }

    private static int Run(Arguments arguments, string[] args, bool restartedByUpdater, TrayPaths paths, string displayName,
        string sid)
    {
        Directory.CreateDirectory(paths.DataFolder);
        Directory.CreateDirectory(paths.ConfigFolder);
        Directory.CreateDirectory(paths.LogsFolder);

        var log = new TrayLog(paths.LogsFolder);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            log.Write("The tray ended on an unexpected error: " + e.ExceptionObject.GetType().Name + ".");
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);

        log.Write("The tray started" + (arguments.StartedAtSignIn ? " at sign-in." : arguments.NoBrowser ? " after an update the page asked for." : "."));
        log.Prune();

        // Only here, holding the single-instance name and before the server starts: the updater swaps the program once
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

        // The uninstall asks a running tray to quit through this event (docs/SPEC.md 4.35).
        using var quitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, InstallIds.QuitEventName(sid));
        // The server asks for Restart to update through this one when an administrator presses Install (docs/SPEC.md 4.36);
        // its name reaches the server only through the environment the tray gives it.
        var updateEventName = InstallIds.UpdateEventName(sid);
        using var updateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, updateEventName);

        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        using var app = new TrayApp(arguments, paths, displayName, log, quitEvent, updateEvent, updateEventName,
            VelopackUpdates.For(arguments, paths, log));
        Application.Run(app);
        log.Write("The tray stopped.");
        return 0;
    }

    private static int? ReadPort(string settingsFile)
    {
        try { return DesktopSettingsFile.Read(settingsFile).Port; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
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
