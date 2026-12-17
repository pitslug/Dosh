using System.Data.Common;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Budgeting.Api.Auth;
using Budgeting.Api.Data;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace Budgeting.Api.Tests.Data.SqliteRealFile;

/// <summary>
/// Several connections at once on a real sqlite file (docs/SPEC.md 4.33): the test host shares one connection, so this is
/// where the app's own registration meets another writer. Run in the Linux jobs and again in the Windows job (CI selects
/// this namespace). Every test has a file of its own, and every wait here is the test's own short connection-string
/// timeout, never the app's 30 seconds.
/// </summary>
public sealed class SqliteRealFileTests : IDisposable
{
    private const string BusyWords = "Another change is being saved. Try again in a moment.";

    private readonly string _path = Path.Combine(Path.GetTempPath(), $"realfile-{Guid.NewGuid():N}.db");
    private readonly string _dataDir = Path.Combine(Path.GetTempPath(), $"realfile-data-{Guid.NewGuid():N}");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        foreach (var file in new[] { _path, _path + "-wal", _path + "-shm", _path + "-journal" })
            File.Delete(file);
        if (Directory.Exists(_dataDir)) Directory.Delete(_dataDir, recursive: true);
    }

    private string Raw(int timeoutSeconds) =>
        new SqliteConnectionStringBuilder { DataSource = _path, Pooling = false, DefaultTimeout = timeoutSeconds }.ConnectionString;

    /// <summary>A host on the file; with <paramref name="timeoutSeconds"/>, its connections wait that long for a lock.</summary>
    private TestHost Host(int? timeoutSeconds = null, bool useTestAuth = true)
    {
        var host = TestHost.OnSqliteFile(_path, useTestAuth);
        if (timeoutSeconds is { } seconds) host.Settings["DB_SQLITE"] = Raw(seconds);
        if (!useTestAuth)
        {
            Directory.CreateDirectory(_dataDir);
            host.Settings["DATA_DIR"] = _dataDir;
        }
        return host;
    }

    private static async Task RunAsync(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Another program holding the write lock: <c>BEGIN IMMEDIATE</c> and an uncommitted row.</summary>
    private async Task<SqliteConnection> HoldWriteAsync()
    {
        var connection = new SqliteConnection(Raw(1));
        await connection.OpenAsync();
        await RunAsync(connection, "CREATE TABLE IF NOT EXISTS probe (x TEXT NOT NULL)");
        await RunAsync(connection, "BEGIN IMMEDIATE");
        await RunAsync(connection, "INSERT INTO probe VALUES ('held')");
        return connection;
    }

    [Fact]
    public async Task Two_connections_writing_at_once_both_land_one_after_the_other()
    {
        using (var host = Host())
            _ = host.CreateClient(); // the app makes the file and sets its journal mode
        await using (var setup = new SqliteConnection(Raw(5)))
        {
            await setup.OpenAsync();
            await RunAsync(setup, "CREATE TABLE probe (x TEXT NOT NULL)");
        }

        await using var first = new SqliteConnection(Raw(10));
        await first.OpenAsync();
        await RunAsync(first, "BEGIN IMMEDIATE");
        await RunAsync(first, "INSERT INTO probe VALUES ('first')");

        var second = Task.Run(async () =>
        {
            await using var connection = new SqliteConnection(Raw(10));
            await connection.OpenAsync();
            await RunAsync(connection, "BEGIN IMMEDIATE");
            await RunAsync(connection, "INSERT INTO probe VALUES ('second')");
            await RunAsync(connection, "COMMIT");
        });
        await Task.Delay(300);
        Assert.False(second.IsCompleted); // waiting for the first writer's lock
        await RunAsync(first, "COMMIT");
        await second.WaitAsync(TimeSpan.FromSeconds(30));

        await using var check = new SqliteConnection(Raw(5));
        await check.OpenAsync();
        await using var command = check.CreateCommand();
        command.CommandText = "SELECT group_concat(x, ',') FROM (SELECT x FROM probe ORDER BY rowid)";
        Assert.Equal("first,second", (string?)await command.ExecuteScalarAsync());
    }

    [Fact]
    public async Task A_write_held_past_the_timeout_makes_a_register_save_answer_409_database_busy_and_never_500()
    {
        using var host = Host(timeoutSeconds: 1);
        var api = new TestApi(host.CreateClient());
        var account = await api.CreateAccount("Everyday " + Guid.NewGuid().ToString("N")[..6]);
        var category = await api.Spending();

        await using (await HoldWriteAsync())
        {
            var response = await api.Post("/api/transactions", new { accountId = account, date = "2026-11-15", amountCents = -1234, categoryId = category });

            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("database_busy", body.GetProperty("code").GetString());
            Assert.Equal(BusyWords, body.GetProperty("detail").GetString());
            Assert.True(body.TryGetProperty("traceId", out _));
        }

        // Nothing was saved, and once the lock is gone the same save lands.
        Assert.Equal(0, (await api.Transactions(account)).GetArrayLength());
        await api.CreateTransaction(new { accountId = account, date = "2026-11-15", amountCents = -1234, categoryId = category });
    }

    [Fact]
    public async Task A_read_during_a_held_write_returns_at_once_without_the_uncommitted_change()
    {
        using var host = Host(timeoutSeconds: 1);
        var api = new TestApi(host.CreateClient());
        var name = "Everyday " + Guid.NewGuid().ToString("N")[..6];
        await api.CreateAccount(name);

        await using var held = await HoldWriteAsync();
        await RunAsync(held, $"UPDATE Accounts SET Name = 'renamed by the held write' WHERE Name = '{name}'");

        // A read that waited for the lock would run out of its one second and fail; it answers.
        var accounts = await api.Get("/api/accounts");
        Assert.Contains(accounts.EnumerateArray(), a => a.GetProperty("name").GetString() == name);
    }

    [Fact]
    public async Task With_a_write_held_a_signed_in_read_answers_at_once_and_the_day_last_used_is_left_unchanged()
    {
        await using var app = await SignedInAsync();
        await app.SetDayAsync(null);
        var timeouts = app.Timeouts;

        Stopwatch elapsed;
        HttpResponseMessage response;
        await using (await HoldWriteAsync())
        {
            elapsed = Stopwatch.StartNew();
            response = await app.Client.GetAsync("/api/users");
            elapsed.Stop();
        }

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(3), $"The read took {elapsed.Elapsed}.");
        Assert.Null(await app.DayAsync());
        // The day's write gave up after its own second; every other command of the request kept the request's 30.
        Assert.Contains(timeouts.Seen, s => s.WritesDay && s.Timeout == 1);
        Assert.All(timeouts.Seen.Where(s => !s.WritesDay), s => Assert.Equal(30, s.Timeout));
    }

    [Fact]
    public async Task With_no_write_held_the_day_last_used_moves()
    {
        await using var app = await SignedInAsync();
        await app.SetDayAsync(null);

        Assert.Equal(HttpStatusCode.OK, (await app.Client.GetAsync("/api/users")).StatusCode);

        Assert.Equal(Budgeting.Api.Scheduled.Clock.Today(app.Host.Services.GetRequiredService<TimeProvider>()), await app.DayAsync());
    }

    private async Task<SignedIn> SignedInAsync()
    {
        var timeouts = new CommandTimeouts();
        var host = Host(useTestAuth: false);
        host.Interceptors.Add(timeouts);
        var client = host.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true, BaseAddress = new Uri("https://localhost") });
        await Auth.AuthTestKit.SetUpAdminAsync(client);
        var userId = await SignedIn.InDb(host, db => db.Set<User>().Where(u => u.NormalisedUsername == UsernameRules.Normalise(Auth.AuthTestKit.AdminUsername)).Select(u => u.Id).SingleAsync());
        timeouts.Seen.Clear();
        return new SignedIn(host, client, userId, timeouts);
    }

    private sealed record SignedIn(TestHost Host, HttpClient Client, Guid UserId, CommandTimeouts Timeouts) : IAsyncDisposable
    {
        public static async Task<T> InDb<T>(TestHost host, Func<AppDbContext, Task<T>> action)
        {
            await using var scope = host.Services.CreateAsyncScope();
            return await action(scope.ServiceProvider.GetRequiredService<AppDbContext>());
        }

        public async Task SetDayAsync(DateOnly? day)
        {
            await InDb(Host, db => db.Set<User>().Where(u => u.Id == UserId).ExecuteUpdateAsync(s => s.SetProperty(u => u.LastUsedOn, day)));
            Timeouts.Seen.Clear();
        }

        public Task<DateOnly?> DayAsync() =>
            InDb(Host, db => db.Set<User>().Where(u => u.Id == UserId).Select(u => u.LastUsedOn).SingleAsync());

        public ValueTask DisposeAsync()
        {
            Client.Dispose();
            Host.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>Records each command's timeout, and whether it is the day-last-used update.</summary>
    private sealed class CommandTimeouts : DbCommandInterceptor
    {
        public System.Collections.Concurrent.ConcurrentQueue<(bool WritesDay, int Timeout)> Seen { get; } = new();

        private void See(DbCommand command) =>
            Seen.Enqueue((System.Text.RegularExpressions.Regex.IsMatch(command.CommandText, @"\bSET\s+""LastUsedOn""\s*="), command.CommandTimeout));

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            See(command);
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            See(command);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
        {
            See(command);
            return base.ScalarExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
