using System.Text.RegularExpressions;
using Budgeting.Api.Data;
using Budgeting.Api.Tests.Logging;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Budgeting.Api.Tests.Data;

/// <summary>
/// The snapshot before a migration on sqlite (docs/SPEC.md 4.33): copies are files in <c>snapshots</c> beside the database,
/// their note carried in the name, written first under a <c>.partial</c> name no rule judges. Real-file tests each use a
/// folder of their own and <see cref="TestHost.OnSqliteFile"/>.
/// </summary>
public sealed class SqliteSnapshotTests : IDisposable
{
    private static readonly DateTimeOffset At = new(2026, 12, 6, 1, 2, 3, TimeSpan.Zero);
    private const string EarlierMigration = "00000000000000_Earlier";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"snapshot-{Guid.NewGuid():N}");
    private string DbPath => Path.Combine(_dir, "budget.db");
    private string Snapshots => Path.Combine(_dir, "snapshots");

    public SqliteSnapshotTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    // Names.

    [Fact]
    public void A_copys_name_carries_its_stamp_in_utc_its_applied_count_and_its_state()
    {
        Assert.Equal("budget_snap_20261206010203_40_pending.db", SqliteSnapshot.NameFor("budget", At, 40, SnapshotState.Pending));
        Assert.Equal("budget_snap_20261206010203_41_good.db", SqliteSnapshot.NameFor("budget", At.ToOffset(TimeSpan.FromHours(10)), 41, SnapshotState.Good));
        Assert.Equal("budget_snap_20261206010203.partial", SqliteSnapshot.PartialNameFor("budget", At.ToOffset(TimeSpan.FromHours(10))));
    }

    [Theory]
    [InlineData(SnapshotState.Pending, 40)]
    [InlineData(SnapshotState.Good, 0)]
    public void A_copys_name_reads_back_as_written(SnapshotState state, int applied)
    {
        var name = SqliteSnapshot.NameFor("budget", At, applied, state);

        Assert.Equal(new SnapshotCopy(name, At, applied, null, state), SqliteSnapshot.Read(name, "budget"));
    }

    [Theory]
    [InlineData("budget_snap_2026120601020_40_good.db")]
    [InlineData("budget_snap_202612060102031_40_good.db")]
    [InlineData("budget_snap_20261399010203_40_good.db")]
    [InlineData("budget_snap_2026120601020x_40_good.db")]
    [InlineData("budget_snap_20261206010203_x_good.db")]
    [InlineData("budget_snap_20261206010203_-1_good.db")]
    [InlineData("budget_snap_20261206010203_99999999999_good.db")]
    [InlineData("budget_snap_20261206010203_40_later.db")]
    [InlineData("budget_snap_20261206010203_40_Good.db")]
    public void A_name_of_the_shape_whose_parts_do_not_read_is_unknown(string name)
    {
        var copy = SqliteSnapshot.Read(name, "budget");

        Assert.NotNull(copy);
        Assert.Equal(SnapshotState.Unknown, copy.State);
        Assert.Equal(name, copy.Name);
    }

    [Theory]
    [InlineData("other_snap_20261206010203_40_good.db")]
    [InlineData("budget_snap_20261206010203_40_good.db-wal")]
    [InlineData("budget_snap_20261206010203_40_good.db-journal")]
    [InlineData("budget_snap_20261206010203.partial")]
    [InlineData("budget_snap_20261206010203_40_good_x.db")]
    [InlineData("budget_snap_20261206010203_40.db")]
    [InlineData("budget_snap__40_good.db")]
    [InlineData("budget.db")]
    [InlineData("budgetsnap_20261206010203_40_good.db")]
    public void A_name_of_another_shape_is_never_judged(string name) => Assert.Null(SqliteSnapshot.Read(name, "budget"));

    [Theory]
    [InlineData("budget_snap_20261206010203.partial", true)]
    [InlineData("budget_snap_2026120601020.partial", false)]
    [InlineData("budget_snap_2026120601020x.partial", false)]
    [InlineData("other_snap_20261206010203.partial", false)]
    [InlineData("budget_snap_20261206010203_1_pending.db", false)]
    [InlineData("budget.partial", false)]
    public void Only_a_partial_of_exactly_the_shape_is_a_leftover(string name, bool expected) =>
        Assert.Equal(expected, SqliteSnapshot.IsLeftoverPartial(name, "budget"));

    // Real files.

    [Fact]
    public async Task A_start_with_migrations_pending_copies_the_file_beside_it_before_migrating_then_marks_the_copy_good()
    {
        await PrepareEarlierFileAsync();

        var logs = Start();

        var copy = Assert.Single(Directory.GetFileSystemEntries(Snapshots));
        Assert.Matches(new Regex(@"^budget_snap_\d{14}_1_good\.db$"), Path.GetFileName(copy));
        Assert.Equal(["before the upgrade"], await ReadMarkersAsync(copy));
        Assert.Equal([EarlierMigration], await HistoryAsync(copy));
        Assert.Contains("SqliteInitial", string.Join(" ", await HistoryAsync(DbPath)));
        Assert.Single(logs.Where("Database snapshot taken before migrating"));
        Assert.Equal(Path.GetFileName(copy), Assert.Single(logs.Where("Database ready"))["Snapshot"]);
        // The snapshot's own lines name the copy by file name, never its folder (the database line's File is the start-up summary's).
        Assert.All(logs.Records.Where(r => !r.Text.StartsWith("Database ready", StringComparison.Ordinal)),
            r => Assert.DoesNotContain(_dir, r.Text, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task While_a_copy_is_written_only_a_partial_exists_so_a_copy_cut_short_is_never_judged()
    {
        await PrepareEarlierFileAsync();
        string[]? during = null;
        await using var db = FileContext();
        var applied = (await db.Database.GetAppliedMigrationsAsync()).ToList();
        var snapshot = new SqliteSnapshot(db, NullLogger.Instance, TimeProvider.System)
        {
            WhileCopying = () => during = Directory.GetFileSystemEntries(Snapshots).Select(Path.GetFileName).ToArray()!,
        };

        var taken = await snapshot.BeforeMigrateAsync(true, applied, pending: 1);

        Assert.NotNull(during);
        var partial = Assert.Single(during);
        Assert.True(SqliteSnapshot.IsLeftoverPartial(partial, "budget"), partial);
        Assert.Null(SqliteSnapshot.Read(partial, "budget"));
        Assert.Equal(SnapshotState.Pending, SqliteSnapshot.Read(taken!, "budget")!.State);
        Assert.Equal([taken], Directory.GetFileSystemEntries(Snapshots).Select(Path.GetFileName));
    }

    [Fact]
    public async Task A_pending_copy_is_reused_whatever_it_holds_which_is_why_a_copy_is_written_under_another_name_first()
    {
        await PrepareEarlierFileAsync();
        Directory.CreateDirectory(Snapshots);
        var cutShort = SqliteSnapshot.NameFor("budget", DateTimeOffset.UtcNow.AddHours(-1), 1, SnapshotState.Pending);
        await File.WriteAllBytesAsync(Path.Combine(Snapshots, cutShort), [1, 2, 3]);

        var logs = Start();

        Assert.Single(logs.Where("Database snapshot reused before migrating"));
        Assert.Empty(logs.Where("Database snapshot taken before migrating"));
        Assert.Equal([cutShort.Replace("_pending.db", "_good.db", StringComparison.Ordinal)],
            Directory.GetFileSystemEntries(Snapshots).Select(Path.GetFileName));
    }

    [Fact]
    public async Task A_leftover_partial_is_deleted_at_start_and_other_files_are_left()
    {
        Start();
        Directory.CreateDirectory(Snapshots);
        var leftover = Path.Combine(Snapshots, SqliteSnapshot.PartialNameFor("budget", At));
        await File.WriteAllBytesAsync(leftover, [1, 2, 3]);
        var other = Path.Combine(Snapshots, "budget_snap_2026.partial");
        await File.WriteAllBytesAsync(other, [1]);
        var notes = Path.Combine(Snapshots, "notes.txt");
        await File.WriteAllTextAsync(notes, "kept");

        Start();

        Assert.False(File.Exists(leftover));
        Assert.True(File.Exists(other));
        Assert.True(File.Exists(notes));
        Assert.Equal(2, Directory.GetFileSystemEntries(Snapshots).Length);
    }

    [Fact]
    public async Task A_copy_that_cannot_be_marked_good_is_a_warning_and_start_up_goes_on()
    {
        Start();
        Directory.CreateDirectory(Snapshots);
        var pending = Path.Combine(Snapshots, SqliteSnapshot.NameFor("budget", At, 1, SnapshotState.Pending));
        await File.WriteAllBytesAsync(pending, [1, 2, 3]);
        Directory.CreateDirectory(Path.Combine(Snapshots, SqliteSnapshot.NameFor("budget", At, 1, SnapshotState.Good)));

        var logs = Start();

        Assert.Single(logs.Where("Database ready"));
        var warning = Assert.Single(logs.Where("A database snapshot file could not be renamed or deleted"));
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Equal(Path.GetFileName(pending), warning["Snapshot"]);
        Assert.True(File.Exists(pending));
    }

    [Fact]
    public async Task A_copy_that_cannot_be_taken_stops_start_up_before_any_migration_with_a_fixed_line()
    {
        await PrepareEarlierFileAsync();
        await File.WriteAllTextAsync(Snapshots, "a file where the folder would go");

        var logs = new RecordingLogs();
        using (var host = TestHost.OnSqliteFile(DbPath))
        using (var logged = host.WithWebHostBuilder(b => b.ConfigureLogging(l => l.AddProvider(logs))))
            Assert.ThrowsAny<Exception>(() => logged.CreateClient());
        SqliteConnection.ClearAllPools();

        var error = Assert.Single(logs.Where("No snapshot of the database could be taken before migrating"));
        Assert.Equal(LogLevel.Error, error.Level);
        Assert.False(string.IsNullOrEmpty((string?)error["FailureType"]));
        Assert.Contains("DB_SNAPSHOT=off", error.Text, StringComparison.Ordinal);
        Assert.Empty(logs.Where("Database ready"));
        Assert.Equal([EarlierMigration], await HistoryAsync(DbPath));
    }

    [Fact]
    public async Task With_the_setting_off_no_copy_is_taken_and_the_line_says_off()
    {
        await PrepareEarlierFileAsync();

        var logs = Start(("DB_SNAPSHOT", "off"));

        Assert.False(Directory.Exists(Snapshots));
        Assert.Single(logs.Where("DB_SNAPSHOT is off"));
        Assert.Equal("off", Assert.Single(logs.Where("Database ready"))["Snapshot"]);
        Assert.Contains("SqliteInitial", string.Join(" ", await HistoryAsync(DbPath)));
    }

    [Fact]
    public void A_start_with_nothing_to_protect_takes_none_and_the_line_says_none()
    {
        var logs = Start();

        Assert.False(Directory.Exists(Snapshots));
        Assert.Equal("none", Assert.Single(logs.Where("Database ready"))["Snapshot"]);
    }

    [Fact]
    public async Task An_unknown_copy_is_never_dropped_and_good_copies_are_pruned_to_two()
    {
        Start();
        Directory.CreateDirectory(Snapshots);
        var unknown = Path.Combine(Snapshots, "budget_snap_20200101000000_x_good.db");
        string[] good =
        [
            SqliteSnapshot.NameFor("budget", At.AddDays(-3), 1, SnapshotState.Good),
            SqliteSnapshot.NameFor("budget", At.AddDays(-2), 1, SnapshotState.Good),
            SqliteSnapshot.NameFor("budget", At.AddDays(-1), 1, SnapshotState.Good),
        ];
        foreach (var name in good.Append(Path.GetFileName(unknown)))
            await File.WriteAllBytesAsync(Path.Combine(Snapshots, name), [1]);

        var logs = Start();

        Assert.True(File.Exists(unknown));
        Assert.False(File.Exists(Path.Combine(Snapshots, good[0])));
        Assert.True(File.Exists(Path.Combine(Snapshots, good[1])));
        Assert.True(File.Exists(Path.Combine(Snapshots, good[2])));
        Assert.Single(logs.Where("Database snapshots with no readable note are kept and never reused"));
    }

    [Fact]
    public async Task An_in_memory_data_source_never_takes_a_snapshot()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new SqliteAppDbContext(new DbContextOptionsBuilder<SqliteAppDbContext>().UseSqlite(connection).Options);
        var snapshot = new SqliteSnapshot(db, NullLogger.Instance, TimeProvider.System);
        var before = Directory.GetFileSystemEntries(Environment.CurrentDirectory);

        Assert.Null(await snapshot.BeforeMigrateAsync(true, [EarlierMigration], pending: 1));
        Assert.Null(await snapshot.SettleAsync(null));
        Assert.Equal(before, Directory.GetFileSystemEntries(Environment.CurrentDirectory));
    }

    [Theory]
    [InlineData("Data Source=file:budget.db")]
    [InlineData("Data Source=FILE:budget.db?cache=shared")]
    [InlineData("Data Source=file::memory:?cache=shared")]
    [InlineData("Data Source=file:budget.db?mode=memory")]
    public async Task A_file_uri_data_source_takes_no_snapshot_and_says_so_once(string connectionString)
    {
        var logs = new RecordingLogs();
        await using var db = new SqliteAppDbContext(new DbContextOptionsBuilder<SqliteAppDbContext>().UseSqlite(connectionString).Options);
        var snapshot = new SqliteSnapshot(db, logs.CreateLogger("Budgeting.Api.Startup"), TimeProvider.System);
        var before = Directory.GetFileSystemEntries(Environment.CurrentDirectory);

        Assert.Null(await snapshot.BeforeMigrateAsync(true, [EarlierMigration], pending: 1));
        Assert.Null(await snapshot.SettleAsync(null));

        var warning = Assert.Single(logs.Where("No snapshot is taken for a sqlite data source given as a file: address"));
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Equal(before, Directory.GetFileSystemEntries(Environment.CurrentDirectory));
    }

    [Theory]
    [InlineData("Data Source=shared;Mode=Memory")]
    [InlineData("Data Source=shared;mode=memory")]
    [InlineData("Data Source=shared;MODE=MEMORY;Cache=Shared")]
    public async Task Memory_mode_in_any_spelling_takes_no_snapshot(string connectionString)
    {
        await using var db = new SqliteAppDbContext(new DbContextOptionsBuilder<SqliteAppDbContext>().UseSqlite(connectionString).Options);
        var snapshot = new SqliteSnapshot(db, NullLogger.Instance, TimeProvider.System);
        var before = Directory.GetFileSystemEntries(Environment.CurrentDirectory);

        Assert.Null(await snapshot.BeforeMigrateAsync(true, [EarlierMigration], pending: 1));
        Assert.Equal(before, Directory.GetFileSystemEntries(Environment.CurrentDirectory));
    }

    [Fact]
    public async Task A_copys_stamp_is_the_injected_clocks_and_a_taken_name_moves_it_on_a_second_four_times()
    {
        await PrepareEarlierFileAsync();
        Directory.CreateDirectory(Snapshots);
        for (var i = 0; i < 4; i++)
            Directory.CreateDirectory(Path.Combine(Snapshots, SqliteSnapshot.NameFor("budget", At.AddSeconds(i), 1, SnapshotState.Pending)));
        await using var db = FileContext();
        var snapshot = new SqliteSnapshot(db, NullLogger.Instance, new FixedClock(At));

        var taken = await snapshot.BeforeMigrateAsync(true, [EarlierMigration], pending: 1);

        Assert.Equal(SqliteSnapshot.NameFor("budget", At.AddSeconds(4), 1, SnapshotState.Pending), taken);
        Assert.True(File.Exists(Path.Combine(Snapshots, taken!)));
    }

    [Fact]
    public async Task Five_taken_names_stop_start_up_with_the_fixed_line_and_nothing_is_overwritten()
    {
        await PrepareEarlierFileAsync();
        Directory.CreateDirectory(Snapshots);
        var taken = Enumerable.Range(0, 5)
            .Select(i => Path.Combine(Snapshots, SqliteSnapshot.NameFor("budget", At.AddSeconds(i), 1, SnapshotState.Pending))).ToList();
        foreach (var path in taken)
        {
            Directory.CreateDirectory(path);
            await File.WriteAllTextAsync(Path.Combine(path, "inside.txt"), "kept");
        }
        var logs = new RecordingLogs();
        await using var db = FileContext();
        var snapshot = new SqliteSnapshot(db, logs.CreateLogger("Budgeting.Api.Startup"), new FixedClock(At));

        await Assert.ThrowsAsync<InvalidOperationException>(() => snapshot.BeforeMigrateAsync(true, [EarlierMigration], pending: 1));

        var error = Assert.Single(logs.Where("No snapshot of the database could be taken before migrating"));
        Assert.Equal(LogLevel.Error, error.Level);
        Assert.Equal(taken.Order(StringComparer.Ordinal), Directory.GetFileSystemEntries(Snapshots).Order(StringComparer.Ordinal));
        Assert.All(taken, path => Assert.Equal("kept", File.ReadAllText(Path.Combine(path, "inside.txt"))));
    }

    [Fact]
    public async Task A_deleted_copy_takes_its_wal_and_shm_files_with_it()
    {
        Start();
        Directory.CreateDirectory(Snapshots);
        string[] good =
        [
            SqliteSnapshot.NameFor("budget", At.AddDays(-3), 1, SnapshotState.Good),
            SqliteSnapshot.NameFor("budget", At.AddDays(-2), 1, SnapshotState.Good),
            SqliteSnapshot.NameFor("budget", At.AddDays(-1), 1, SnapshotState.Good),
        ];
        foreach (var name in good)
            foreach (var suffix in new[] { "", "-wal", "-shm" })
                await File.WriteAllBytesAsync(Path.Combine(Snapshots, name + suffix), [1]);

        Start();

        Assert.False(File.Exists(Path.Combine(Snapshots, good[0])));
        Assert.False(File.Exists(Path.Combine(Snapshots, good[0] + "-wal")));
        Assert.False(File.Exists(Path.Combine(Snapshots, good[0] + "-shm")));
        Assert.True(File.Exists(Path.Combine(Snapshots, good[1] + "-wal")));
        Assert.True(File.Exists(Path.Combine(Snapshots, good[2] + "-shm")));
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    // Helpers.

    private RecordingLogs Start(params (string Key, string Value)[] settings)
    {
        var logs = new RecordingLogs();
        using (var host = TestHost.OnSqliteFile(DbPath))
        {
            foreach (var (key, value) in settings) host.Settings[key] = value;
            using var logged = host.WithWebHostBuilder(b => b.ConfigureLogging(l => l.AddProvider(logs)));
            _ = logged.CreateClient();
        }
        SqliteConnection.ClearAllPools();
        return logs;
    }

    /// <summary>A file one (made-up) migration in, with the app's migration still to apply and a row that must survive in the copy.</summary>
    private async Task PrepareEarlierFileAsync()
    {
        await using var connection = new SqliteConnection(Unpooled(DbPath));
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText =
            @"CREATE TABLE ""__EFMigrationsHistory"" (""MigrationId"" TEXT NOT NULL CONSTRAINT ""PK___EFMigrationsHistory"" PRIMARY KEY, ""ProductVersion"" TEXT NOT NULL);"
            + $@" INSERT INTO ""__EFMigrationsHistory"" VALUES ('{EarlierMigration}', '8.0.0');"
            + " CREATE TABLE marker (words TEXT NOT NULL); INSERT INTO marker VALUES ('before the upgrade');";
        await command.ExecuteNonQueryAsync();
    }

    private SqliteAppDbContext FileContext() =>
        new(new DbContextOptionsBuilder<SqliteAppDbContext>().UseSqlite(Unpooled(DbPath)).Options);

    private static string Unpooled(string path) => new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ConnectionString;

    private static Task<List<string>> ReadMarkersAsync(string path) => ColumnAsync(path, "SELECT words FROM marker");

    private static Task<List<string>> HistoryAsync(string path) =>
        ColumnAsync(path, @"SELECT ""MigrationId"" FROM ""__EFMigrationsHistory"" ORDER BY ""MigrationId""");

    private static async Task<List<string>> ColumnAsync(string path, string sql)
    {
        await using var connection = new SqliteConnection(Unpooled(path));
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        var values = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync()) values.Add(reader.GetString(0));
        return values;
    }
}
