using Budgeting.Tray.Rules;
using Microsoft.Win32;

namespace Budgeting.Tray;

/// <summary>
/// The tray's entry under the current user's Run key (docs/SPEC.md 4.34 "Menu", Start at sign-in), named
/// <see cref="InstallIds.RunEntryName"/>. Setup writes it (P3); the menu's tick reads and changes it.
/// </summary>
internal static class StartAtSignIn
{
    private const string RunKey = "Software\\Microsoft\\Windows\\CurrentVersion\\Run";

    /// <summary>Whether the entry exists.</summary>
    public static bool IsOn()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(InstallIds.RunEntryName) is string;
    }

    /// <summary>Writes the entry with <paramref name="command"/>, or removes it.</summary>
    public static void Set(bool on, string command)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
        if (on) key.SetValue(InstallIds.RunEntryName, command, RegistryValueKind.String);
        else key.DeleteValue(InstallIds.RunEntryName, throwOnMissingValue: false);
    }

    /// <summary>
    /// The command that starts this tray at sign-in: its own executable with <c>--at-sign-in</c>, plus the
    /// <c>--server</c> and <c>--data</c> it was started with, so a hand run keeps pointing at its own folders. P3 may
    /// point it at Velopack's stub instead.
    /// </summary>
    public static string CommandFor(string trayExe, string? serverExe, string? dataFolder)
    {
        var command = Quote(trayExe) + " " + Arguments.AtSignIn;
        if (serverExe is not null) command += " " + Arguments.Server + " " + Quote(serverExe);
        if (dataFolder is not null) command += " " + Arguments.Data + " " + Quote(dataFolder);
        return command;
    }

    private static string Quote(string path) => '"' + path + '"';
}
