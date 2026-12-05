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
/// The two newest snapshots of the database are kept, pruned only after a successful migration. A migration that fails
/// having committed nothing drops the snapshot its start took (it is identical to the database); one that committed some
/// keeps it, so a container restarting on a failing upgrade never loses the copy from before it.
/// <para>
/// This file is the one place in the running code that runs raw SQL (source guard: <c>BudgetFilterSourceTests</c>). Every
/// statement runs through its own unpooled connection to the server's maintenance database (<c>postgres</c>), never
/// through Entity Framework, and names databases only as quoted identifiers.
/// </para>
/// </summary>
public sealed class DatabaseSnapshot
{
    public const string SettingKey = "DB_SNAPSHOT";

    /// <summary>How many snapshots of the database a successful start keeps, the one it took included.</summary>
    public const int KeepCount = 2;

    /// <summary>Postgres's identifier limit (NAMEDATALEN - 1), in bytes.</summary>
    public const int IdentifierLimitBytes = 63;

    /// <summary>What the start-up line says when no snapshot was taken because nothing needed one.</summary>
    public const string NoneTaken = "none";

    /// <summary>What the start-up line says when <see cref="SettingKey"/> is off and migrations ran without a snapshot.</summary>
    public const string SwitchedOff = "off";

    /// <summary>What the start-up line says on sqlite, which is for development only and never takes one.</summary>
    public const string NeverOnSqlite = "never (sqlite)";

    private const string Marker = "_snap_";
    private const string StampFormat = "yyyyMMddHHmmss";
    private const int StampLength = 14;
    private const string MaintenanceDatabase = "postgres";
    private const int CopyAttempts = 5;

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

    /// <summary>The snapshots of the database beyond the <see cref="KeepCount"/> newest, newest first. The stamp sorts by time.</summary>
    public static IReadOnlyList<string> ToPrune(string database, IEnumerable<string> existing) =>
        existing.Where(n => IsSnapshotOf(database, n)).OrderByDescending(n => n, StringComparer.Ordinal).Skip(KeepCount).ToList();

    /// <summary>
    /// After a failed migration: keep the snapshot when some migration committed, or when what was applied cannot be read
    /// (<paramref name="after"/> null); drop it only when the applied list is exactly what it was before the start.
    /// </summary>
    public static bool KeepAfterFailedMigrate(IReadOnlyList<string> before, IReadOnlyList<string>? after) =>
        after is null || !before.SequenceEqual(after, StringComparer.Ordinal);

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
    /// Takes the snapshot when one is due and the setting is on, and returns its name; returns null when none is taken (a
    /// Warning when the setting is off and migrations are pending). Any failure stops start-up before migrating, with a
    /// fixed Error line written before the throw.
    /// </summary>
    public async Task<string?> BeforeMigrateAsync(bool settingOn, int applied, int pending)
    {
        if (!ShouldTake(pending, applied)) return null;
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

        var snapshot = NameFor(source, _clock.GetUtcNow());
        try
        {
            // A copy needs no other session on its source: let go of the app's own idle connections first.
            NpgsqlConnection.ClearPool((NpgsqlConnection)_db.Database.GetDbConnection());
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    await RunAsync($"CREATE DATABASE {Quote(snapshot)} TEMPLATE {Quote(source)}");
                    break;
                }
                catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ObjectInUse && attempt < CopyAttempts)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(500 * attempt));
                }
            }
        }
        catch (Exception ex)
        {
            AppEvents.SnapshotFailed(_logger, ex.GetType().Name, (ex as PostgresException)?.SqlState);
            throw new InvalidOperationException("No snapshot could be taken before migrating.", ex);
        }
        AppEvents.SnapshotTaken(_logger, snapshot, pending);
        return snapshot;
    }

    /// <summary>
    /// After a migration failed: drops the snapshot this start took when nothing committed, otherwise keeps it. Never
    /// throws, so the migration's own failure is what stops start-up.
    /// </summary>
    public async Task AfterFailedMigrateAsync(string snapshot, IReadOnlyList<string> appliedBefore)
    {
        List<string>? after;
        try
        {
            after = (await _db.Database.GetAppliedMigrationsAsync()).ToList();
        }
        catch (Exception)
        {
            after = null;
        }
        if (KeepAfterFailedMigrate(appliedBefore, after))
        {
            AppEvents.SnapshotKeptAfterFailedMigration(_logger, snapshot);
            return;
        }
        try
        {
            await RunAsync($"DROP DATABASE IF EXISTS {Quote(snapshot)}");
            AppEvents.SnapshotDroppedAfterFailedMigration(_logger, snapshot);
        }
        catch (Exception ex)
        {
            AppEvents.SnapshotNotDropped(_logger, snapshot, ex.GetType().Name);
        }
    }

    /// <summary>
    /// After a successful migration: drops the database's snapshots beyond the two newest. A failure is a Warning and never
    /// stops start-up.
    /// </summary>
    public async Task PruneAsync()
    {
        try
        {
            var source = SourceDatabase();
            var dropped = 0;
            foreach (var name in ToPrune(source, await DatabaseNamesAsync()))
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

    private async Task<List<string>> DatabaseNamesAsync()
    {
        await using var connection = new NpgsqlConnection(Maintenance());
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT datname FROM pg_database", connection);
        await using var reader = await command.ExecuteReaderAsync();
        var names = new List<string>();
        while (await reader.ReadAsync()) names.Add(reader.GetString(0));
        return names;
    }
}
