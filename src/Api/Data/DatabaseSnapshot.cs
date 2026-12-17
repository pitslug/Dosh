using System.Globalization;
using System.Text;
using Budgeting.Api.Logging;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Budgeting.Api.Data;

/// <summary>
/// A copy of the database taken at start-up before a new version applies its migrations (docs/SPEC.md 6.2), on Postgres
/// only: <c>CREATE DATABASE "&lt;db&gt;_snap_&lt;yyyyMMddHHmmss&gt;" TEMPLATE "&lt;db&gt;"</c>, inside the same server. Taken only
/// when migrations are pending on a database that already has some applied; a fresh database has nothing to protect.
/// "Keep the last good two" (owner, 6 December 2026). Each copy carries a note, its database comment
/// (<see cref="SnapshotNote"/>): <c>pending</c> from when it is taken until a start's database set-up next succeeds, then
/// <c>good</c>. An upgrade attempt takes one copy; while a pending copy exists no new one is taken, so an upgrade that keeps
/// failing (or is killed) reuses it and no pile grows. Every start that sets the database up marks pending copies good
/// and keeps the two good copies with the most migrations applied (<see cref="Settle"/>). A copy whose note cannot be read
/// is never dropped or reused. The note's version is for people only: no rule reads it.
/// The decisions (<see cref="ToReuse"/>, <see cref="Settle"/>) take the provider-neutral <see cref="SnapshotCopy"/>, so
/// sqlite's copies (<see cref="SqliteSnapshot"/>, docs/SPEC.md 4.33) are judged by the same rules.
/// <para>
/// This file is the one place in the running code that runs raw SQL (source guard: <c>BudgetFilterSourceTests</c>). Every
/// statement runs through its own unpooled connection to the server's maintenance database (<c>postgres</c>), never
/// through Entity Framework, and names databases only as quoted identifiers.
/// </para>
/// </summary>
public sealed class DatabaseSnapshot
{
    public const string SettingKey = "DB_SNAPSHOT";

    /// <summary>Postgres's identifier limit (NAMEDATALEN - 1), in bytes.</summary>
    public const int IdentifierLimitBytes = 63;

    /// <summary>What the start-up line says when no snapshot was taken because nothing needed one.</summary>
    public const string NoneTaken = "none";

    /// <summary>What the start-up line says when <see cref="SettingKey"/> is off and migrations ran without a snapshot.</summary>
    public const string SwitchedOff = "off";

    private const string Marker = "_snap_";
    internal const string StampFormat = "yyyyMMddHHmmss";
    internal const int StampLength = 14;
    private const string MaintenanceDatabase = "postgres";
    private const int CopyAttempts = 5;
    private const int NameAttempts = 5;
    private const char NoteSeparator = ';';
    private const char NoteAssign = '=';
    private const int KeepGood = 2;

    private readonly AppDbContext _db;
    private readonly ILogger _logger;
    private readonly TimeProvider _clock;

    public DatabaseSnapshot(AppDbContext db, ILogger logger, TimeProvider clock)
    {
        _db = db;
        _logger = logger;
        _clock = clock;
    }

    // The rules, without a database.

    /// <summary>On when empty; otherwise on or off in any case; null for anything else.</summary>
    public static bool? ParseSetting(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        null or "" or "on" => true,
        "off" => false,
        _ => null,
    };

    /// <summary>
    /// Reads <see cref="SettingKey"/>, stopping start-up on a value it does not know with a fixed Error line naming the
    /// setting (never the value), written before the throw.
    /// </summary>
    public static bool ReadSetting(IConfiguration? configuration, ILogger logger)
    {
        if (ParseSetting(configuration?[SettingKey]) is { } on) return on;
        AppEvents.SnapshotSettingInvalid(logger);
        throw new InvalidOperationException(SettingKey + " must be on or off.");
    }

    /// <summary>A database name a snapshot can be named for: not empty, with no double quote and no NUL.</summary>
    public static bool IsNameUsable(string database) =>
        database.Length > 0 && !database.Contains('"', StringComparison.Ordinal) && !database.Contains((char)0, StringComparison.Ordinal);

    /// <summary>Only with migrations pending on a database that already has at least one applied.</summary>
    public static bool ShouldTake(int pending, int applied) => pending > 0 && applied > 0;

    /// <summary><c>&lt;prefix&gt;_snap_&lt;yyyyMMddHHmmss&gt;</c> in UTC, the prefix the database name cut to fit 63 bytes.</summary>
    public static string NameFor(string database, DateTimeOffset now) =>
        Prefix(database) + Marker + now.UtcDateTime.ToString(StampFormat, CultureInfo.InvariantCulture);

    /// <summary>
    /// Exactly the database's prefix, <c>_snap_</c> and 14 ASCII digits. Compared in code, never with a SQL pattern, in
    /// which <c>_</c> would match any character.
    /// </summary>
    public static bool IsSnapshotOf(string database, string candidate)
    {
        var start = Prefix(database) + Marker;
        if (candidate.Length != start.Length + StampLength || !candidate.StartsWith(start, StringComparison.Ordinal)) return false;
        foreach (var c in candidate.AsSpan(start.Length))
            if (!char.IsAsciiDigit(c)) return false;
        return true;
    }

    /// <summary>
    /// The copies of the database among <paramref name="databases"/> (name and comment), each with its note or null when the
    /// note is missing or unreadable. The database itself and the maintenance database are never copies, even when one is
    /// named like a snapshot. A note names the database it was taken from (<see cref="SnapshotNote.Source"/>): one naming
    /// another database is not a copy of this one, because two databases whose names share their first 43 bytes share a
    /// prefix (<see cref="NameFor"/>). A note that names none (written before notes named their source) is read as it is
    /// only while the prefix is the whole name; for a cut name it is unknown, so such a copy is never reused or dropped. One
    /// limit remains for those older notes alone: a database named exactly <c>P</c> (43 bytes or fewer) beside one whose name
    /// is <c>P</c> and more shares its copies' prefix, so <c>P</c> still reads the longer one's source-less copies as its own
    /// (docs/DEPLOY.md, "Snapshots before an update"). Copies taken from this release on name their source and are never
    /// confused.
    /// </summary>
    public static IReadOnlyList<NotedCopy> NotedCopiesOf(string database, IEnumerable<(string Name, string? Comment)> databases)
    {
        var cut = Prefix(database) != database;
        var copies = new List<NotedCopy>();
        foreach (var (name, comment) in databases)
        {
            if (name == database || name == MaintenanceDatabase || !IsSnapshotOf(database, name)) continue;
            var note = ReadNote(comment);
            if (note?.Source is { } source && source != database) continue;
            if (note is { Source: null } && cut) note = null;
            var stamp = ReadStamp(name[^StampLength..]) ?? DateTimeOffset.MinValue;
            copies.Add(new NotedCopy(note is null
                ? new SnapshotCopy(name, stamp, 0, null, SnapshotState.Unknown)
                : new SnapshotCopy(name, stamp, note.Applied, note.LastMigration, note.State), note));
        }
        return copies;
    }

    /// <summary>The copies of the database on Postgres, read into the provider-neutral record the decisions take (<see cref="NotedCopiesOf"/>).</summary>
    public static IReadOnlyList<SnapshotCopy> CopiesOf(string database, IEnumerable<(string Name, string? Comment)> databases) =>
        NotedCopiesOf(database, databases).Select(c => c.Copy).ToList();

    // The decisions, on the provider-neutral record (docs/SPEC.md 6.2 and 4.33): Postgres reads its notes into it, sqlite its
    // file names (SqliteSnapshot.Read), so one set of rules and tests serves both.

    /// <summary>
    /// The pending copy a start with migrations pending reuses instead of taking a new one: one stamped within a day of
    /// <paramref name="now"/> (a restart loop on a failing upgrade), the fewest migrations applied, a tie to the oldest stamp.
    /// Null when there is none. An older pending copy (an image without the clean-start step ran since) is never reused,
    /// because restoring it would lose everything entered since; nor is an unknown copy.
    /// </summary>
    public static string? ToReuse(IReadOnlyList<SnapshotCopy> copies, DateTimeOffset now)
        => copies.Where(c => c.State == SnapshotState.Pending && IsRecent(c.Stamp, now))
            .OrderBy(c => c.Applied).ThenBy(c => c.Stamp).ThenBy(c => c.Name, StringComparer.Ordinal).Select(c => c.Name).FirstOrDefault();

    /// <summary>Pending copies older than a day (or with a stamp that is not a time): left as they are and never reused. Newest first.</summary>
    public static IReadOnlyList<string> StalePending(IReadOnlyList<SnapshotCopy> copies, DateTimeOffset now) =>
        NewestFirst(copies.Where(c => c.State == SnapshotState.Pending && !IsRecent(c.Stamp, now)));

    private static readonly TimeSpan ReuseWindow = TimeSpan.FromHours(24);

    private static bool IsRecent(DateTimeOffset stamp, DateTimeOffset now) =>
        stamp != DateTimeOffset.MinValue && (now - stamp).Duration() <= ReuseWindow;

    /// <summary>
    /// A stamp of 14 ASCII digits read as a UTC time, or null when it is not one. A Postgres copy named by hand with digits
    /// that are not a time reads as the earliest stamp, so among good copies with equal applied counts it ranks oldest, not by
    /// its digits as before sqlite shared these rules (accepted in review, December 2026; no copy the app takes is named so).
    /// </summary>
    internal static DateTimeOffset? ReadStamp(string digits) =>
        digits.Length == StampLength && digits.All(char.IsAsciiDigit)
        && DateTimeOffset.TryParseExact(digits, StampFormat, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var stamp)
            ? stamp
            : null;

    private static List<string> NewestFirst(IEnumerable<SnapshotCopy> copies) =>
        copies.OrderByDescending(c => c.Stamp).ThenByDescending(c => c.Name, StringComparer.Ordinal).Select(c => c.Name).ToList();

    /// <summary>
    /// What a start whose database set-up succeeded does with the copies: every pending copy becomes good and stays, and so
    /// does <paramref name="taken"/> (the copy this start took or reused); the rest of the good copies fill to two by most
    /// migrations applied, a tie to the newer stamp, and the others are dropped. Unknown copies are only counted. Names
    /// newest first.
    /// </summary>
    public static SettlePlan Settle(IReadOnlyList<SnapshotCopy> copies, string? taken)
    {
        var known = copies.Where(c => c.State != SnapshotState.Unknown).ToList();
        var keep = known.Where(c => c.State == SnapshotState.Pending || c.Name == taken)
            .Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var fill in known.Where(c => !keep.Contains(c.Name))
                     .OrderByDescending(c => c.Applied).ThenByDescending(c => c.Stamp).ThenByDescending(c => c.Name, StringComparer.Ordinal))
        {
            if (keep.Count >= KeepGood) break;
            keep.Add(fill.Name);
        }
        var drop = NewestFirst(known.Where(c => !keep.Contains(c.Name)));
        var markGood = NewestFirst(known.Where(c => c.State == SnapshotState.Pending && keep.Contains(c.Name)));
        return new SettlePlan(markGood, drop, copies.Count - known.Count);
    }

    /// <summary>
    /// The comment a copy carries: <c>state=pending|good;applied=N;last=ID;version=V;source=S</c>, the source database's
    /// name as base64url of its UTF-8 bytes (a name may hold any character but a double quote and NUL), left out when the
    /// note names none.
    /// </summary>
    public static string NoteText(SnapshotNote note)
    {
        var text = string.Join(NoteSeparator,
            "state" + NoteAssign + (note.State == SnapshotState.Pending ? "pending" : "good"),
            "applied" + NoteAssign + note.Applied.ToString(CultureInfo.InvariantCulture),
            "last" + NoteAssign + note.LastMigration,
            "version" + NoteAssign + note.Version);
        return note.Source is null
            ? text
            : text + NoteSeparator + "source" + NoteAssign + Microsoft.AspNetCore.WebUtilities.WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(note.Source));
    }

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>The note in a copy's comment, or null (unknown) when it is missing or not exactly what <see cref="NoteText"/> writes.</summary>
    public static SnapshotNote? ReadNote(string? comment)
    {
        if (string.IsNullOrEmpty(comment)) return null;
        var parts = comment.Split(NoteSeparator);
        if (parts.Length is not (4 or 5)) return null;
        string? source = null;
        if (parts.Length == 5)
        {
            if (Field(parts[4], "source") is not { } encoded) return null;
            try
            {
                source = StrictUtf8.GetString(Microsoft.AspNetCore.WebUtilities.WebEncoders.Base64UrlDecode(encoded));
            }
            catch (Exception e) when (e is FormatException or ArgumentException)
            {
                return null;
            }
            if (source.Length == 0) return null;
        }
        var state = Field(parts[0], "state");
        var applied = Field(parts[1], "applied");
        var last = Field(parts[2], "last");
        var version = Field(parts[3], "version");
        SnapshotState? read = state switch { "pending" => SnapshotState.Pending, "good" => SnapshotState.Good, _ => null };
        if (read is null || last is null || version is null || !Plain(last) || !Plain(version) || applied is null || !applied.All(char.IsAsciiDigit)
            || !int.TryParse(applied, NumberStyles.None, CultureInfo.InvariantCulture, out var count)) return null;
        return new SnapshotNote(read.Value, count, last, version, source);
    }

    private static string? Field(string part, string key)
    {
        var start = key + NoteAssign;
        return part.StartsWith(start, StringComparison.Ordinal) && part.Length > start.Length ? part[start.Length..] : null;
    }

    /// <summary>
    /// A note that can be written as a comment and read back exactly: its migration id and version are not empty and hold no
    /// backslash, separator or NUL, and <see cref="ReadNote"/> gives it back unchanged.
    /// </summary>
    public static bool IsNoteWritable(SnapshotNote note)
        => Plain(note.LastMigration) && Plain(note.Version) && note.Applied >= 0 && ReadNote(NoteText(note)) == note;

    private static bool Plain(string value) =>
        value.Length > 0 && value.IndexOfAny([NoteSeparator, NoteAssign, (char)92, (char)0]) < 0;

    /// <summary>A SQL string literal, single quotes doubled (standard-conforming strings, the default since Postgres 9.1).</summary>
    public static string Literal(string text) => "'" + text.Replace("'", "''", StringComparison.Ordinal) + "'";

    /// <summary>A quoted identifier, double quotes doubled.</summary>
    public static string Quote(string identifier) => '"' + identifier.Replace(@"""", @"""""", StringComparison.Ordinal) + '"';

    private static string Prefix(string database)
    {
        var room = IdentifierLimitBytes - Encoding.UTF8.GetByteCount(Marker) - StampLength;
        var prefix = new StringBuilder();
        var used = 0;
        foreach (var rune in database.EnumerateRunes())
        {
            if (used + rune.Utf8SequenceLength > room) break;
            prefix.Append(rune.ToString());
            used += rune.Utf8SequenceLength;
        }
        return prefix.ToString();
    }

    // The steps, on Postgres.

    /// <summary>
    /// Before migrating, when one is due and the setting is on: reuses a pending copy if there is one, otherwise takes a
    /// copy and notes it pending; returns its name, or null when none is due (a Warning when the setting is off and
    /// migrations are pending). Any failure stops start-up before migrating, with a fixed Error line written before the
    /// throw. A failed migration leaves the copy pending; the next start reuses it.
    /// </summary>
    public async Task<string?> BeforeMigrateAsync(bool settingOn, IReadOnlyList<string> applied, int pending)
    {
        if (!ShouldTake(pending, applied.Count)) return null;
        if (!settingOn)
        {
            AppEvents.SnapshotSkippedBySetting(_logger, pending);
            return null;
        }

        var source = SourceDatabase();
        if (!IsNameUsable(source))
        {
            AppEvents.SnapshotNameUnusable(_logger);
            throw new InvalidOperationException("The database name cannot be used to name a snapshot.");
        }
        var note = new SnapshotNote(SnapshotState.Pending, applied.Count, applied[^1], About.AppVersion.Current, source);
        if (!IsNoteWritable(note))
        {
            AppEvents.SnapshotNoteUnwritable(_logger);
            throw new InvalidOperationException("The snapshot note cannot be written.");
        }

        string? snapshot = null;
        var created = false;
        try
        {
            var now = _clock.GetUtcNow();
            var existing = CopiesOf(source, await DatabasesAsync());
            foreach (var stale in StalePending(existing, now)) AppEvents.SnapshotPendingStale(_logger, stale);
            if (ToReuse(existing, now) is { } reused)
            {
                AppEvents.SnapshotReused(_logger, reused, pending);
                return reused;
            }

            // A copy needs no other session on its source: let go of the app's own idle connections first.
            NpgsqlConnection.ClearPool((NpgsqlConnection)_db.Database.GetDbConnection());
            for (var name = 0; snapshot is null; name++)
            {
                // A name already taken (the clock was set back) moves on a second, a few times.
                var candidate = NameFor(source, now.AddSeconds(name));
                for (var attempt = 1; ; attempt++)
                {
                    try
                    {
                        await RunAsync($"CREATE DATABASE {Quote(candidate)} TEMPLATE {Quote(source)}");
                        snapshot = candidate;
                        created = true;
                        break;
                    }
                    catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.DuplicateDatabase && name < NameAttempts - 1)
                    {
                        break;
                    }
                    catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ObjectInUse && attempt < CopyAttempts)
                    {
                        await Task.Delay(TimeSpan.FromMilliseconds(500 * attempt));
                    }
                }
            }
            await RunAsync($"COMMENT ON DATABASE {Quote(snapshot)} IS {Literal(NoteText(note))}");
        }
        catch (Exception ex)
        {
            // A copy left without its note would be unknown, and never dropped: take it away again.
            if (created && snapshot is not null) await TryDropAsync(snapshot);
            AppEvents.SnapshotFailed(_logger, ex.GetType().Name, (ex as PostgresException)?.SqlState);
            throw new InvalidOperationException("No snapshot could be taken before migrating.", ex);
        }
        AppEvents.SnapshotTaken(_logger, snapshot, pending, note.Version, note.LastMigration);
        return snapshot;
    }

    /// <summary>
    /// After a start's database set-up succeeded (migrated, or nothing pending): marks every pending copy good and drops
    /// good copies beyond the two with the most migrations applied (<see cref="Settle"/>); warns when copies with no readable
    /// note exist. A failure is a Warning and never stops start-up.
    /// </summary>
    public async Task SettleAsync(string? taken)
    {
        try
        {
            var source = SourceDatabase();
            var copies = NotedCopiesOf(source, await DatabasesAsync());
            var plan = Settle(copies.Select(c => c.Copy).ToList(), taken);
            if (plan.Unknown > 0) AppEvents.SnapshotsUnknown(_logger, plan.Unknown);
            foreach (var name in plan.MarkGood)
            {
                var note = copies.Single(c => c.Copy.Name == name).Note! with { State = SnapshotState.Good };
                await RunAsync($"COMMENT ON DATABASE {Quote(name)} IS {Literal(NoteText(note))}");
            }
            if (plan.MarkGood.Count > 0) AppEvents.SnapshotsMarkedGood(_logger, plan.MarkGood.Count);
            var dropped = 0;
            foreach (var name in plan.Drop)
            {
                await RunAsync($"DROP DATABASE IF EXISTS {Quote(name)}");
                dropped++;
            }
            if (dropped > 0) AppEvents.SnapshotsPruned(_logger, dropped);
        }
        catch (Exception ex)
        {
            AppEvents.SnapshotPruneFailed(_logger, ex.GetType().Name);
        }
    }

    private NpgsqlConnectionStringBuilder Configured() => new(_db.Database.GetConnectionString());

    private string SourceDatabase()
    {
        var configured = Configured();
        return configured.Database ?? configured.Username ?? "";
    }

    /// <summary>The configured host, port and credentials, on the maintenance database, unpooled, with no command timeout.</summary>
    private string Maintenance() => new NpgsqlConnectionStringBuilder(Configured().ConnectionString)
    {
        Database = MaintenanceDatabase,
        Pooling = false,
        CommandTimeout = 0,
    }.ConnectionString;

    private async Task RunAsync(string statement)
    {
        await using var connection = new NpgsqlConnection(Maintenance());
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(statement, connection) { CommandTimeout = 0 };
        await command.ExecuteNonQueryAsync();
    }

    private async Task TryDropAsync(string snapshot)
    {
        try
        {
            await RunAsync($"DROP DATABASE IF EXISTS {Quote(snapshot)}");
        }
        catch (Exception ex)
        {
            AppEvents.SnapshotNotDropped(_logger, snapshot, ex.GetType().Name);
        }
    }

    /// <summary>Every database on the server with its comment (null when it has none).</summary>
    private async Task<List<(string Name, string? Comment)>> DatabasesAsync()
    {
        await using var connection = new NpgsqlConnection(Maintenance());
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT datname, shobj_description(oid, 'pg_database') FROM pg_database", connection);
        await using var reader = await command.ExecuteReaderAsync();
        var databases = new List<(string, string?)>();
        while (await reader.ReadAsync()) databases.Add((reader.GetString(0), await reader.IsDBNullAsync(1) ? null : reader.GetString(1)));
        return databases;
    }
}

/// <summary>
/// Where a copy stands: taken before an upgrade attempt that has not yet been followed by a clean start, good, or unknown
/// (its note or name could not be read: never reused or dropped). A note is only ever pending or good.
/// </summary>
public enum SnapshotState
{
    Pending,
    Good,
    Unknown,
}

/// <summary>
/// What a copy's database comment says: its state, how many migrations were applied when it was taken and the last of
/// them, the app version that took it (for people only; no rule reads it), and the database it was taken from (null in a
/// note written before notes named it). Read back by <see cref="DatabaseSnapshot.ReadNote"/>; a comment it cannot read is
/// unknown.
/// </summary>
public sealed record SnapshotNote(SnapshotState State, int Applied, string LastMigration, string Version, string? Source = null);

/// <summary>
/// A copy of the database as the decisions see it, whichever the provider (docs/SPEC.md 4.33): its name, its stamp (UTC;
/// <see cref="DateTimeOffset.MinValue"/> when the name's digits are not a time, so it is never recent), how many migrations
/// were applied when it was taken and the last of them (null when unknown, and always on sqlite, whose names do not carry
/// it), and its state. An unknown copy carries no applied count (0).
/// </summary>
public sealed record SnapshotCopy(string Name, DateTimeOffset Stamp, int Applied, string? LastMigration, SnapshotState State);

/// <summary>A copy on Postgres with the note its comment holds, or null when the note is missing or unreadable.</summary>
public sealed record NotedCopy(SnapshotCopy Copy, SnapshotNote? Note);

/// <summary>What a clean start does with the copies: mark these good, drop these, and how many have an unknown note.</summary>
public sealed record SettlePlan(IReadOnlyList<string> MarkGood, IReadOnlyList<string> Drop, int Unknown);
