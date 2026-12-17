using System.Globalization;
using Budgeting.Api.Logging;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Data;

/// <summary>
/// The snapshot before a migration on sqlite (docs/SPEC.md 4.33): the model of 6.2 ("keep the last good two"), decided by
/// <see cref="DatabaseSnapshot.ToReuse"/> and <see cref="DatabaseSnapshot.Settle"/>, with copies as files in <c>snapshots</c>
/// beside the database file and the note carried in each copy's name:
/// <c>&lt;stem&gt;_snap_&lt;yyyyMMddHHmmss&gt;_&lt;applied&gt;_&lt;pending|good&gt;.db</c>. Only names of exactly that shape are
/// judged; one of the shape whose parts do not read is unknown, never reused or deleted. A copy is written first under
/// <c>&lt;stem&gt;_snap_&lt;yyyyMMddHHmmss&gt;.partial</c>, a name no rule judges, through an unpooled connection closed before
/// the rename, so a copy cut short is never reused or kept as good; a leftover partial is deleted at the next start. An
/// in-memory data source never takes a snapshot. Logs name copies by file name only, never a path.
/// </summary>
public sealed class SqliteSnapshot
{
    /// <summary>The folder beside the database file that holds its copies.</summary>
    public const string FolderName = "snapshots";

    private const string Marker = "_snap_";
    private const string CopyExtension = ".db";
    private const string PartialExtension = ".partial";
    private const string PendingWord = "pending";
    private const string GoodWord = "good";
    private const int NameAttempts = 5;
    private const int MoveRetries = 3;
    private static readonly TimeSpan MoveRetryPause = TimeSpan.FromMilliseconds(200);

    private readonly AppDbContext _db;
    private readonly ILogger _logger;
    private readonly TimeProvider _clock;

    public SqliteSnapshot(AppDbContext db, ILogger logger, TimeProvider clock)
    {
        _db = db;
        _logger = logger;
        _clock = clock;
    }

    /// <summary>For tests: runs after a copy is written and before its connection closes and it is renamed.</summary>
    internal Action? WhileCopying { get; init; }

    // Names.

    /// <summary><c>&lt;stem&gt;_snap_&lt;yyyyMMddHHmmss&gt;_&lt;applied&gt;_&lt;pending|good&gt;.db</c>, the stamp in UTC.</summary>
    public static string NameFor(string fileStem, DateTimeOffset stampUtc, int applied, SnapshotState state) =>
        fileStem + Marker + Stamp(stampUtc) + "_" + applied.ToString(CultureInfo.InvariantCulture) + "_"
        + (state switch
        {
            SnapshotState.Pending => PendingWord,
            SnapshotState.Good => GoodWord,
            _ => throw new ArgumentOutOfRangeException(nameof(state)),
        }) + CopyExtension;

    /// <summary><c>&lt;stem&gt;_snap_&lt;yyyyMMddHHmmss&gt;.partial</c>, the stamp in UTC: the name a copy is written under.</summary>
    public static string PartialNameFor(string fileStem, DateTimeOffset stampUtc) => fileStem + Marker + Stamp(stampUtc) + PartialExtension;

    private static string Stamp(DateTimeOffset stamp) => stamp.UtcDateTime.ToString(DatabaseSnapshot.StampFormat, CultureInfo.InvariantCulture);

    /// <summary>
    /// The copy a file name describes: null for a name not of the judged shape (<c>&lt;stem&gt;_snap_</c>, three non-empty
    /// parts joined by <c>_</c>, <c>.db</c>), which is never judged; <see cref="SnapshotState.Unknown"/> for one of the shape
    /// whose stamp, applied count or state does not read. A sqlite name carries no last migration.
    /// </summary>
    public static SnapshotCopy? Read(string fileName, string fileStem)
    {
        var start = fileStem + Marker;
        if (!fileName.StartsWith(start, StringComparison.Ordinal) || !fileName.EndsWith(CopyExtension, StringComparison.Ordinal)
            || fileName.Length <= start.Length + CopyExtension.Length) return null;
        var parts = fileName[start.Length..^CopyExtension.Length].Split('_');
        if (parts.Length != 3 || parts.Any(p => p.Length == 0)) return null;

        var stamp = DatabaseSnapshot.ReadStamp(parts[0]);
        SnapshotState? state = parts[2] switch { PendingWord => SnapshotState.Pending, GoodWord => SnapshotState.Good, _ => null };
        if (stamp is null || state is null || !parts[1].All(char.IsAsciiDigit)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var applied))
            return new SnapshotCopy(fileName, stamp ?? DateTimeOffset.MinValue, 0, null, SnapshotState.Unknown);
        return new SnapshotCopy(fileName, stamp.Value, applied, null, state.Value);
    }

    /// <summary>A partial of exactly the shape <see cref="PartialNameFor"/> writes: left by an interrupted copy, deleted at the next start.</summary>
    public static bool IsLeftoverPartial(string fileName, string fileStem)
    {
        var start = fileStem + Marker;
        return fileName.Length == start.Length + DatabaseSnapshot.StampLength + PartialExtension.Length
            && fileName.StartsWith(start, StringComparison.Ordinal)
            && fileName.EndsWith(PartialExtension, StringComparison.Ordinal)
            && fileName.AsSpan(start.Length, DatabaseSnapshot.StampLength).ToString().All(char.IsAsciiDigit);
    }

    /// <summary>
    /// Copies the open <paramref name="source"/> into a new file at <paramref name="destination"/> with sqlite's online
    /// backup, through an unpooled connection that is closed on return, so the file can be renamed at once (on Windows a
    /// pooled connection keeps it open).
    /// </summary>
    internal static void Copy(SqliteConnection source, string destination, Action? whileCopying = null)
    {
        var target = new SqliteConnectionStringBuilder
        {
            DataSource = destination,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        }.ConnectionString;
        using var connection = new SqliteConnection(target);
        connection.Open();
        source.BackupDatabase(connection);
        whileCopying?.Invoke();
    }

    // The steps.

    /// <summary>
    /// Before migrating: deletes a leftover partial; then, when one is due (migrations pending on a file with some applied)
    /// and the setting is on, reuses a pending copy stamped within a day or takes a copy and names it pending; returns its
    /// name, or null when none is due (a Warning when the setting is off and migrations are pending) and always for an
    /// in-memory data source. A copy that cannot be taken stops start-up before migrating, with a fixed Error line written
    /// before the throw.
    /// </summary>
    public async Task<string?> BeforeMigrateAsync(bool settingOn, IReadOnlyList<string> applied, int pending)
    {
        FileAndFolder? file;
        try
        {
            file = FileOf();
        }
        catch (Exception ex)
        {
            AppEvents.SqliteSnapshotFailed(_logger, ex.GetType().Name);
            throw new InvalidOperationException("No snapshot could be taken before migrating.", ex);
        }
        if (file is null) return null;
        if (file == UriSource)
        {
            AppEvents.SqliteSnapshotUriSource(_logger);
            return null;
        }
        DeleteLeftoverPartials(file);
        if (!DatabaseSnapshot.ShouldTake(pending, applied.Count)) return null;
        if (!settingOn)
        {
            AppEvents.SnapshotSkippedBySetting(_logger, pending);
            return null;
        }

        string? partial = null;
        try
        {
            var now = _clock.GetUtcNow();
            var existing = CopiesIn(file);
            foreach (var stale in DatabaseSnapshot.StalePending(existing, now)) AppEvents.SnapshotPendingStale(_logger, stale);
            if (DatabaseSnapshot.ToReuse(existing, now) is { } reused)
            {
                AppEvents.SnapshotReused(_logger, reused, pending);
                return reused;
            }

            Directory.CreateDirectory(file.Folder);
            string? name = null;
            for (var attempt = 0; name is null; attempt++)
            {
                // A name already taken (the clock was set back) moves on a second, a few times.
                var stamp = now.AddSeconds(attempt);
                var candidate = NameFor(file.Stem, stamp, applied.Count, SnapshotState.Pending);
                var candidatePartial = PartialNameFor(file.Stem, stamp);
                if (!Taken(file, candidate) && !Taken(file, candidatePartial))
                {
                    name = candidate;
                    partial = candidatePartial;
                }
                else if (attempt >= NameAttempts - 1)
                {
                    throw new IOException("No free name for a snapshot.");
                }
            }

            await _db.Database.OpenConnectionAsync();
            try
            {
                Copy((SqliteConnection)_db.Database.GetDbConnection(), Path.Combine(file.Folder, partial!), WhileCopying);
            }
            finally
            {
                await _db.Database.CloseConnectionAsync();
            }
            await MoveWithRetriesAsync(Path.Combine(file.Folder, partial!), Path.Combine(file.Folder, name));
            AppEvents.SnapshotTaken(_logger, name, pending, About.AppVersion.Current, applied[^1]);
            return name;
        }
        catch (Exception ex)
        {
            if (partial is not null) TryDelete(file, partial);
            AppEvents.SqliteSnapshotFailed(_logger, ex.GetType().Name);
            throw new InvalidOperationException("No snapshot could be taken before migrating.", ex);
        }
    }

    /// <summary>
    /// After a start's database set-up succeeded: renames every pending copy good and deletes good copies beyond the two
    /// with the most migrations applied (<see cref="DatabaseSnapshot.Settle"/>); warns when unknown copies exist. A rename or
    /// delete that fails is a Warning and never stops start-up. Returns the name <paramref name="taken"/> has afterwards.
    /// </summary>
    public Task<string?> SettleAsync(string? taken)
    {
        try
        {
            if (FileOf() is not { } file || file == UriSource) return Task.FromResult(taken);
            var copies = CopiesIn(file);
            var plan = DatabaseSnapshot.Settle(copies, taken);
            if (plan.Unknown > 0) AppEvents.SnapshotsUnknown(_logger, plan.Unknown);
            var marked = 0;
            foreach (var name in plan.MarkGood)
            {
                var copy = copies.Single(c => c.Name == name);
                var good = NameFor(file.Stem, copy.Stamp, copy.Applied, SnapshotState.Good);
                try
                {
                    File.Move(Path.Combine(file.Folder, name), Path.Combine(file.Folder, good));
                    marked++;
                    if (name == taken) taken = good;
                }
                catch (Exception ex)
                {
                    AppEvents.SnapshotFileNotChanged(_logger, name, ex.GetType().Name);
                }
            }
            if (marked > 0) AppEvents.SnapshotsMarkedGood(_logger, marked);
            var deleted = plan.Drop.Count(name => TryDelete(file, name, withSideFiles: true));
            if (deleted > 0) AppEvents.SnapshotsPruned(_logger, deleted);
        }
        catch (Exception ex)
        {
            AppEvents.SnapshotPruneFailed(_logger, ex.GetType().Name);
        }
        return Task.FromResult(taken);
    }

    private sealed record FileAndFolder(string Stem, string Folder);

    /// <summary>Stands for a data source given as a <c>file:</c> address: never read as a path, so no snapshot (with a Warning).</summary>
    private static readonly FileAndFolder UriSource = new("", "");

    /// <summary>
    /// The database file's stem and its snapshots folder; null for an in-memory (<c>Mode=Memory</c> in any spelling, or
    /// <c>:memory:</c>) or unnamed data source; <see cref="UriSource"/> for a <c>file:</c> address, which is never passed to
    /// <see cref="Path.GetFullPath(string)"/>.
    /// </summary>
    private FileAndFolder? FileOf()
    {
        var connectionString = _db.Database.GetConnectionString() ?? "";
        if (SqliteFile.IsInMemory(connectionString)) return null;
        var source = new SqliteConnectionStringBuilder(connectionString).DataSource;
        if (string.IsNullOrEmpty(source)) return null;
        if (source.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) return UriSource;
        var path = Path.GetFullPath(source);
        return new FileAndFolder(Path.GetFileNameWithoutExtension(path), Path.Combine(Path.GetDirectoryName(path)!, FolderName));
    }

    private static List<SnapshotCopy> CopiesIn(FileAndFolder file) =>
        Directory.Exists(file.Folder)
            ? Directory.EnumerateFileSystemEntries(file.Folder).Where(File.Exists)
                .Select(p => Read(Path.GetFileName(p), file.Stem)).OfType<SnapshotCopy>().ToList()
            : [];

    private static bool Taken(FileAndFolder file, string name) => Path.Exists(Path.Combine(file.Folder, name));

    private void DeleteLeftoverPartials(FileAndFolder file)
    {
        try
        {
            if (!Directory.Exists(file.Folder)) return;
            foreach (var path in Directory.EnumerateFiles(file.Folder).ToList())
                if (IsLeftoverPartial(Path.GetFileName(path), file.Stem)) TryDelete(file, Path.GetFileName(path));
        }
        catch (Exception ex)
        {
            AppEvents.SnapshotPruneFailed(_logger, ex.GetType().Name);
        }
    }

    /// <summary>
    /// Renames a written copy to its pending name, trying again up to <see cref="MoveRetries"/> times, 200 ms apart, while
    /// something (a virus scanner, an indexer) holds the new file for a moment.
    /// </summary>
    private static async Task MoveWithRetriesAsync(string from, string to)
    {
        for (var retry = 0; ; retry++)
        {
            try
            {
                File.Move(from, to);
                return;
            }
            catch (IOException) when (retry < MoveRetries)
            {
                await Task.Delay(MoveRetryPause);
            }
        }
    }

    /// <summary>Deletes a file in the folder; a copy takes its <c>-wal</c> and <c>-shm</c> side files with it. A failure is a Warning.</summary>
    private bool TryDelete(FileAndFolder file, string name, bool withSideFiles = false)
    {
        try
        {
            File.Delete(Path.Combine(file.Folder, name));
            if (withSideFiles)
            {
                File.Delete(Path.Combine(file.Folder, name + "-wal"));
                File.Delete(Path.Combine(file.Folder, name + "-shm"));
            }
            return true;
        }
        catch (Exception ex)
        {
            AppEvents.SnapshotFileNotChanged(_logger, name, ex.GetType().Name);
            return false;
        }
    }
}
