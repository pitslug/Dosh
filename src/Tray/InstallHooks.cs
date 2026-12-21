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
            StartAtSignIn.Set(true, StartAtSignIn.CommandFor(LauncherPath()));
        }
        catch (Exception e)
        {
            // Never fail the install: the tray still starts from the Start menu.
            Log("The start at sign-in entry could not be written: " + e.GetType().Name + ".");
        }
    }

    /// <summary>
    /// Before uninstall: the Run entry removed, a running tray asked to quit through its quit event (waiting up to 5 seconds
    /// for a tray that has just started to make it, and setting it only when this account owns it), and up to 20 seconds
    /// for it to let go of its single-instance lock (it stops its server first), so the program's files can be removed.
    /// </summary>
    public static void BeforeUninstall()
    {
        try { StartAtSignIn.Set(false, ""); }
        catch (Exception e) { Log("The start at sign-in entry could not be removed: " + e.GetType().Name + "."); }

        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var user = identity.User!;
            var data = InstallIds.DataFolder(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
            if (!Directory.Exists(data)) return; // never started: no tray, and no data folder to make
            using (var free = SingleInstance.TryTake(data))
                if (free is not null) return; // no tray is running

            // A tray that has just taken its lock makes its quit event a moment later.
            var deadline = DateTime.UtcNow + EventWait;
            EventWaitHandle? quit;
            while ((quit = KernelEvents.OpenOwned(InstallIds.QuitEventName(user.Value), user)) is null && DateTime.UtcNow < deadline)
                Thread.Sleep(100);
            if (quit is null) return;
            using (quit) quit.Set();

            var gone = DateTime.UtcNow + TrayQuitWait;
            while (DateTime.UtcNow < gone)
            {
                using (var taken = SingleInstance.TryTake(data))
                    if (taken is not null) return;
                Thread.Sleep(200);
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
