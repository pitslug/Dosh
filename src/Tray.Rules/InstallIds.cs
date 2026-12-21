using System.Text.RegularExpressions;

namespace Budgeting.Tray.Rules;

/// <summary>
/// Every name that locates a person's install or data (docs/SPEC.md 4.34 "Fixed identities"). These are constants, never
/// derived from the display name, so renaming the app never strands a budget.
/// </summary>
public static partial class InstallIds
{
    /// <summary>Velopack's package id; the install folder is <c>%LOCALAPPDATA%</c> plus this.</summary>
    public const string PackageId = "Dosh";

    /// <summary>The data folder's name under <c>%LOCALAPPDATA%</c>, never inside the install folder.</summary>
    public const string DataFolderName = "DoshData";

    /// <summary>The value name of the tray's entry under the current user's Run key.</summary>
    public const string RunEntryName = "Dosh";

    /// <summary>The start of every backup copy's file name.</summary>
    public const string BackupPrefix = "Dosh-backup-";

    /// <summary>The folder the first start offers for backups, inside Documents (docs/SPEC.md 4.34).</summary>
    public const string DefaultBackupFolderName = "Dosh Backups";

    /// <summary>The default backup folder as the first start's question names it.</summary>
    public const string DefaultBackupFolderShown = @"Documents\" + DefaultBackupFolderName;

    // One tray per account is a lock file in the data folder (SingleInstance), never a kernel object's name another account
    // could make first. The tray makes the events below and trusts one only when it made it or this account owns it
    // (KernelObjectTrust); a start or an uninstall that opens one checks its owner before setting it.

    /// <summary>
    /// The event the uninstall signals to ask a running tray to quit (docs/SPEC.md 4.35). Global, so an uninstall in another
    /// session of the same account reaches it.
    /// </summary>
    public static string QuitEventName(string sid) => "Global\\" + PackageId + "-quit-" + Checked(sid);

    /// <summary>
    /// The event a second start of the tray sets to ask the running one for the pages (docs/SPEC.md 4.34). Global, like the
    /// quit event.
    /// </summary>
    /// <summary>
    /// The single-instance mutex of 1.3.1 and before, named by the account's SID. A newer tray treats a live one owned by this
    /// account as a tray running, so an older tray left running across the upgrade never runs beside a newer one: keep it
    /// for at least one release after 1.4.0 (AGENTS.md: a change of single-instance identity keeps recognising the last).
    /// </summary>
    public static string LegacyMutexName(string sid) => "Global\\" + PackageId + "-" + Checked(sid);

    public static string OpenEventName(string sid) => "Global\\" + PackageId + "-open-" + Checked(sid);

    /// <summary>
    /// The event the server signals when an administrator presses Install on the web page (docs/SPEC.md 4.36): the tray
    /// waits on it and answers it as Restart to update, opening no browser tab afterwards. The tray gives the server this
    /// name in its environment (<see cref="ServerEnvironment"/>); the server never works it out.
    /// </summary>
    public static string UpdateEventName(string sid) => "Local\\" + PackageId + "-update-" + Checked(sid);

    /// <summary>
    /// The event the tray sets once it has written its answer to an update request (<see cref="UpdateState.AnswerFileName"/>,
    /// docs/SPEC.md 4.36); the server waits on it after signalling <see cref="UpdateEventName"/>. Its name is the update
    /// event's with <c>answered-</c> after <c>-update-</c>, which the server works out from the name it was given.
    /// </summary>
    public static string UpdateAnsweredEventName(string sid) => "Local\\" + PackageId + "-update-answered-" + Checked(sid);

    /// <summary>
    /// The event the server signals when an administrator presses Check for updates on the web page (docs/SPEC.md 4.36):
    /// the tray runs its check (the one under way, if any), which writes <see cref="UpdateState.CheckFileName"/> when it ends.
    /// Nothing answers on an event. The tray gives the server this name in its environment only while it checks for updates.
    /// </summary>
    public static string UpdateCheckEventName(string sid) => "Local\\" + PackageId + "-update-check-" + Checked(sid);

    /// <summary>The data folder, given the account's <c>%LOCALAPPDATA%</c>.</summary>
    public static string DataFolder(string localAppData) => Path.Combine(localAppData, DataFolderName);

    // A SID as Windows writes it: revision 1, then its numbers. Nothing else may reach a kernel object's name.
    [GeneratedRegex("^S-1(-[0-9]+)+\\z", RegexOptions.CultureInvariant)]
    private static partial Regex SidShape();

    private static string Checked(string sid)
    {
        if (sid is null || !SidShape().IsMatch(sid))
            throw new ArgumentException("A kernel object's name needs the account's SID.", nameof(sid));
        return sid;
    }
}
