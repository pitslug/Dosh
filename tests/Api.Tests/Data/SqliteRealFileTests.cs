using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Budgeting.Api.Auth;
using Budgeting.Api.Data;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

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
    public async Task An_app_save_and_another_connections_write_at_once_both_land_one_after_the_other()
    {
        using var host = Host(timeoutSeconds: 10);
        var api = new TestApi(host.CreateClient());
        var account = await api.CreateAccount("Everyday " + Guid.NewGuid().ToString("N")[..6]);
        var category = await api.Spending();

        var held = await HoldWriteAsync();
        Task<HttpResponseMessage> save;
        await using (held)
        {
            save = api.Post("/api/transactions", new { accountId = account, date = "2026-11-15", amountCents = -1234, categoryId = category });
            await Task.Delay(300);
            Assert.False(save.IsCompleted); // waiting for the other connection's lock
            await RunAsync(held, "COMMIT");
        }

        var response = await save.WaitAsync(TimeSpan.FromSeconds(30)); // the test's own wait
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Single((await api.Transactions(account)).EnumerateArray());
        await using var check = new SqliteConnection(Raw(5));
        await check.OpenAsync();
        await using var command = check.CreateCommand();
        command.CommandText = "SELECT group_concat(x, ',') FROM probe";
        Assert.Equal("held", (string?)await command.ExecuteScalarAsync());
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
    public async Task A_write_lands_while_another_connection_is_part_way_through_reading()
    {
        using var host = Host(timeoutSeconds: 1);
        var api = new TestApi(host.CreateClient());
        await api.CreateAccount("Everyday " + Guid.NewGuid().ToString("N")[..6]);

        // A read transaction stepping through rows, left open. In rollback-journal mode it holds a shared lock that a
        // writer's commit must wait out; with write-ahead logging the write lands at once.
        await using var reading = new SqliteConnection(Raw(1));
        await reading.OpenAsync();
        await RunAsync(reading, "BEGIN");
        await using var cursor = reading.CreateCommand();
        cursor.CommandText = "SELECT Id FROM Accounts";
        await using var rows = await cursor.ExecuteReaderAsync();
        Assert.True(await rows.ReadAsync());

        var written = await api.Post("/api/accounts", new { name = "Second " + Guid.NewGuid().ToString("N")[..6], group = "cash", openingCents = 0, asAt = "2026-11-01" });

        Assert.True(written.IsSuccessStatusCode, $"The write answered {(int)written.StatusCode}.");
    }

    [Fact]
    public async Task A_moves_list_read_during_a_held_write_answers_at_once_and_never_takes_the_write_lock()
    {
        using var host = Host(timeoutSeconds: 1);
        var api = new TestApi(host.CreateClient());
        var category = await api.Spending();

        HttpResponseMessage response;
        await using (await HoldWriteAsync())
            response = await api.GetResponse($"/api/budget/2026-11/categories/{category}/moves");

        // A read's snapshot begins deferred on sqlite: as BEGIN IMMEDIATE it would wait for the write lock and run out.
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task A_valuation_with_a_write_held_answers_database_busy_after_one_wait_and_never_date_taken()
    {
        var starts = new TransactionStarts();
        using var host = Host(timeoutSeconds: 2);
        host.Interceptors.Add(starts);
        var api = new TestApi(host.CreateClient());
        var house = await api.CreateAccount("House " + Guid.NewGuid().ToString("N")[..6], group: "tracking", trackingKind: "property", openingCents: 100_000_00, asAt: "2026-11-01");

        HttpResponseMessage response;
        await using (await HoldWriteAsync())
        {
            Interlocked.Exchange(ref starts.Count, 0);
            response = await api.Post($"/api/accounts/{house}/valuations", new { date = "2026-11-20", amountCents = 110_000_00 });
        }

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("database_busy", body.GetProperty("code").GetString());
        Assert.Equal(BusyWords, body.GetProperty("detail").GetString());
        // One wait: the serialisable transaction was begun once, never tried again. (Counted, not timed: a whole suite's
        // load stretches every wait.)
        Assert.Equal(1, Volatile.Read(ref starts.Count));
    }

    [Fact]
    public async Task A_held_write_on_a_path_outside_the_error_filter_answers_database_busy_through_the_request_log_as_a_refusal()
    {
        var logs = new Logging.RecordingLogs();
        using var host = Host(timeoutSeconds: 1);
        using var app = host.WithWebHostBuilder(b => b.ConfigureLogging(l => l.AddProvider(logs)));
        var client = app.CreateClient();
        _ = await client.GetAsync("/api/budgets");

        HttpResponseMessage response;
        await using (await HoldWriteAsync())
            response = await client.PostAsJsonAsync("/api/budgets", new { name = "Busy " + Guid.NewGuid().ToString("N")[..6] });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("database_busy", body.GetProperty("code").GetString());
        Assert.Equal(BusyWords, body.GetProperty("detail").GetString());
        var trace = body.GetProperty("traceId").GetString();
        Assert.False(string.IsNullOrEmpty(trace));
        var refused = Assert.Single(logs.Where("Request refused"), r => Equals(r.Values["Code"], "database_busy"));
        Assert.Equal(LogLevel.Warning, refused.Level);
        Assert.Equal(trace, refused.Values["Trace"]?.ToString());
        Assert.Empty(logs.Where("Request failed"));
    }

    [Fact]
    public async Task With_a_write_held_a_signed_in_read_answers_and_the_day_last_used_is_left_unchanged()
    {
        await using var app = await SignedInAsync();
        await app.SetDayAsync(null);
        var timeouts = app.Timeouts;

        HttpResponseMessage response;
        await using (await HoldWriteAsync())
            response = await app.Client.GetAsync("/api/users");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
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

    private const string SecondFactorPath = "/api/auth/me/second-factor";

    /// <summary>Two-step sign-in on, for the signed-in administrator: the code after the one used, and the backup codes.</summary>
    private static async Task<(string Code, List<string> Backup)> TurnOnTwoStepAsync(HttpClient client)
    {
        var start = await client.PostAsJsonAsync(SecondFactorPath + "/start", new { currentPassword = Auth.AuthTestKit.AdminPassword });
        var secret = Auth.SecondFactorKit.FromBase32((string)(await Auth.SecondFactorKit.JsonAsync(start))["secret"]!);
        var step = Totp.StepAt(TimeProvider.System.GetUtcNow());
        var confirmed = await client.PostAsJsonAsync(SecondFactorPath + "/confirm", new { code = Totp.CodeAt(secret, step) });
        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        return (Totp.CodeAt(secret, step + 1), await Auth.SecondFactorKit.CodesAsync(confirmed)); // the next step's is accepted already
    }

    [Fact]
    public async Task A_code_is_spent_on_a_connection_of_its_own_and_never_waits_for_the_request_that_sent_it()
    {
        await using var on = await SignedInAsync();
        var (code, backup) = await TurnOnTwoStepAsync(on.Client);

        // A serialisable write after the fresh sign-in, a sign-in, and turning it off: each spends a code first.
        var renewed = await Auth.SecondFactorKit.SendAsync(on.Client, HttpMethod.Post, SecondFactorPath + "/backup-codes",
            new { currentPassword = Auth.AuthTestKit.AdminPassword }, code);
        Assert.True(renewed.IsSuccessStatusCode, await renewed.Content.ReadAsStringAsync());
        var codes = await Auth.SecondFactorKit.CodesAsync(renewed);
        Assert.Empty(codes.Intersect(backup));
        Assert.Equal(HttpStatusCode.NoContent, (await on.Client.PostAsJsonAsync("/api/auth/login",
            new { username = Auth.AuthTestKit.AdminUsername, password = Auth.AuthTestKit.AdminPassword, code = codes[0] })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Auth.SecondFactorKit.SendAsync(on.Client, HttpMethod.Post, SecondFactorPath + "/off",
            new { currentPassword = Auth.AuthTestKit.AdminPassword }, codes[1])).StatusCode);
        Assert.Equal((0, 0), await SignedIn.InDb(on.Host, async db => (await db.Set<SecondFactor>().CountAsync(), await db.Set<BackupCode>().CountAsync())));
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

    /// <summary>Counts database transactions begun.</summary>
    private sealed class TransactionStarts : DbTransactionInterceptor
    {
        public int Count;

        public override ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Count);
            return base.TransactionStartingAsync(connection, eventData, result, cancellationToken);
        }

        public override InterceptionResult<DbTransaction> TransactionStarting(DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result)
        {
            Interlocked.Increment(ref Count);
            return base.TransactionStarting(connection, eventData, result);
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
