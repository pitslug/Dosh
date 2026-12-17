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

    /// <summary>After install: the Run entry, starting the tray at sign-in with <c>--at-sign-in</c>.</summary>
    public static void AfterInstall()
    {
        try
        {
            StartAtSignIn.Set(true, StartAtSignIn.CommandFor(LauncherPath(), null, null));
        }
        catch (Exception) { } // Never fail the install: the menu's tick can still switch it on.
    }

    /// <summary>
    /// Before uninstall: the Run entry removed, a running tray asked to quit through its quit event, and up to 20 seconds
    /// for it to let go of its single-instance name (it stops its server first), so the program's files can be removed.
    /// </summary>
    public static void BeforeUninstall()
    {
        try { StartAtSignIn.Set(false, ""); }
        catch (Exception) { }

        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var sid = identity.User!.Value;
            if (!EventWaitHandle.TryOpenExisting(InstallIds.QuitEventName(sid), out var quit)) return;
            using (quit) quit.Set();

            if (!Mutex.TryOpenExisting(InstallIds.MutexName(sid), out var mutex)) return;
            using (mutex)
            {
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
