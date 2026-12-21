using Budgeting.Api.Tests.Logging;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace Budgeting.Api.Tests.Data;

/// <summary>
/// One server per sqlite file (docs/SPEC.md 4.33 "The migration lock"): the server takes a lock file beside the database
/// before it looks at the file, and holds it for its life, so a second server on the same file stops with a fixed Error
/// line before it reads, snapshots, clears EF Core's migration lock or migrates anything.
/// </summary>
public sealed class SqliteServerLockTests : IDisposable
{
    private const string HeldWords =
        "Another server is already using this sqlite database, so start-up stopped. Only one server may use a database file at a time.";

    private readonly string _path = Path.Combine(Path.GetTempPath(), $"server-lock-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        foreach (var file in new[] { _path, _path + "-wal", _path + "-shm", _path + ".lock" })
            File.Delete(file);
    }

    [Fact]
    public async Task A_second_server_on_the_same_file_stops_with_a_fixed_line_while_the_first_runs()
    {
        using var first = TestHost.OnSqliteFile(_path);
        _ = first.CreateClient();

        var logs = new RecordingLogs();
        using (var second = TestHost.OnSqliteFile(_path))
        using (var logged = second.WithWebHostBuilder(b => b.ConfigureLogging(l => l.AddProvider(logs))))
            Assert.ThrowsAny<Exception>(() => logged.CreateClient());

        var errors = logs.Records.Where(r => r.Level >= LogLevel.Error && r.Category == "Budgeting.Api.Startup").ToList();
        Assert.True(errors.Count >= 2, string.Join("\n", errors.Select(e => e.Text)));
        Assert.Equal(HeldWords, errors[^2].Text);
        Assert.StartsWith("Start-up failed.", errors[^1].Text, StringComparison.Ordinal);
        Assert.Empty(logs.Where("Database ready"));
        // The first still works.
        Assert.Equal(System.Net.HttpStatusCode.OK, (await first.CreateClient().GetAsync("/api/health")).StatusCode);
    }

    [Fact]
    public async Task Once_the_first_server_has_stopped_the_next_one_starts()
    {
        using (var first = TestHost.OnSqliteFile(_path))
            _ = first.CreateClient();

        using var next = TestHost.OnSqliteFile(_path);
        Assert.Equal(System.Net.HttpStatusCode.OK, (await next.CreateClient().GetAsync("/api/health")).StatusCode);
        Assert.True(File.Exists(_path + ".lock"));
    }

    [Fact]
    public async Task A_second_server_stops_before_it_clears_a_migration_lock_the_first_may_hold()
    {
        using var first = TestHost.OnSqliteFile(_path);
        _ = first.CreateClient();
        // A lock row as EF Core holds one while it migrates: a second server must never take it away.
        await using (var connection = new SqliteConnection($"Data Source={_path};Pooling=False"))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText =
                "CREATE TABLE IF NOT EXISTS \"__EFMigrationsLock\" (\"Id\" INTEGER NOT NULL CONSTRAINT \"PK___EFMigrationsLock\" PRIMARY KEY, \"Timestamp\" TEXT NOT NULL);"
                + "INSERT INTO \"__EFMigrationsLock\" VALUES (1, '2026-12-21 00:00:00+00:00');";
            await command.ExecuteNonQueryAsync();
        }

        using (var second = TestHost.OnSqliteFile(_path))
            Assert.ThrowsAny<Exception>(() => second.CreateClient());

        await using var check = new SqliteConnection($"Data Source={_path};Pooling=False");
        await check.OpenAsync();
        await using var count = check.CreateCommand();
        count.CommandText = "SELECT COUNT(*) FROM \"__EFMigrationsLock\"";
        Assert.Equal(1L, Convert.ToInt64(await count.ExecuteScalarAsync()));
    }

    [Fact]
    public void A_lock_file_that_cannot_be_opened_for_another_reason_stops_start_up_as_a_failure_not_as_held()
    {
        Directory.CreateDirectory(_path + ".lock");
        try
        {
            var logs = new RecordingLogs();
            using (var host = TestHost.OnSqliteFile(_path))
            using (var logged = host.WithWebHostBuilder(b => b.ConfigureLogging(l => l.AddProvider(logs))))
                Assert.ThrowsAny<Exception>(() => logged.CreateClient());

            Assert.DoesNotContain(logs.Records, r => r.Text == HeldWords);
        }
        finally
        {
            Directory.Delete(_path + ".lock");
        }
    }

    [Fact]
    public void Only_the_systems_sharing_violation_counts_as_held()
    {
        var sharing = OperatingSystem.IsWindows() ? unchecked((int)0x80070020) : OperatingSystem.IsMacOS() ? 35 : 11;
        Assert.True(Budgeting.Api.Data.SqliteServerLock.HeldElsewhere(new IOException("held", sharing)));
        Assert.False(Budgeting.Api.Data.SqliteServerLock.HeldElsewhere(new IOException("disk full", unchecked((int)0x80070070))));
        Assert.False(Budgeting.Api.Data.SqliteServerLock.HeldElsewhere(new IOException("no space", 28)));
        Assert.False(Budgeting.Api.Data.SqliteServerLock.HeldElsewhere(new IOException("other")));
    }
}
