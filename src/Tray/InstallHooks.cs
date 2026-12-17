using System.Security.Principal;
using Budgeting.Tray.Rules;

namespace Budgeting.Tray;

/// <summary>
/// Velopack's install and uninstall hooks (docs/SPEC.md 4.35). Velopack runs the installed tray with a hook argument and
/// ends the process when the hook returns (30 seconds at most), so these are fast, show nothing and never throw.
/// </summary>
internal static class InstallHooks
{
    private static readonly TimeSpan TrayQuitWait = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan EventWait = TimeSpan.FromSeconds(5);

    /// <summary>One fixed line in the tray's log, when the data folder's logs folder exists; never UI.</summary>
    private static void Log(string line)
    {
        try
        {
            var logs = Path.Combine(InstallIds.DataFolder(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)), "logs");
            if (Directory.Exists(logs)) new TrayLog(logs).Write(line);
        }
        catch (Exception) { }
    }

    /// <summary>After install: the Run entry, starting the tray at sign-in with <c>--at-sign-in</c>.</summary>
    public static void AfterInstall()
    {
        try
        {
            StartAtSignIn.Set(true, StartAtSignIn.CommandFor(LauncherPath(), null, null));
        }
        catch (Exception e)
        {
            // Never fail the install: the menu's tick can still switch it on.
            Log("The start at sign-in entry could not be written: " + e.GetType().Name + ".");
        }
    }

    /// <summary>
    /// Before uninstall: the Run entry removed, a running tray asked to quit through its quit event (waiting up to 5 seconds
    /// for a tray that has just started to make it), and up to 20 seconds
    /// for it to let go of its single-instance name (it stops its server first), so the program's files can be removed.
    /// </summary>
    public static void BeforeUninstall()
    {
        try { StartAtSignIn.Set(false, ""); }
        catch (Exception e) { Log("The start at sign-in entry could not be removed: " + e.GetType().Name + "."); }

        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var sid = identity.User!.Value;
            if (!Mutex.TryOpenExisting(InstallIds.MutexName(sid), out var mutex)) return; // no tray is running
            using (mutex)
            {
                // A tray that has just taken its name makes its quit event a moment later.
                var deadline = DateTime.UtcNow + EventWait;
                EventWaitHandle? quit;
                while (!EventWaitHandle.TryOpenExisting(InstallIds.QuitEventName(sid), out quit) && DateTime.UtcNow < deadline)
                    Thread.Sleep(100);
                if (quit is null) return;
                using (quit) quit.Set();

                bool taken;
                try { taken = mutex.WaitOne(TrayQuitWait); }
                catch (AbandonedMutexException) { taken = true; } // the tray ended without letting go: it is gone all the same
                if (taken) mutex.ReleaseMutex();
            }
        }
        catch (Exception) { } // Never fail the uninstall from here.
    }

    /// <summary>
    /// What the Run entry starts: this executable in Velopack's <c>current</c> folder, a path every update keeps. Not the
    /// launcher at the install folder's root: Velopack names that after the package title (<c>APP_NAME</c>), and a name
    /// that locates the install never follows the display name (docs/SPEC.md 4.34 "Fixed identities").
    /// </summary>
    private static string LauncherPath() => Environment.ProcessPath ?? Application.ExecutablePath;
}
