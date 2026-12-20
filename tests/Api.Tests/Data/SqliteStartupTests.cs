using Budgeting.Api.Data;
using Budgeting.Api.Tests.Logging;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Budgeting.Api.Tests.Data;

/// <summary>
/// Start-up on sqlite (docs/SPEC.md 4.33): it migrates, as Postgres does; a file a development build made from the model
/// (tables, no migrations history) stops it with a fixed Error line and is left as it was; and the test host itself runs on
/// the migrated schema, copied from a template, so its start-up finds nothing to apply. Each test here builds its own host
/// or context on a file of its own.
/// </summary>
public sealed class SqliteStartupTests : IDisposable
{
    private const string DevelopmentFileWords =
        "This sqlite database was made by a development build and cannot be upgraded. Move it aside and start again.";

    private readonly string _path = Path.Combine(Path.GetTempPath(), $"startup-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        foreach (var file in new[] { _path, _path + "-wal", _path + "-shm", _path + "-journal" })
            File.Delete(file);
    }

    [Fact]
    public async Task Start_up_on_an_empty_sqlite_file_applies_every_sqlite_migration()
    {
        using (var host = TestHost.OnSqliteFile(_path))
            _ = host.CreateClient();

        await using var db = FileContext();
        Assert.NotEmpty(db.Database.GetMigrations());
        Assert.Equal(db.Database.GetMigrations(), await db.Database.GetAppliedMigrationsAsync());
        Assert.Contains("__EFMigrationsHistory", await TableNamesAsync());
    }

    [Fact]
    public async Task A_second_start_on_a_migrated_file_applies_nothing_and_changes_no_schema()
    {
        using (var first = TestHost.OnSqliteFile(_path))
            _ = first.CreateClient();
        SqliteConnection.ClearAllPools();
        var schemaBefore = await SchemaTextAsync();
        var historyBefore = await HistoryAsync();

        var logs = new RecordingLogs();
        using (var second = TestHost.OnSqliteFile(_path))
        using (var logged = second.WithWebHostBuilder(b => b.ConfigureLogging(l => l.AddProvider(logs))))
            _ = logged.CreateClient();

        var ready = Assert.Single(logs.Where("Database ready"));
        Assert.Equal(0, ready["MigrationsApplied"]);
        Assert.Equal(schemaBefore, await SchemaTextAsync());
        Assert.Equal(historyBefore, await HistoryAsync());
    }

    [Fact]
    public async Task A_file_made_by_a_development_build_stops_start_up_with_a_fixed_line_and_is_left_unchanged()
    {
        await using (var db = FileContext())
            await db.Database.EnsureCreatedAsync();
        SqliteConnection.ClearAllPools();
        var before = await File.ReadAllBytesAsync(_path);

        var logs = new RecordingLogs();
        using (var host = TestHost.OnSqliteFile(_path))
        using (var logged = host.WithWebHostBuilder(b => b.ConfigureLogging(l => l.AddProvider(logs))))
            Assert.ThrowsAny<Exception>(() => logged.CreateClient());
        SqliteConnection.ClearAllPools();

        var errors = logs.Records.Where(r => r.Level >= LogLevel.Error && r.Category == "Budgeting.Api.Startup").ToList();
        Assert.True(errors.Count >= 2, string.Join("\n", errors.Select(e => e.Text)));
        Assert.Equal(DevelopmentFileWords, errors[^2].Text);
        Assert.StartsWith("Start-up failed.", errors[^1].Text, StringComparison.Ordinal);
        Assert.Empty(logs.Where("Database ready"));
        Assert.Equal(before, await File.ReadAllBytesAsync(_path));
    }

    [Fact]
    public void An_interceptor_added_to_a_file_host_sees_its_saves()
    {
        var saves = new CountingSaves();
        using var host = TestHost.OnSqliteFile(_path);
        host.Interceptors.Add(saves);
        _ = host.CreateClient(); // start-up seeds the default budget with a save

        Assert.True(saves.Count >= 1, $"{saves.Count} saves seen");
    }

    private sealed class CountingSaves : Microsoft.EntityFrameworkCore.Diagnostics.SaveChangesInterceptor
    {
        public int Count;

        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> SavingChangesAsync(
            Microsoft.EntityFrameworkCore.Diagnostics.DbContextEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Count);
            return ValueTask.FromResult(result);
        }
    }

    [Fact]
    public void The_test_hosts_context_is_the_providers_own_and_its_start_up_found_nothing_to_apply()
    {
        using var app = new LoggedApp();
        _ = app.Client();

        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var postgres = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TEST_POSTGRES"));
        Assert.Equal(postgres ? typeof(AppDbContext) : typeof(SqliteAppDbContext), db.GetType());
        Assert.Equal(db.Database.GetMigrations(), db.Database.GetAppliedMigrations());
        var ready = Assert.Single(app.Logs.Where("Database ready"));
        Assert.Equal(0, ready["MigrationsApplied"]);
    }

    [Theory]
    [InlineData("Data Source=:memory:", true)]
    [InlineData("DataSource=:memory:", true)]
    [InlineData("Data Source=shared;Mode=Memory;Cache=Shared", true)]
    [InlineData("Data Source=budget.db", false)]
    [InlineData("Data Source=C:/data/budget.db;Pooling=False", false)]
    public void A_connection_string_is_in_memory_only_for_the_memory_data_source_or_mode(string connectionString, bool expected) =>
        Assert.Equal(expected, SqliteFile.IsInMemory(connectionString));

    [Fact]
    public async Task Tables_without_a_migrations_history_are_told_apart_from_an_empty_or_a_migrated_file()
    {
        await using var empty = await OpenInMemoryAsync();
        Assert.False(await SqliteFile.HasTablesWithoutHistoryAsync(empty, default));

        await using var created = await OpenInMemoryAsync();
        await using (var db = new SqliteAppDbContext(new DbContextOptionsBuilder<SqliteAppDbContext>().UseSqlite(created).Options))
            await db.Database.EnsureCreatedAsync();
        Assert.True(await SqliteFile.HasTablesWithoutHistoryAsync(created, default));

        await using var migrated = await OpenInMemoryAsync();
        await using (var db = new SqliteAppDbContext(new DbContextOptionsBuilder<SqliteAppDbContext>().UseSqlite(migrated).Options))
            await db.Database.MigrateAsync();
        Assert.False(await SqliteFile.HasTablesWithoutHistoryAsync(migrated, default));
    }

    /// <summary>sqlite makes sqlite_sequence for an AUTOINCREMENT table and keeps it when the table goes: not a table of ours.</summary>
    [Fact]
    public async Task A_file_holding_only_sqlites_sequence_table_has_no_tables_without_history()
    {
        await using var connection = await OpenInMemoryAsync();
        await RunAsync(connection, "CREATE TABLE probe (id INTEGER PRIMARY KEY AUTOINCREMENT, x INTEGER)",
            "INSERT INTO probe (x) VALUES (1)", "DROP TABLE probe");
        Assert.Equal(["sqlite_sequence"], await TableNamesOfAsync(connection));
        Assert.False(await SqliteFile.HasTablesWithoutHistoryAsync(connection, default));
    }

    /// <summary>ANALYZE makes sqlite_stat1 and keeps it when the table it describes goes: not a table of ours.</summary>
    [Fact]
    public async Task A_file_holding_only_sqlites_statistics_table_has_no_tables_without_history()
    {
        await using var connection = await OpenInMemoryAsync();
        await RunAsync(connection, "CREATE TABLE probe (x INTEGER)", "CREATE INDEX probe_x ON probe (x)",
            "INSERT INTO probe (x) VALUES (1), (2)", "ANALYZE", "DROP TABLE probe");
        Assert.Equal(["sqlite_stat1"], await TableNamesOfAsync(connection));
        Assert.False(await SqliteFile.HasTablesWithoutHistoryAsync(connection, default));
    }

    /// <summary>A history table with nothing else (a start cut short after EF Core made it) is no development file: start-up migrates it.</summary>
    [Fact]
    public async Task A_file_holding_only_an_empty_migrations_history_is_migrated_at_start_up()
    {
        await using (var connection = new SqliteConnection($"Data Source={_path};Pooling=False"))
        {
            await connection.OpenAsync();
            await RunAsync(connection,
                "CREATE TABLE [__EFMigrationsHistory] ([MigrationId] TEXT NOT NULL CONSTRAINT [PK___EFMigrationsHistory] PRIMARY KEY, [ProductVersion] TEXT NOT NULL)");
            Assert.Equal(["__EFMigrationsHistory"], await TableNamesOfAsync(connection));
            Assert.False(await SqliteFile.HasTablesWithoutHistoryAsync(connection, default));
        }

        using (var host = TestHost.OnSqliteFile(_path))
            _ = host.CreateClient();

        await using var db = FileContext();
        Assert.Equal(db.Database.GetMigrations(), await db.Database.GetAppliedMigrationsAsync());
    }

    /// <summary>
    /// EF Core 9 and later hold a row in __EFMigrationsLock while they migrate a sqlite file and wait for it without limit, so
    /// a start killed part-way would leave every later one waiting forever. Start-up clears it: one server uses a file.
    /// </summary>
    [Fact]
    public async Task A_migration_lock_left_by_a_start_cut_short_does_not_stop_the_next_one()
    {
        await using (var connection = new SqliteConnection($"Data Source={_path};Pooling=False"))
        {
            await connection.OpenAsync();
            await RunAsync(connection, LockTable, "INSERT INTO \"__EFMigrationsLock\" VALUES (1, '2026-12-20 00:00:00+00:00')");
            // Killed on its first start, before the history was made: still not a development build's file.
            Assert.False(await SqliteFile.HasTablesWithoutHistoryAsync(connection, default));
        }

        var start = Task.Run(() =>
        {
            using var host = TestHost.OnSqliteFile(_path);
            _ = host.CreateClient();
        });
        var finished = await Task.WhenAny(start, Task.Delay(TimeSpan.FromMinutes(1))) == start;
        if (!finished)
        {
            // Let the waiting start go before the file is deleted.
            await using var free = new SqliteConnection($"Data Source={_path};Pooling=False");
            await free.OpenAsync();
            await RunAsync(free, "DELETE FROM \"__EFMigrationsLock\"");
            await start;
        }
        Assert.True(finished, "Start-up waited for a lock nobody holds.");

        await using var db = FileContext();
        Assert.Equal(db.Database.GetMigrations(), await db.Database.GetAppliedMigrationsAsync());
    }

    private const string LockTable =
        "CREATE TABLE \"__EFMigrationsLock\" (\"Id\" INTEGER NOT NULL CONSTRAINT \"PK___EFMigrationsLock\" PRIMARY KEY, \"Timestamp\" TEXT NOT NULL)";

    /// <summary>
    /// What EF Core's transactions do on a sqlite file (S0's finding, kept for 4.33's several connections): beginning one
    /// takes the write lock at once (BEGIN IMMEDIATE), so a second writer waits, and with a one-second timeout is refused
    /// as busy (code 5). The control: a deferred transaction lets the other connection write.
    /// </summary>
    [Fact]
    public async Task An_ef_transaction_on_a_sqlite_file_takes_the_write_lock_when_it_begins()
    {
        await using (var setup = FileContext())
            await setup.Database.MigrateAsync();

        await using (var a = FileContext())
        await using (var tx = await a.Database.BeginTransactionAsync())
        {
            await using var b = new SqliteConnection($"Data Source={_path};Default Timeout=1;Pooling=False");
            await b.OpenAsync();
            await using var write = b.CreateCommand();
            write.CommandText = "CREATE TABLE probe_one (x INTEGER)";
            var refused = await Assert.ThrowsAsync<SqliteException>(() => write.ExecuteNonQueryAsync());
            Assert.Equal(5, refused.SqliteErrorCode);
        }

        await using var deferred = new SqliteConnection($"Data Source={_path};Pooling=False");
        await deferred.OpenAsync();
        await using var held = deferred.BeginTransaction(deferred: true);
        await using var other = new SqliteConnection($"Data Source={_path};Default Timeout=1;Pooling=False");
        await other.OpenAsync();
        await using var control = other.CreateCommand();
        control.CommandText = "CREATE TABLE probe_two (x INTEGER)";
        await control.ExecuteNonQueryAsync();
    }

    private static async Task RunAsync(SqliteConnection connection, params string[] statements)
    {
        foreach (var sql in statements)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync();
        }
    }

    private static async Task<List<string>> TableNamesOfAsync(SqliteConnection connection)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' ORDER BY name";
        var names = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync()) names.Add(reader.GetString(0));
        return names;
    }

    private static async Task<SqliteConnection> OpenInMemoryAsync()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        return connection;
    }

    private SqliteAppDbContext FileContext() =>
        new(new DbContextOptionsBuilder<SqliteAppDbContext>().UseSqlite($"Data Source={_path};Pooling=False").Options);

    private async Task<List<string>> TableNamesAsync() =>
        (await QueryAsync("SELECT name FROM sqlite_master WHERE type = 'table' ORDER BY name")).ToList();

    private async Task<string> SchemaTextAsync() =>
        string.Join("|", await QueryAsync("SELECT type || ' ' || name || ' ' || coalesce(sql, '') FROM sqlite_master ORDER BY type, name"));

    private async Task<string> HistoryAsync() =>
        string.Join("|", await QueryAsync("SELECT MigrationId || ' ' || ProductVersion FROM __EFMigrationsHistory ORDER BY MigrationId"));

    private async Task<List<string>> QueryAsync(string sql)
    {
        await using var connection = new SqliteConnection($"Data Source={_path};Mode=ReadOnly;Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        var rows = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync()) rows.Add(reader.GetString(0));
        return rows;
    }
}
