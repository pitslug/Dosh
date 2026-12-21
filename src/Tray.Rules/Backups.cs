using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace Budgeting.Tray.Rules;

/// <summary>
/// The daily copy of the budget (docs/SPEC.md 4.34 "Backups"): its name, when it is due, which copies are kept, and the
/// copy itself through sqlite's online backup.
/// </summary>
public static partial class Backups
{
    /// <summary>How many copies of one install are kept in the folder.</summary>
    public const int Kept = 14;

    /// <summary>How old the last copy must be before another is taken.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromHours(24);

    private const string PartialSuffix = ".partial";

    // sqlite's rollback journal beside a partial copy, left when a copy was cut short.
    private const string JournalSuffix = "-journal";

    [GeneratedRegex("^Dosh-backup-(?<id>[0-9a-f]{8})-(?<stamp>[0-9]{8}-[0-9]{6})[.]db\\z", RegexOptions.CultureInvariant)]
    private static partial Regex CopyShape();

    [GeneratedRegex("^Dosh-backup-(?<id>[0-9a-f]{8})-[0-9]{8}-[0-9]{6}[.]db[.]partial(-journal)?\\z", RegexOptions.CultureInvariant)]
    private static partial Regex PartialShape();

    /// <summary>A copy's file name: the fixed prefix, this install's id and the local time.</summary>
    public static string FileName(string installId, DateTime localNow)
    {
        if (!DesktopSettingsFile.IsInstallId(installId))
            throw new ArgumentException("An install id is eight lowercase hex characters.", nameof(installId));
        return InstallIds.BackupPrefix + installId + "-"
            + localNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".db";
    }

    /// <summary>
    /// The folder the first start offers for backups: <c>Dosh Backups</c> in the Documents folder Windows reports (which
    /// may be in OneDrive), so the copies land where OneDrive folder backup and File History look, when either is on (docs/SPEC.md 4.34). Null
    /// when there is no Documents folder or it is not a full path; the tray then asks for a folder instead.
    /// </summary>
    public static string? DefaultFolder(string? documents) =>
        string.IsNullOrWhiteSpace(documents) || !Path.IsPathFullyQualified(documents)
            ? null
            : Path.Combine(documents, InstallIds.DefaultBackupFolderName);

    /// <summary>
    /// Whether a copy is due: there has never been one, the last is more than 24 hours old, or the last is dated after now
    /// (the clock was put back), which would otherwise hold copies back until that time.
    /// </summary>
    public static bool IsDue(DateTimeOffset? last, DateTimeOffset now) => last is not { } at || at > now || now - at > Interval;

    /// <summary>
    /// Whether a copy is taken now (docs/SPEC.md 4.34): one the person asked for (a folder just chosen) however recent the
    /// last, otherwise only when due.
    /// </summary>
    public static bool CopiesNow(bool asked, DateTimeOffset? last, DateTimeOffset now) => asked || IsDue(last, now);

    /// <summary>
    /// Whether the folder set has had no copy yet (docs/SPEC.md 4.34): the last successful copy went to another folder. The
    /// start then asks for a copy, as choosing the folder did, so a folder chosen and then quit before its copy runs is not
    /// left to the 24-hour rule. A file that names no last folder (written before it was kept) reads as the folder set:
    /// copies were going there, and an extra copy at every start would be wrong. Folders are compared as Windows does,
    /// case ignored and a trailing separator ignored.
    /// </summary>
    public static bool FolderHasNoCopyYet(string? folder, string? lastFolder) =>
        folder is not null && lastFolder is not null
        && !string.Equals(Path.TrimEndingDirectorySeparator(folder), Path.TrimEndingDirectorySeparator(lastFolder),
            StringComparison.OrdinalIgnoreCase);

    /// <summary>How often a failing daily copy is announced.</summary>
    public static readonly TimeSpan FailureNoticeInterval = TimeSpan.FromHours(24);

    /// <summary>
    /// Whether a failed copy is announced (docs/SPEC.md 4.34): at once for a copy the person asked for (a folder just
    /// chosen), otherwise at most once a day; a last notice dated after now (the clock was put back) silences nothing.
    /// </summary>
    public static bool AnnouncesFailure(bool asked, DateTimeOffset? lastNotice, DateTimeOffset now) =>
        asked || lastNotice is not { } last || last > now || now - last >= FailureNoticeInterval;

    /// <summary>
    /// Of the given files (names or paths), the copies of exactly this install's shape beyond the newest 14 by the stamp in
    /// the name. Nothing else is ever named: another install's copies, partial copies and other files stay.
    /// </summary>
    public static IReadOnlyList<string> ToDelete(IEnumerable<string> fileNames, string installId) =>
        fileNames
            .Select(f => (File: f, Match: CopyShape().Match(Path.GetFileName(f))))
            .Where(x => x.Match.Success && x.Match.Groups["id"].Value == installId)
            .OrderByDescending(x => x.Match.Groups["stamp"].Value, StringComparer.Ordinal)
            .Skip(Kept)
            .Select(x => x.File)
            .ToList();

    /// <summary>
    /// Of the given files (names or paths), the partial copies of exactly this install's shape and their leftover journals.
    /// </summary>
    public static IReadOnlyList<string> PartialsToDelete(IEnumerable<string> fileNames, string installId) =>
        fileNames
            .Where(f => PartialShape().Match(Path.GetFileName(f)) is { Success: true } m && m.Groups["id"].Value == installId)
            .ToList();

    /// <summary>
    /// Copies the database through sqlite's online backup, which is safe while the server writes: the source opened
    /// read-only, the copy written as <c>&lt;destination&gt;.partial</c> and renamed when complete, both connections closed
    /// first so the file can be moved at once. A partial copy and its journal left at that name are removed first, so a
    /// copy cut short is never resumed or rolled back into this one.
    /// </summary>
    public static void Copy(string databasePath, string destinationPath)
    {
        var partial = destinationPath + PartialSuffix;
        File.Delete(partial + JournalSuffix);
        File.Delete(partial);
        var source = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        }.ToString();
        var destination = new SqliteConnectionStringBuilder
        {
            DataSource = partial,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        }.ToString();

        using (var from = new SqliteConnection(source))
        using (var to = new SqliteConnection(destination))
        {
            from.Open();
            to.Open();
            from.BackupDatabase(to);
        }
        File.Move(partial, destinationPath, overwrite: false);
        File.Delete(partial + JournalSuffix);
    }
}
