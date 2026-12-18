using Budgeting.Api.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Logging;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Budgeting.Api.Tests.Data;

/// <summary>
/// Write-ahead logging and the clean stop on sqlite (docs/SPEC.md 4.33, "A clean stop, and replacing the file" and
/// "Several connections at once"). Each test works on a file of its own. A test of the stop holds a connection of its own
/// open across it (<see cref="WatchAsync"/>), so the <c>-wal</c> is never removed by a last connection closing (or by
/// another test clearing every pool in the process): only the stop's checkpoint can empty it.
/// </summary>
public sealed class SqliteWalTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"wal-{Guid.NewGuid():N}.db");
    private readonly string _older = Path.Combine(Path.GetTempPath(), $"wal-older-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        foreach (var file in new[] { _path, _path + "-wal", _path + "-shm", _path + "-journal", _older })
            File.Delete(file);
        var snapshots = Path.Combine(Path.GetDirectoryName(_path)!, "snapshots");
        if (Directory.Exists(snapshots))
            foreach (var file in Directory.GetFiles(snapshots, Path.GetFileNameWithoutExtension(_path) + "*"))
                File.Delete(file);
    }

    /// <summary>A host on the file whose connections are pooled, as the app's are.</summary>
    private TestHost PooledHost()
    {
        var host = TestHost.OnSqliteFile(_path);
        host.Settings["DB_SQLITE"] = new SqliteConnectionStringBuilder { DataSource = _path }.ConnectionString;
        return host;
    }

    private string Raw => new SqliteConnectionStringBuilder { DataSource = _path, Pooling = false }.ConnectionString;

    /// <summary>An idle connection of the test's own on the file, holding it open (sqlite opens a file lazily).</summary>
    private async Task<SqliteConnection> WatchAsync()
    {
        var connection = new SqliteConnection(Raw);
        await connection.OpenAsync();
        await RunAsync(connection, "SELECT count(*) FROM sqlite_master");
        return connection;
    }

    private async Task<string> JournalModeAsync()
    {
        await using var connection = new SqliteConnection(Raw);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA journal_mode";
        return (string)(await command.ExecuteScalarAsync())!;
    }

    private static async Task RunAsync(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<List<string>> ProbeRowsAsync(string connectionString)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT x FROM probe ORDER BY x";
        var rows = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync()) rows.Add(reader.GetString(0));
        return rows;
    }

    private void AssertWalEmpty()
    {
        var wal = new FileInfo(_path + "-wal");
        Assert.True(!wal.Exists || wal.Length == 0, $"The -wal holds {(wal.Exists ? wal.Length : 0)} bytes after a graceful stop.");
    }

    [Theory]
    [InlineData("wal", false, true)]
    [InlineData("WAL", false, true)]
    [InlineData("memory", false, false)]
    [InlineData("memory", true, true)]
    [InlineData("MEMORY", true, true)]
    [InlineData("wal", true, false)]
    [InlineData("delete", false, false)]
    [InlineData("truncate", false, false)]
    [InlineData(null, false, false)]
    [InlineData(null, true, false)]
    public void The_journal_mode_answer_is_accepted_only_as_wal_for_a_file_and_memory_in_memory(string? answer, bool inMemory, bool accepted) =>
        Assert.Equal(accepted, SqliteFile.JournalModeAccepted(answer, inMemory));

    [Theory]
    [InlineData("Data Source=a.db", "Data Source=a.db;Default Timeout=30")]
    [InlineData("Data Source=a.db;Default Timeout=1", "Data Source=a.db;Default Timeout=1")]
    [InlineData("Data Source=a.db;command timeout=2", "Data Source=a.db;command timeout=2")]
    public void A_connection_waits_30_seconds_for_a_lock_unless_its_string_sets_a_timeout(string given, string used) =>
        Assert.Equal(used, DatabaseSetup.WithDefaultTimeout(given));

    [Fact]
    public async Task A_file_in_rollback_journal_mode_answers_wal_after_start_up()
    {
        using (var first = TestHost.OnSqliteFile(_path))
            _ = first.CreateClient();
        await using (var connection = new SqliteConnection(Raw))
        {
            await connection.OpenAsync();
            await RunAsync(connection, "PRAGMA journal_mode=DELETE");
        }
        Assert.Equal("delete", await JournalModeAsync());

        using (var second = TestHost.OnSqliteFile(_path))
            _ = second.CreateClient();

        Assert.Equal("wal", await JournalModeAsync());
    }

    [Budgets.SqliteHostFact]
    public async Task The_in_memory_test_host_answers_memory_and_starts()
    {
        using var host = new TestHost();
        _ = host.CreateClient();
        string? mode = null;
        await host.WithDbAsync(async db =>
        {
            var connection = db.Database.GetDbConnection();
            await db.Database.OpenConnectionAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA journal_mode";
            mode = (string?)await command.ExecuteScalarAsync();
        });
        Assert.Equal("memory", mode);
    }

    [Fact]
    public async Task After_a_graceful_stop_the_wal_is_empty()
    {
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var host = PooledHost();
        using var app = host.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
            s.Insert(0, ServiceDescriptor.Singleton<IHostedService>(sp => new WhenStopped(sp, stopped)))));
        var api = new TestApi(app.CreateClient());
        await using var watcher = await WatchAsync();
        await api.CreateAccount("Everyday " + Guid.NewGuid().ToString("N")[..6]);
        Assert.True(new FileInfo(_path + "-wal").Length > 0, "the test needs a -wal holding pages before the stop");

        await StopAsync(app, stopped);

        AssertWalEmpty();
    }

    [Fact]
    public async Task A_service_that_writes_in_its_own_stop_after_the_data_feature_has_stopped_still_leaves_the_wal_empty()
    {
        var written = Guid.NewGuid().ToString("N");
        var walBytes = new TaskCompletionSource<long>();
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var host = PooledHost();
        using var app = host.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            // First in the list, so it stops last: after every feature's own services, as the bank feed schedule and
            // others registered before the data feature do (the host stops services in reverse order).
            s.Insert(0, ServiceDescriptor.Singleton<IHostedService>(sp => new LateWriter(sp, written, walBytes)));
            s.Insert(0, ServiceDescriptor.Singleton<IHostedService>(sp => new WhenStopped(sp, stopped)));
        }));
        _ = app.CreateClient();
        await using var watcher = await WatchAsync();

        await StopAsync(app, stopped);

        Assert.True(walBytes.Task.IsCompleted, "the late writer must have run");
        Assert.True(await walBytes.Task > 0, "the late write must reach the -wal");
        AssertWalEmpty();
        Assert.Contains(written, await ProbeRowsAsync(Raw));
    }

    [Fact]
    public async Task A_stop_whose_checkpoint_a_reader_left_open_blocks_says_so_in_the_log()
    {
        var logs = new Logging.RecordingLogs();
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var host = PooledHost();
        using var app = host.WithWebHostBuilder(b =>
        {
            b.ConfigureLogging(l => l.AddProvider(logs));
            b.ConfigureTestServices(s => s.Insert(0, ServiceDescriptor.Singleton<IHostedService>(sp => new WhenStopped(sp, stopped))));
        });
        var api = new TestApi(app.CreateClient());
        await using var reading = await WatchAsync();
        await api.CreateAccount("Everyday " + Guid.NewGuid().ToString("N")[..6]);
        // A read transaction part way through its rows: the checkpoint cannot truncate the -wal under it.
        await RunAsync(reading, "BEGIN");
        await using var cursor = reading.CreateCommand();
        cursor.CommandText = "SELECT Id FROM Accounts";
        await using var rows = await cursor.ExecuteReaderAsync();
        Assert.True(await rows.ReadAsync());

        await StopAsync(app, stopped);

        Assert.Single(logs.Records, r => r.Level == Microsoft.Extensions.Logging.LogLevel.Warning
            && r.Text.StartsWith("The sqlite database's checkpoint at the stop could not finish", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_copy_restored_by_the_procedure_over_a_file_whose_wal_holds_unwritten_pages_reads_back_exactly()
    {
        using (var host = TestHost.OnSqliteFile(_path))
            _ = host.CreateClient();
        await using (var connection = new SqliteConnection(Raw))
        {
            await connection.OpenAsync();
            await RunAsync(connection, "CREATE TABLE probe (x TEXT NOT NULL)");
            await RunAsync(connection, "INSERT INTO probe VALUES ('old-1'), ('old-2')");
            await RunAsync(connection, "PRAGMA wal_checkpoint(TRUNCATE)");
        }
        File.Copy(_path, _older); // the older copy: a snapshot or a backup

        // Later writes that stay in the -wal: a second connection held open keeps them from being checkpointed when the
        // writer closes. Its -wal and -shm are kept as they stood, as a crash or a kill would leave them.
        var wal = _path + "-wal.kept";
        var shm = _path + "-shm.kept";
        await using (var holder = new SqliteConnection(Raw))
        {
            await holder.OpenAsync();
            await RunAsync(holder, "SELECT count(*) FROM probe"); // opens the file: sqlite opens it lazily
            await using (var writer = new SqliteConnection(Raw))
            {
                await writer.OpenAsync();
                await RunAsync(writer, "PRAGMA wal_autocheckpoint=0");
                await RunAsync(writer, "INSERT INTO probe VALUES ('new-1')");
                await RunAsync(writer, "DELETE FROM probe WHERE x = 'old-1'");
            }
            Assert.True(new FileInfo(_path + "-wal").Length > 0);
            File.Copy(_path + "-wal", wal);
            File.Copy(_path + "-shm", shm);
        }
        try
        {
            File.Copy(wal, _path + "-wal", overwrite: true);
            File.Copy(shm, _path + "-shm", overwrite: true);

            // The procedure (docs/SPEC.md 4.33): Quit; delete -wal and -shm; copy the file over; start.
            File.Delete(_path + "-wal");
            File.Delete(_path + "-shm");
            File.Copy(_older, _path, overwrite: true);
            using (var host = TestHost.OnSqliteFile(_path))
                _ = host.CreateClient();

            Assert.Equal(["old-1", "old-2"], await ProbeRowsAsync(Raw));
        }
        finally
        {
            File.Delete(wal);
            File.Delete(shm);
        }
    }

    /// <summary>
    /// Stops the app as its own stop does (the lifetime's <c>StopApplication</c>, which the program's run answers with one
    /// graceful stop) and waits until it has stopped. Disposing the factory instead stops the host a second time at once,
    /// so the two stops race.
    /// </summary>
    private static Task StopAsync(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> app, TaskCompletionSource stopped)
    {
        app.Services.GetRequiredService<IHostApplicationLifetime>().StopApplication();
        return stopped.Task.WaitAsync(TimeSpan.FromSeconds(30)); // the test's own wait, not a timeout in the app
    }

    /// <summary>Started first, so its stopped callback runs last (they run in reverse order), after the stop's checkpoint.</summary>
    private sealed class WhenStopped(IServiceProvider services, TaskCompletionSource stopped) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken)
        {
            services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopped.Register(() => stopped.TrySetResult());
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    /// <summary>Writes a row in its own stop, after anything stopped before it: the late writer a real install has.</summary>
    private sealed class LateWriter(IServiceProvider services, string value, TaskCompletionSource<long> walBytes) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        private int _stops;

        public async Task StopAsync(CancellationToken cancellationToken)
        {
            if (Interlocked.Exchange(ref _stops, 1) == 1) return; // disposing the factory afterwards stops it again
            await using var scope = services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Database.ExecuteSqlRawAsync("CREATE TABLE IF NOT EXISTS probe (x TEXT NOT NULL)", CancellationToken.None);
            await db.Database.ExecuteSqlAsync($"INSERT INTO probe VALUES ({value})", CancellationToken.None);
            var wal = new FileInfo(new SqliteConnectionStringBuilder(db.Database.GetConnectionString()).DataSource + "-wal");
            walBytes.TrySetResult(wal.Exists ? wal.Length : 0);
        }
    }
}
