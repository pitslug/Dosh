using Budgeting.Tray.Rules;
using Microsoft.Win32;

namespace Budgeting.Tray;

/// <summary>
/// The tray's entry under the current user's Run key (docs/SPEC.md 4.34 "Menu"), named <see cref="InstallIds.RunEntryName"/>.
/// Setup writes it and uninstall removes it (<see cref="InstallHooks"/>); the person turns it off and on in Windows
/// (Settings, Apps, Startup), never from the tray's menu (owner, 18 December 2026).
/// </summary>
internal static class StartAtSignIn
{
    private const string RunKey = "Software\\Microsoft\\Windows\\CurrentVersion\\Run";

    /// <summary>Writes the entry with <paramref name="command"/>, or removes it.</summary>
    public static void Set(bool on, string command)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
        if (on) key.SetValue(InstallIds.RunEntryName, command, RegistryValueKind.String);
        else key.DeleteValue(InstallIds.RunEntryName, throwOnMissingValue: false);
    }

    /// <summary>The command that starts the installed tray at sign-in: its launcher with <c>--at-sign-in</c>.</summary>
    public static string CommandFor(string trayExe) => '"' + trayExe + "\" " + TrayArguments.AtSignIn;
}
