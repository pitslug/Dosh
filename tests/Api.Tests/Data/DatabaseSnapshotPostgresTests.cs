#pragma warning disable EF1001 // MigrationsAssembly is internal to EF Core; a test-only migration needs it.
using System.Reflection;
using Budgeting.Api.Data;
using Budgeting.Api.Tests.Budgets;
using Budgeting.Api.Tests.Logging;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Internal;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Budgeting.Api.Tests.Data;

/// <summary>
/// The snapshot taken before a migration (docs/SPEC.md 6.2) on a real Postgres server: skipped unless TEST_POSTGRES is set
/// (CI). Each test has a database of its own, migrated to an earlier migration through an unpooled connection (a copy
/// needs no other session on its source), and runs the app's own start-up step, <see cref="DatabaseSetup.InitialiseAsync"/>.
/// Every database whose name starts with the test's own is dropped afterwards. All data is synthetic.
/// </summary>
public class DatabaseSnapshotPostgresTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 6, 1, 2, 3, TimeSpan.Zero);

    private sealed class SnapshotDatabase : IAsyncDisposable
    {
        private readonly string _server = Environment.GetEnvironmentVariable("TEST_POSTGRES")!;

        public string Name { get; } = "s_" + Guid.NewGuid().ToString("N");

        public string ConnectionString => Connection(Name);

        /// <summary>Pooled, as the app connects in production: a closed connection stays open on the server, idle.</summary>
        public string PooledConnectionString => new NpgsqlConnectionStringBuilder(_server) { Database = Name, Pooling = true }.ConnectionString;

        public string Connection(string database) => new NpgsqlConnectionStringBuilder(_server) { Database = database, Pooling = false }.ConnectionString;

        public AppDbContext Context(string? database = null) =>
            new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(Connection(database ?? Name)).Options);

        public async Task CreateAsync(string? database = null) => await AdminAsync($"CREATE DATABASE \"{database ?? Name}\"");

        public async Task MigrateToAsync(string target)
        {
            await CreateAsync();
            await using var db = Context();
            await db.GetService<IMigrator>().MigrateAsync(target);
        }

        public async Task<List<string>> AppliedAsync(string? database = null)
        {
            await using var db = Context(database);
            return (await db.Database.GetAppliedMigrationsAsync()).ToList();
        }

        /// <summary>Every database on the server whose name starts with this test's database name, itself included.</summary>
        public async Task<List<string>> OursAsync()
        {
            var names = await AdminQueryAsync("SELECT datname FROM pg_database");
            return names.Where(n => n.StartsWith(Name, StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToList();
        }

        public async Task<List<string>> SnapshotsAsync() =>
            (await OursAsync()).Where(n => DatabaseSnapshot.IsSnapshotOf(Name, n)).ToList();

        public async Task CommentAsync(string database, string text) =>
            await AdminAsync($"COMMENT ON DATABASE {DatabaseSnapshot.Quote(database)} IS {DatabaseSnapshot.Literal(text)}");

        public async Task<string?> CommentOfAsync(string database)
        {
            await using var connection = new NpgsqlConnection(Connection("postgres"));
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand("SELECT shobj_description(oid, 'pg_database') FROM pg_database WHERE datname = @name", connection);
            command.Parameters.AddWithValue("name", database);
            return await command.ExecuteScalarAsync() as string;
        }

        private async Task AdminAsync(string sql)
        {
            await using var connection = new NpgsqlConnection(Connection("postgres"));
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }

        private async Task<List<string>> AdminQueryAsync(string sql)
        {
            await using var connection = new NpgsqlConnection(Connection("postgres"));
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(sql, connection);
            await using var reader = await command.ExecuteReaderAsync();
            var rows = new List<string>();
            while (await reader.ReadAsync()) rows.Add(reader.GetString(0));
            return rows;
        }

        public async ValueTask DisposeAsync()
        {
            using (var pooled = new NpgsqlConnection(PooledConnectionString)) NpgsqlConnection.ClearPool(pooled);
            foreach (var name in await OursAsync()) await AdminAsync($"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)");
        }
    }

    /// <summary>A clock that moves a minute every time it is read, so every start names its snapshot differently.</summary>
    private sealed class MinuteClock(DateTimeOffset start) : TimeProvider
    {
        private long _ticks = start.UtcTicks;

        public override DateTimeOffset GetUtcNow() => new(Interlocked.Add(ref _ticks, TimeSpan.TicksPerMinute), TimeSpan.Zero);
    }

    /// <summary>The app's start-up database step, set up as the app sets it up, with the given setting, clock and log.</summary>
    private static async Task StartAsync(SnapshotDatabase database, TimeProvider clock, RecordingLogs logs, string? setting = null, bool failingMigration = false, bool pooled = false)
    {
        var services = new ServiceCollection();
        var settings = new Dictionary<string, string?>();
        if (setting is not null) settings["DB_SNAPSHOT"] = setting;
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());
        services.AddSingleton(clock);
        services.AddLogging(l => l.AddProvider(logs));
        services.AddScoped<CurrentBudget>();
        services.AddDbContext<AppDbContext>(o =>
        {
            o.UseNpgsql(pooled ? database.PooledConnectionString : database.ConnectionString);
            if (failingMigration) o.ReplaceService<IMigrationsAssembly, WithFailingMigration>();
        });
        await using var provider = services.BuildServiceProvider();
        await DatabaseSetup.InitialiseAsync(provider);
    }

    private static List<string> AllMigrations()
    {
        using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql("Host=unused.invalid").Options);
        return db.Database.GetMigrations().ToList();
    }

    [PostgresFact]
    public async Task Start_up_with_a_migration_pending_leaves_a_snapshot_at_the_earlier_migration_and_the_database_fully_migrated()
    {
        var all = AllMigrations();
        await using var database = new SnapshotDatabase();
        await database.MigrateToAsync(all[^2]);
        var logs = new RecordingLogs();

        await StartAsync(database, new MinuteClock(Start), logs);

        var snapshot = Assert.Single(await database.SnapshotsAsync());
        Assert.Equal(all.Take(all.Count - 1), await database.AppliedAsync(snapshot));
        Assert.Equal(all, await database.AppliedAsync());
        var taken = Assert.Single(logs.Where("Database snapshot taken before migrating"));
        Assert.Equal(snapshot, taken["Snapshot"]);
        Assert.Equal(1, taken["PendingMigrations"]);
        Assert.Equal(Budgeting.Api.About.AppVersion.Current, taken["Version"]);
        Assert.Equal(all[^2], taken["LastMigration"]);

        // The note on the snapshot reads back: the running version and what was applied when it was taken.
        var note = DatabaseSnapshot.ReadNote(await database.CommentOfAsync(snapshot));
        Assert.Equal(new SnapshotNote(Budgeting.Api.About.AppVersion.Current, all.Count - 1, all[^2]), note);
    }

    [PostgresFact]
    public async Task Start_up_on_a_pooled_connection_clears_its_own_idle_sessions_before_the_copy()
    {
        var all = AllMigrations();
        await using var database = new SnapshotDatabase();
        await database.MigrateToAsync(all[^2]);
        var logs = new RecordingLogs();

        // Reading what is pending leaves a pooled session open on the database; the copy needs none.
        await StartAsync(database, new MinuteClock(Start), logs, pooled: true);

        Assert.Single(await database.SnapshotsAsync());
        Assert.Equal(all, await database.AppliedAsync());
        Assert.DoesNotContain(logs.Records, r => r.Text.StartsWith("No snapshot of the database could be taken", StringComparison.Ordinal));
    }

    [PostgresFact]
    public async Task A_successful_start_keeps_its_own_snapshot_and_the_newest_other_and_drops_the_rest_by_their_notes()
    {
        var all = AllMigrations();
        await using var database = new SnapshotDatabase();
        await database.MigrateToAsync(all[^2]);
        foreach (var suffix in (string[])["_snap_20200101000000", "_snap_20210101000000", "_snap_20220101000000"])
            await database.CreateAsync(database.Name + suffix);
        // An earlier version's snapshot with a note, and two with none (unknown): none names the running version.
        await database.CommentAsync(database.Name + "_snap_20210101000000", DatabaseSnapshot.NoteText(new SnapshotNote("0.0.1-earlier", 1, all[0])));
        // Not snapshots of this database: kept whatever happens.
        string[] decoys = ["_snap_2020010100000", "Xsnap_20200101000000", "_snap_20200101000000x"];
        foreach (var suffix in decoys) await database.CreateAsync(database.Name + suffix);
        var logs = new RecordingLogs();

        await StartAsync(database, new MinuteClock(Start), logs);

        var snapshots = await database.SnapshotsAsync();
        Assert.Equal(2, snapshots.Count);
        Assert.Equal(database.Name + "_snap_20220101000000", snapshots[0]);
        Assert.StartsWith(database.Name + "_snap_2026", snapshots[1], StringComparison.Ordinal);
        var ours = await database.OursAsync();
        Assert.Contains(database.Name, ours);
        foreach (var suffix in decoys) Assert.Contains(database.Name + suffix, ours);
        Assert.Equal(2, Assert.Single(logs.Where("Older database snapshots dropped"))["Count"]);
    }

    [PostgresFact]
    public async Task A_migration_that_keeps_failing_leaves_the_pre_upgrade_snapshot_in_place_across_restarts_and_no_pile()
    {
        var all = AllMigrations();
        await using var database = new SnapshotDatabase();
        await database.MigrateToAsync(all[^2]);
        var clock = new MinuteClock(Start);

        // First start: the last real migration commits, then the test-only one fails. Something committed, so the snapshot
        // taken before it (the database as it was before the upgrade) stays.
        await Assert.ThrowsAnyAsync<Exception>(() => StartAsync(database, clock, new RecordingLogs(), failingMigration: true));
        var first = Assert.Single(await database.SnapshotsAsync());
        Assert.Equal(all.Take(all.Count - 1), await database.AppliedAsync(first));
        Assert.Equal(all, await database.AppliedAsync());

        // Two restarts on the same failing upgrade: each takes a snapshot, commits nothing and drops its own.
        for (var restart = 0; restart < 2; restart++)
        {
            var logs = new RecordingLogs();
            await Assert.ThrowsAnyAsync<Exception>(() => StartAsync(database, clock, logs, failingMigration: true));
            Assert.Single(logs.Where("Database snapshot taken before migrating"));
            Assert.Equal([first], await database.SnapshotsAsync());
        }
        Assert.Equal(all, await database.AppliedAsync());
    }

    [PostgresFact]
    public async Task Another_session_on_the_database_stops_start_up_with_a_fixed_line_after_the_retries_and_nothing_migrated()
    {
        var all = AllMigrations();
        await using var database = new SnapshotDatabase();
        await database.MigrateToAsync(all[^2]);
        var logs = new RecordingLogs();

        await using (var other = new NpgsqlConnection(database.ConnectionString))
        {
            await other.OpenAsync();
            await Assert.ThrowsAnyAsync<Exception>(() => StartAsync(database, new MinuteClock(Start), logs));
        }

        var refused = Assert.Single(logs.Records, r => r.Level == LogLevel.Error && r.Text.StartsWith("No snapshot of the database could be taken", StringComparison.Ordinal));
        Assert.Equal("PostgresException", refused["FailureType"]);
        Assert.Equal(PostgresErrorCodes.ObjectInUse, refused["SqlState"]);
        Assert.Contains("DB_SNAPSHOT=off", refused.Text, StringComparison.Ordinal);
        Assert.Empty(await database.SnapshotsAsync());
        Assert.Equal(all.Take(all.Count - 1), await database.AppliedAsync());
        if (new NpgsqlConnectionStringBuilder(database.ConnectionString).Password is { Length: > 0 } password)
            Assert.DoesNotContain(password, logs.Everything, StringComparison.Ordinal);
    }

    [PostgresFact]
    public async Task With_the_setting_off_start_up_migrates_with_no_snapshot_and_warns()
    {
        var all = AllMigrations();
        await using var database = new SnapshotDatabase();
        await database.MigrateToAsync(all[^2]);
        var logs = new RecordingLogs();

        await StartAsync(database, new MinuteClock(Start), logs, setting: "off");

        Assert.Empty(await database.SnapshotsAsync());
        Assert.Equal(all, await database.AppliedAsync());
        var warning = Assert.Single(logs.Where("DB_SNAPSHOT is off"));
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Equal(1, warning["PendingMigrations"]);
    }

    [PostgresFact]
    public async Task A_fresh_database_takes_no_snapshot()
    {
        var all = AllMigrations();
        await using var database = new SnapshotDatabase();
        await database.CreateAsync();
        var logs = new RecordingLogs();

        await StartAsync(database, new MinuteClock(Start), logs);

        Assert.Empty(await database.SnapshotsAsync());
        Assert.Equal(all, await database.AppliedAsync());
        Assert.Empty(logs.Where("Database snapshot taken before migrating"));
    }

    [PostgresFact]
    public async Task A_database_with_nothing_pending_takes_no_snapshot()
    {
        await using var database = new SnapshotDatabase();
        await database.MigrateToAsync(AllMigrations()[^1]);
        var logs = new RecordingLogs();

        await StartAsync(database, new MinuteClock(Start), logs);

        Assert.Empty(await database.SnapshotsAsync());
    }

    /// <summary>The app's migrations plus one after them that always fails, for the failing-upgrade test only.</summary>
    private sealed class WithFailingMigration(
        ICurrentDbContext currentContext, IDbContextOptions options, IMigrationsIdGenerator idGenerator,
        IDiagnosticsLogger<DbLoggerCategory.Migrations> logger)
        : MigrationsAssembly(currentContext, options, idGenerator, logger)
    {
        public override IReadOnlyDictionary<string, TypeInfo> Migrations
        {
            get
            {
                var all = base.Migrations.ToDictionary(p => p.Key, p => p.Value);
                all[FailsOnPurpose.Id] = typeof(FailsOnPurpose).GetTypeInfo();
                return all.OrderBy(p => p.Key, StringComparer.Ordinal).ToDictionary(p => p.Key, p => p.Value);
            }
        }
    }

    [DbContext(typeof(AppDbContext))]
    [Migration(Id)]
    private sealed class FailsOnPurpose : Migration
    {
        public const string Id = "29991231000000_FailsOnPurpose";

        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("SELECT 1/0;");
    }
}
