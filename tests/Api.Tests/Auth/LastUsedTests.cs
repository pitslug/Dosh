using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using Budgeting.Api.Auth;
using Budgeting.Api.Scheduled;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using static Budgeting.Api.Tests.Auth.AuthTestKit;
using static Budgeting.Api.Tests.Auth.SessionKit;

namespace Budgeting.Api.Tests.Auth;

/// <summary>
/// The day each person last used the app (docs/SPEC.md 4.1d, "Last day used"): written by cookie validation at most once
/// per person per day, as one conditional update that raises no concurrency token and never fails the request.
/// </summary>
public class LastUsedTests
{
    private const string MemberPassword = "member-likes-limes-1";

    private static async Task<(AuthApp App, HttpClient Admin, ManualClock Clock, LastUsedWrites Writes)> AppAsync()
    {
        var clock = new ManualClock { Now = new DateTimeOffset(2026, 12, 5, 2, 0, 0, TimeSpan.Zero) };
        var app = AuthApp.Start(clock: clock);
        var writes = new LastUsedWrites();
        app.Host.Interceptors.Add(writes);
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        return (app, admin, clock, writes);
    }

    private static Task<DateOnly?> StoredDayAsync(AuthApp app, Guid userId) =>
        app.Db(db => db.Set<User>().Where(u => u.Id == userId).Select(u => u.LastUsedOn).SingleAsync());

    private static Task<UserEndpoints.UserResponse> ListedAsync(HttpClient admin, Guid userId) =>
        admin.GetFromJsonAsync<List<UserEndpoints.UserResponse>>("/api/users").ContinueWith(t => t.Result!.Single(u => u.Id == userId));

    [Fact]
    public async Task A_request_on_a_session_records_todays_date_and_the_users_list_shows_it()
    {
        var (app, admin, clock, _) = await AppAsync();
        await using var _ = app;
        var memberId = await CreateUserAsync(admin, "member.one", MemberPassword);
        var cookie = await CookieAsync(app, "member.one", MemberPassword);
        Assert.Null(await StoredDayAsync(app, memberId));

        Assert.Equal(HttpStatusCode.OK, (await Get(app, cookie)).StatusCode);

        Assert.Equal(clock.Today(), await StoredDayAsync(app, memberId));
        Assert.Equal(clock.Today(), (await ListedAsync(admin, memberId)).LastUsedOn);
    }

    [Fact]
    public async Task A_second_request_the_same_day_writes_nothing_and_the_next_day_writes_once_more()
    {
        var (app, admin, clock, writes) = await AppAsync();
        await using var _ = app;
        var memberId = await CreateUserAsync(admin, "member.one", MemberPassword);
        var cookie = await CookieAsync(app, "member.one", MemberPassword);

        await Get(app, cookie);
        Assert.Equal(1, writes.For(memberId));
        for (var i = 0; i < 3; i++) Assert.Equal(HttpStatusCode.OK, (await Get(app, cookie)).StatusCode);
        Assert.Equal(1, writes.For(memberId));

        clock.Now = clock.Now.AddDays(1);
        await Get(app, cookie);
        await Get(app, cookie);

        Assert.Equal(2, writes.For(memberId));
        Assert.Equal(clock.Today(), await StoredDayAsync(app, memberId));
    }

    [Fact]
    public async Task Recording_the_day_raises_no_concurrency_token_and_changes_nothing_else_on_the_user()
    {
        var (app, admin, _, _) = await AppAsync();
        await using var _ = app;
        var memberId = await CreateUserAsync(admin, "member.one", MemberPassword);
        var cookie = await CookieAsync(app, "member.one", MemberPassword);
        var before = await app.Db(db => db.Set<User>().AsNoTracking().SingleAsync(u => u.Id == memberId));

        await Get(app, cookie);

        var after = await app.Db(db => db.Set<User>().AsNoTracking().SingleAsync(u => u.Id == memberId));
        Assert.NotNull(after.LastUsedOn);
        Assert.Equal(before.PasswordRevision, after.PasswordRevision);
        Assert.Equal(before.SessionStamp, after.SessionStamp);
        Assert.Equal(before.InviteEpoch, after.InviteEpoch);
        Assert.Equal(before.LastSignedInAt, after.LastSignedInAt);
        Assert.Equal(before.PasswordHash, after.PasswordHash);
    }

    [Fact]
    public async Task A_write_that_finds_a_later_day_already_stored_leaves_it()
    {
        var (app, admin, clock, writes) = await AppAsync();
        await using var _ = app;
        var memberId = await CreateUserAsync(admin, "member.one", MemberPassword);
        var cookie = await CookieAsync(app, "member.one", MemberPassword);
        var later = clock.Today().AddDays(1);
        // Between cookie validation's read (no day stored) and its write, another request stores a later day.
        writes.Before = (_, userId) => userId == memberId
            ? app.Db(db => db.Set<User>().Where(u => u.Id == memberId).ExecuteUpdateAsync(s => s.SetProperty(u => u.LastUsedOn, later)))
            : Task.CompletedTask;

        Assert.Equal(HttpStatusCode.OK, (await Get(app, cookie)).StatusCode);

        Assert.Equal(1, writes.For(memberId));
        Assert.Equal(later, await StoredDayAsync(app, memberId));
    }

    [Fact]
    public async Task A_write_the_database_rejects_does_not_fail_the_request_and_the_request_still_reads_the_database()
    {
        var (app, admin, clock, writes) = await AppAsync();
        await using var _ = app;
        var adminId = await UserIdAsync(app, AdminUsername);
        await app.Db(db => db.Set<User>().Where(u => u.Id == adminId).ExecuteUpdateAsync(s => s.SetProperty(u => u.LastUsedOn, (DateOnly?)null)));
        writes.Reject = true;

        var response = await admin.GetAsync("/api/users");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var users = await response.Content.ReadFromJsonAsync<List<UserEndpoints.UserResponse>>();
        Assert.Contains(users!, u => u.Id == adminId);
        Assert.True(writes.For(adminId) >= 1);
        Assert.Null(await StoredDayAsync(app, adminId));
        var logged = app.Logs.Lines.Where(l => l.Contains("Day last used not recorded", StringComparison.Ordinal)).ToList();
        // The database itself refused the command, so the logged type is the provider's own exception, never its message.
        var expectedType = Environment.GetEnvironmentVariable("TEST_POSTGRES") is { Length: > 0 } ? "PostgresException" : "SqliteException";
        Assert.Contains(logged, l => l.Contains(adminId.ToString(), StringComparison.OrdinalIgnoreCase) && l.Contains(" " + expectedType, StringComparison.Ordinal));
        Assert.DoesNotContain(app.Logs.Lines, l => l.Contains(LastUsedWrites.RejectedColumn, StringComparison.Ordinal));

        // The next request the same day tries again, since nothing was stored.
        writes.Reject = false;
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(clock.Today(), await StoredDayAsync(app, adminId));
    }

    [Fact]
    public async Task A_cookie_refused_by_validation_records_nothing_even_though_its_session_and_user_were_found()
    {
        var (app, admin, _, writes) = await AppAsync();
        await using var _ = app;
        var memberId = await CreateUserAsync(admin, "member.one", MemberPassword);
        var cookie = await CookieAsync(app, "member.one", MemberPassword);
        // The session row and the user are still there (validation reads both), but the user is turned off.
        await app.Db(db => db.Set<User>().Where(u => u.Id == memberId).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsDisabled, true)));
        var before = writes.For(memberId);

        Assert.Equal(HttpStatusCode.Unauthorized, (await Get(app, cookie)).StatusCode);

        Assert.Equal(before, writes.For(memberId));
        Assert.Null(await StoredDayAsync(app, memberId));
    }

    [Fact]
    public async Task Nothing_is_written_while_the_context_has_a_transaction_open()
    {
        var (app, admin, clock, writes) = await AppAsync();
        await using var _ = app;
        var memberId = await CreateUserAsync(admin, "member.one", MemberPassword);

        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<Budgeting.Api.Data.AppDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync();
            await LastUsed.WriteTodayAsync(scope.ServiceProvider, memberId, null, clock.Today());
            await transaction.CommitAsync();
        }

        Assert.Equal(0, writes.For(memberId));
        Assert.Null(await StoredDayAsync(app, memberId));
    }

    [Fact]
    public async Task The_test_sign_in_scheme_with_no_user_row_records_nothing_and_its_requests_succeed()
    {
        var writes = new LastUsedWrites();
        using var host = new TestHost();
        host.Interceptors.Add(writes);
        var client = host.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/users")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/users")).StatusCode);

        Assert.Equal(0, writes.All);
    }
}

/// <summary>
/// Counts the commands that write <c>LastUsedOn</c>, per user id named in the command. <see cref="Before"/> runs before each
/// such command (another request's effect, interleaved by hand); <see cref="Reject"/> rewrites each into SQL the database
/// itself refuses (a column that does not exist), so the failure comes from the server, not from the interceptor.
/// </summary>
internal sealed class LastUsedWrites : DbCommandInterceptor
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, int> _counts = new();
    private int _inBefore;

    public Func<DbCommand, Guid?, Task>? Before { get; set; }
    public bool Reject { get; set; }
    public const string RejectedColumn = "NoSuchColumn";
    public int All => _counts.Values.Sum() + _unnamed;
    private int _unnamed;

    public int For(Guid userId) => _counts.TryGetValue(userId, out var n) ? n : 0;

    // The update that sets the column, not any command naming it: on Postgres one batch can start with an UPDATE (the
    // roster written unchanged when a user is created) and go on to insert a user row, which lists LastUsedOn.
    private static bool Writes(DbCommand command) =>
        System.Text.RegularExpressions.Regex.IsMatch(command.CommandText, @"\bSET\s+""LastUsedOn""\s*=");

    private static Guid? UserOf(DbCommand command) =>
        command.Parameters.Cast<DbParameter>().Select(p => p.Value is Guid g ? g : Guid.TryParse(p.Value?.ToString(), out var parsed) ? parsed : (Guid?)null)
            .FirstOrDefault(g => g is not null);

    private async Task SeeAsync(DbCommand command)
    {
        if (!Writes(command) || Volatile.Read(ref _inBefore) == 1) return;
        var user = UserOf(command);
        if (user is { } id) _counts.AddOrUpdate(id, 1, (_, n) => n + 1);
        else Interlocked.Increment(ref _unnamed);
        if (Before is { } before)
        {
            Interlocked.Exchange(ref _inBefore, 1);
            try { await before(command, user); } finally { Interlocked.Exchange(ref _inBefore, 0); }
        }
        if (Reject)
        {
            command.CommandText = "UPDATE \"Users\" SET \"" + RejectedColumn + "\" = 1";
            command.Parameters.Clear();
        }
    }

    public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
        InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        await SeeAsync(command);
        return result;
    }

    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
        InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        await SeeAsync(command);
        return result;
    }
}
