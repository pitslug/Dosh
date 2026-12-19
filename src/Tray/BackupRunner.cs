using System.Globalization;
using Budgeting.Tray.Rules;

namespace Budgeting.Tray;

/// <summary>
/// Takes one copy of the budget into the backup folder (docs/SPEC.md 4.34 "Backups"): this install's partial copies
/// removed first, the copy through <see cref="Backups.Copy"/>, then this install's copies beyond the newest 14 removed.
/// Nothing else in the folder is touched. The database is opened read-only for the copy and closed straight after, so the
/// tray never holds it.
/// </summary>
internal sealed class BackupRunner(string databaseFile, TrayLog log) : IBackupCopier
{
    /// <summary><see cref="Run"/> on a pool thread.</summary>
    public Task<bool> CopyAsync(string folder, string installId) => Task.Run(() => Run(folder, installId));

    /// <summary>Takes a copy; true when it was saved. Never throws for a copy that could not be made.</summary>
    public bool Run(string folder, string installId)
    {
        try
        {
            // A partial copy left by an earlier try that cannot be removed (held open, say) is skipped: this copy has a name
            // of its own (its stamp), so it never meets it.
            foreach (var partial in Backups.PartialsToDelete(Directory.GetFiles(folder), installId))
            {
                try { File.Delete(partial); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    log.Write("An earlier partial backup could not be removed and was left: " + e.GetType().Name + ".");
                }
            }

            var destination = Path.Combine(folder, Backups.FileName(installId, DateTime.Now));
            Backups.Copy(databaseFile, destination);

            var removed = 0;
            foreach (var old in Backups.ToDelete(Directory.GetFiles(folder), installId))
            {
                try { File.Delete(old); removed++; }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            log.Write("A backup was saved; older copies removed: " + removed.ToString(CultureInfo.InvariantCulture) + ".");
            return true;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // The folder gone, a full disk, the database unreadable: the type name only (AGENTS.md).
            log.Write("The backup could not be saved: " + e.GetType().Name + ".");
            return false;
        }
    }
}
