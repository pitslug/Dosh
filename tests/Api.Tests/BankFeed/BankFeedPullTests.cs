using System.Net;
using System.Text.Json.Nodes;
using Budgeting.Api.BankFeed;
using Budgeting.Api.Tests.Budgets;
using Budgeting.Api.Transactions;
using Budgeting.Api.Undo;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Budgeting.Api.Tests.BankFeed;

/// <summary>
/// Pulling posted transactions (docs/SPEC.md 4.18 "Pulling" and "When openfeed refuses"), against <see cref="StubOpenfeed"/>
/// with a seeded working connection and link. All values are synthetic.
/// </summary>
public class BankFeedPullTests
{
    private const string Bank = "acct-pull-1";

    private static JsonObject Pending(string id) { var t = StubOpenfeed.Transaction(id); t["status"] = "PENDING"; return t; }

    private static JsonObject Dated(string id, string posted, string amount = "-12.34", string merchant = "Invented Shop")
    {
        var t = StubOpenfeed.Transaction(id, amount: amount);
        t["postedDateTime"] = posted;
        t["merchantName"] = merchant;
        return t;
    }

    [Fact]
    public async Task New_rows_arrive_uncleared_waiting_for_approval_with_the_payees_last_category_and_a_second_pull_adds_nothing()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var account = await PullKit.AccountAsync(app);
        var category = await api.Spending();
        // The payee's last category comes from a row typed by hand.
        await api.CreateTransaction(new { accountId = account, date = "2026-11-01", amountCents = -100, payeeName = "Invented Shop", categoryId = category });
        var connection = await PullKit.SeedConnectionAsync(app);
        var link = await PullKit.LinkAsync(app, connection, account, Bank);
        var before = new JsonObject[] { Dated("tx-old", "2026-10-30T01:00:00Z") };
        app.Openfeed.TransactionPages.Add([Dated("tx-1", "2026-11-02T01:00:00Z"), Dated("tx-2", "2026-11-03T01:00:00Z", "-5.00", "Invented Bakery"), Pending("tx-p"), .. before]);

        var first = await PullKit.PullAsync(app, connection);

        var rows = await PullKit.RowsAsync(app, account);
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r =>
        {
            Assert.Equal(TransactionState.Uncleared, r.State);
            Assert.True(r.NeedsApproval);
        });
        var shop = rows.Single(r => r.AmountCents == -1234);
        Assert.Equal(category, shop.CategoryId);
        Assert.Equal("INVENTED SHOP 0001", shop.Memo);
        Assert.Equal(new DateOnly(2026, 11, 2), shop.Date);
        Assert.Null(rows.Single(r => r.AmountCents == -500).CategoryId);
        var counts = first.Links[link];
        Assert.Equal((2, 0, 1, 1), (counts.Created, counts.AlreadyIn, counts.Pending, counts.BeforeStart));
        var stored = await PullKit.LinkRowAsync(app, link);
        Assert.Equal(new DateOnly(2026, 11, 3), stored.NewestPostedDate);
        Assert.NotNull(stored.LastPullAt);

        var second = await PullKit.PullAsync(app, connection);

        Assert.Equal(2, (await PullKit.RowsAsync(app, account)).Count);
        Assert.Equal((0, 2), (second.Links[link].Created, second.Links[link].AlreadyIn));
        // Nothing private in the log: no token, amount, payee, memo or bank account id.
        foreach (var secret in new[] { StubOpenfeed.RefreshToken, StubOpenfeed.RotatedRefreshToken, StubOpenfeed.AccessToken, Bank, "Invented Shop",
                     "Invented Bakery", "INVENTED SHOP", "12.34", "5.00", StubOpenfeed.BodyMarker, StubOpenfeed.GrantId })
            Assert.DoesNotContain(secret, app.Logs.All);
        Assert.Contains(link.ToString(), app.Logs.All);
    }

    [Fact]
    public async Task A_row_the_person_deleted_stays_deleted()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        var link = await PullKit.LinkAsync(app, connection, account, Bank);
        app.Openfeed.TransactionPages.Add([Dated("tx-1", "2026-11-02T01:00:00Z")]);
        await PullKit.PullAsync(app, connection);
        var row = Assert.Single(await PullKit.RowsAsync(app, account));
        await api.Ok(api.Delete($"/api/transactions/{row.Id}"));

        var again = await PullKit.PullAsync(app, connection);

        Assert.Empty(await PullKit.RowsAsync(app, account));
        Assert.Equal((0, 1), (again.Links[link].Created, again.Links[link].PreviouslyDeleted));
    }

    [Theory]
    [InlineData(null, "2026-11-01")]
    [InlineData("2026-11-05", "2026-11-01")]
    [InlineData("2026-11-15", "2026-11-01")]
    [InlineData("2026-11-16", "2026-11-02")]
    [InlineData("2026-11-20", "2026-11-06")]
    public async Task The_window_starts_14_days_before_the_newest_posted_date_and_never_before_the_start_date(string? newest, string oldest)
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        await PullKit.LinkAsync(app, connection, account, Bank, newest is null ? null : DateOnly.Parse(newest, System.Globalization.CultureInfo.InvariantCulture));

        await PullKit.PullAsync(app, connection);

        var call = Assert.Single(PullKit.DataCalls(app), r => r.Uri.AbsolutePath == PullKit.DataPath(Bank, "transactions"));
        Assert.Equal(oldest, QueryHelpers.ParseQuery(call.Uri.Query)["oldestDate"].ToString());
    }

    [Fact]
    public async Task A_rotated_refresh_token_is_saved_before_the_first_data_call()
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        await PullKit.LinkAsync(app, connection, account, Bank);
        // The first data call fails in a way nothing in the pull expects, so nothing after it runs: what is stored then is
        // what was stored before it.
        var dataCalls = 0;
        app.Openfeed.Intercept = uri =>
        {
            if (uri.GetLeftPart(UriPartial.Authority) != StubOpenfeed.Api) return null;
            dataCalls++;
            throw new InvalidOperationException("Synthetic failure.");
        };

        await Assert.ThrowsAnyAsync<Exception>(() => PullKit.PullAsync(app, connection));

        Assert.Equal(1, dataCalls);
        Assert.Equal(StubOpenfeed.RotatedRefreshToken, app.Service<BankFeedTokens>().Unprotect((await PullKit.ConnectionAsync(app, connection))!.RefreshTokenProtected));
    }

    [Fact]
    public async Task One_links_unexpected_failure_never_stops_the_other_links_and_is_recorded_as_trouble()
    {
        await using var app = BankFeedApp.Start();
        var first = await PullKit.AccountAsync(app);
        var second = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        var firstLink = await PullKit.LinkAsync(app, connection, first, "acct-first", linkedAt: DateTimeOffset.UtcNow.AddDays(-2));
        await PullKit.LinkAsync(app, connection, second, "acct-second", linkedAt: DateTimeOffset.UtcNow.AddDays(-1));
        app.Openfeed.TransactionPages.Add([Dated("tx-1", "2026-11-02T01:00:00Z")]);
        // The first link's read fails in a way nothing in the pull expects; the link after it is still pulled.
        app.Openfeed.Intercept = uri => uri.AbsolutePath == PullKit.DataPath("acct-first", "transactions")
            ? throw new InvalidOperationException("Synthetic failure.")
            : null;

        var summary = await PullKit.PullAsync(app, connection);

        Assert.Empty(await PullKit.RowsAsync(app, first));
        Assert.Single(await PullKit.RowsAsync(app, second));
        Assert.False(summary.Links.ContainsKey(firstLink));
        Assert.Null((await PullKit.LinkRowAsync(app, firstLink)).LastPullAt);
        Assert.NotNull((await PullKit.ConnectionAsync(app, connection))!.TroubleSince);
        Assert.Contains(app.Logs.Lines, l => l.Contains("Bank feed link pull failed " + firstLink + " InvalidOperationException", StringComparison.Ordinal));
        Assert.DoesNotContain("Synthetic failure", app.Logs.All, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_lone_surrogate_in_one_field_of_the_banks_answer_costs_that_field_and_the_link_keeps_moving()
    {
        await using var app = BankFeedApp.Start();
        var first = await PullKit.AccountAsync(app);
        var second = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        var firstLink = await PullKit.LinkAsync(app, connection, first, "acct-first", linkedAt: DateTimeOffset.UtcNow.AddDays(-2));
        await PullKit.LinkAsync(app, connection, second, "acct-second", linkedAt: DateTimeOffset.UtcNow.AddDays(-1));
        app.Openfeed.TransactionPages.Add([Dated("tx-1", "2026-11-02T01:00:00Z")]);
        var lone = "x" + (char)92 + "uD800y";
        app.Openfeed.Intercept = uri => uri.AbsolutePath == PullKit.DataPath("acct-first", "transactions")
            ? StubOpenfeed.Response(HttpStatusCode.OK, "{\"data\":["
                + "{\"transactionId\":\"t1\",\"status\":\"POSTED\",\"amount\":\"-3.00\",\"postedDateTime\":\"2026-11-04T01:00:00Z\",\"merchantName\":\"Invented Cafe\",\"description\":\"" + lone + "\"},"
                + "{\"transactionId\":\"" + lone + "\",\"status\":\"POSTED\",\"amount\":\"-4.00\",\"postedDateTime\":\"2026-11-05T01:00:00Z\"}"
                + "],\"links\":{}}")
            : null;

        var view = await BankFeedApp.Json(await PullKit.SyncAsync(app, app.Client(), first));

        // The row with the unreadable description lands without a memo; the one with an unreadable id is skipped; the
        // link is pulled and its newest posted date moves, so the next pull does not stop on the same answer again.
        Assert.Equal("working", (string?)view["state"]);
        var row = Assert.Single(await PullKit.RowsAsync(app, first));
        Assert.Equal(-300L, row.AmountCents);
        Assert.True(string.IsNullOrEmpty(row.Memo), row.Memo);
        Assert.Single(await PullKit.RowsAsync(app, second));
        var link = await PullKit.LinkRowAsync(app, firstLink);
        Assert.NotNull(link.LastPullAt);
        Assert.Equal(new DateOnly(2026, 11, 4), link.NewestPostedDate);
        Assert.Null((await PullKit.ConnectionAsync(app, connection))!.TroubleSince);
    }

    [Theory]
    [InlineData(401, "invalid_client")]
    [InlineData(401, "")]
    [InlineData(400, "invalid_client")]
    public async Task A_refresh_refused_for_anything_but_a_revoked_grant_is_temporary_trouble_not_a_reconnect(int status, string error)
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        var link = await PullKit.LinkAsync(app, connection, account, Bank, lastPullAt: DateTimeOffset.UtcNow.AddHours(-30));
        app.Openfeed.Answer(new Uri(StubOpenfeed.TokenEndpoint).AbsolutePath, (HttpStatusCode)status,
            error.Length == 0 ? null : new JsonObject { ["error"] = error }.ToJsonString());

        await PullKit.PullAsync(app, connection);

        var stored = (await PullKit.ConnectionAsync(app, connection))!;
        Assert.Equal(BankConnectionState.Working, stored.State);
        Assert.NotNull(stored.TroubleSince);
        // A lasting client-authentication problem still shows: a link not pulled for 24 hours is not updating.
        Assert.Equal(BankLinkState.NotUpdating, (await PullKit.LinkRowAsync(app, link)).State);
    }

    /// <summary>
    /// Runs a step around each save that writes a connection's refresh token (the rotated token's save and its retries),
    /// numbered from 1: <c>before</c> just before it reaches the database, <c>after</c> once it has committed.
    /// </summary>
    private sealed class TokenSaves(Func<int, Task>? before = null, Func<int, Task>? after = null) : SaveChangesInterceptor
    {
        private int _count;

        private static bool WritesToken(DbContext? db) => db is not null && db.ChangeTracker.Entries<BankConnection>()
            .Any(e => e.State == EntityState.Modified && e.Property(c => c.RefreshTokenProtected).IsModified);

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (WritesToken(eventData.Context))
            {
                var n = Interlocked.Increment(ref _count);
                if (before is not null) await before(n);
            }
            return result;
        }

        public override async ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            if (after is not null) await after(Volatile.Read(ref _count));
            return result;
        }
    }

    /// <summary>Another writer saves the connection meanwhile: a trouble time and a raised revision, its token untouched.</summary>
    private static Task OtherWriterAsync(BankFeedApp app, Guid connection) => app.DbIn(async db =>
    {
        var row = await db.Set<BankConnection>().SingleAsync(c => c.Id == connection);
        row.TroubleSince = DateTimeOffset.UtcNow;
        row.SetState(row.State, DateTimeOffset.UtcNow);
        await db.SaveChangesAsync();
    }, null);

    private static string StoredToken(BankFeedApp app, BankConnection row) => app.Service<BankFeedTokens>().Unprotect(row.RefreshTokenProtected)!;

    private const string SaveLost = "Bank feed save lost DbUpdateConcurrencyException";

    [Fact]
    public async Task A_rotated_token_save_that_committed_before_its_answer_was_lost_is_taken_as_saved()
    {
        var once = 0;
        await using var app = BankFeedApp.Start();
        app.Host.Interceptors.Add(new TokenSaves(after: n => n == 1 && Interlocked.Exchange(ref once, 1) == 0
            ? throw new DbUpdateException("Synthetic: committed, but the answer was lost.")
            : Task.CompletedTask));
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        await PullKit.LinkAsync(app, connection, account, Bank);
        app.Openfeed.TransactionPages.Add([Dated("tx-1", "2026-11-02T01:00:00Z")]);

        await PullKit.PullAsync(app, connection);

        var stored = (await PullKit.ConnectionAsync(app, connection))!;
        Assert.Equal(StubOpenfeed.RotatedRefreshToken, StoredToken(app, stored));
        Assert.Single(await PullKit.RowsAsync(app, account));
        Assert.DoesNotContain(app.Logs.Lines, l => l.Contains("Bank feed save lost", StringComparison.Ordinal) || l.Contains("refresh token not saved", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_connection_removed_while_its_rotated_token_save_failed_is_not_brought_back()
    {
        Guid connection = default;
        BankFeedApp? held = null;
        await using var app = BankFeedApp.Start();
        held = app;
        app.Host.Interceptors.Add(new TokenSaves(before: async n =>
        {
            if (n != 1) return;
            await held!.DbIn(async db =>
            {
                // As Remove connection does: its links first, then the connection.
                db.RemoveRange(await db.Set<BankLink>().Where(l => l.ConnectionId == connection).ToListAsync());
                db.Remove(await db.Set<BankConnection>().SingleAsync(c => c.Id == connection));
                await db.SaveChangesAsync();
            }, null);
            throw new DbUpdateException("Synthetic transient failure.");
        }));
        var account = await PullKit.AccountAsync(app);
        connection = await PullKit.SeedConnectionAsync(app);
        await PullKit.LinkAsync(app, connection, account, Bank);

        await PullKit.PullAsync(app, connection);

        Assert.Null(await PullKit.ConnectionAsync(app, connection));
        Assert.Contains(app.Logs.Lines, l => l.Contains(SaveLost, StringComparison.Ordinal));
        Assert.Empty(PullKit.DataCalls(app));
    }

    [Fact]
    public async Task A_rotated_token_save_that_failed_never_overwrites_a_connection_another_writer_saved_meanwhile()
    {
        Guid connection = default;
        BankFeedApp? held = null;
        await using var app = BankFeedApp.Start();
        held = app;
        app.Host.Interceptors.Add(new TokenSaves(before: async n =>
        {
            if (n != 1) return;
            await OtherWriterAsync(held!, connection);
            throw new DbUpdateException("Synthetic transient failure.");
        }));
        var account = await PullKit.AccountAsync(app);
        connection = await PullKit.SeedConnectionAsync(app);
        await PullKit.LinkAsync(app, connection, account, Bank);

        await PullKit.PullAsync(app, connection);

        var stored = (await PullKit.ConnectionAsync(app, connection))!;
        Assert.Equal(StubOpenfeed.RefreshToken, StoredToken(app, stored)); // the other writer's row stands
        Assert.NotNull(stored.TroubleSince);
        Assert.Contains(app.Logs.Lines, l => l.Contains(SaveLost, StringComparison.Ordinal));
        Assert.Empty(PullKit.DataCalls(app));
    }

    [Fact]
    public async Task A_retry_that_clashes_with_another_writer_is_lost_and_overwrites_nothing()
    {
        Guid connection = default;
        BankFeedApp? held = null;
        await using var app = BankFeedApp.Start();
        held = app;
        app.Host.Interceptors.Add(new TokenSaves(before: async n =>
        {
            if (n == 1) throw new DbUpdateException("Synthetic transient failure.");
            // The retry has read the row at the revision the pull read; another writer saves before the retry does.
            if (n == 2) await OtherWriterAsync(held!, connection);
        }));
        var account = await PullKit.AccountAsync(app);
        connection = await PullKit.SeedConnectionAsync(app);
        await PullKit.LinkAsync(app, connection, account, Bank);

        await PullKit.PullAsync(app, connection);

        var stored = (await PullKit.ConnectionAsync(app, connection))!;
        Assert.Equal(StubOpenfeed.RefreshToken, StoredToken(app, stored));
        Assert.NotNull(stored.TroubleSince);
        Assert.Contains(app.Logs.Lines, l => l.Contains(SaveLost, StringComparison.Ordinal));
        Assert.Empty(PullKit.DataCalls(app));
    }

    [Fact]
    public async Task A_rotated_token_that_cannot_be_saved_after_every_try_is_logged_and_the_pull_fails()
    {
        await using var app = BankFeedApp.Start();
        app.Host.Interceptors.Add(new TokenSaves(before: _ => throw new DbUpdateException("Synthetic lasting failure.")));
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        await PullKit.LinkAsync(app, connection, account, Bank);

        await Assert.ThrowsAsync<DbUpdateException>(() => PullKit.PullAsync(app, connection));

        Assert.Equal(StubOpenfeed.RefreshToken, StoredToken(app, (await PullKit.ConnectionAsync(app, connection))!));
        Assert.Contains(app.Logs.Lines, l => l.Contains($"Bank feed rotated refresh token not saved {connection} DbUpdateException", StringComparison.Ordinal));
        Assert.DoesNotContain("Synthetic lasting failure", app.Logs.All, StringComparison.Ordinal);
        Assert.Empty(PullKit.DataCalls(app));
    }

    [Fact]
    public async Task A_rotated_refresh_token_whose_save_fails_once_is_saved_again_and_the_pull_goes_on()
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        await PullKit.LinkAsync(app, connection, account, Bank);
        app.Openfeed.TransactionPages.Add([Dated("tx-1", "2026-11-02T01:00:00Z")]);
        app.BeforeSave.Arm(db => db.ChangeTracker.Entries<BankConnection>().Any(e => e.State == EntityState.Modified && e.Property(c => c.RefreshTokenProtected).IsModified),
            () => throw new DbUpdateException("Synthetic transient failure."));

        await PullKit.PullAsync(app, connection);

        var stored = (await PullKit.ConnectionAsync(app, connection))!;
        Assert.Equal(StubOpenfeed.RotatedRefreshToken, app.Service<BankFeedTokens>().Unprotect(stored.RefreshTokenProtected));
        Assert.Single(await PullKit.RowsAsync(app, account));
        Assert.Null(stored.TroubleSince);
        Assert.Equal(1, PullKit.Refreshes(app));
    }

    public static TheoryData<string, string, int, string, string> Refusals => new()
    {
        // what answers, path, status, the body's code (empty: no body), the state and words the link view then shows
        { "token", "invalid_grant", 400, "reconnectNeeded", "Reconnect needed." },
        { "token", "invalid_grant", 401, "reconnectNeeded", "Reconnect needed." },
        { "transactions", "disclosure_grant_required", 403, "sharingStopped", "Sharing was stopped at openfeed." },
        { "balance", "disclosure_grant_required", 403, "sharingStopped", "Sharing was stopped at openfeed." },
        { "accounts", "disclosure_grant_required", 403, "sharingStopped", "Sharing was stopped at openfeed." },
        { "token", "disclosure_grant_required", 403, "sharingStopped", "Sharing was stopped at openfeed." },
        { "transactions", "credit_exhausted", 402, "creditsOut", "openfeed credits ran out. Top up at openfeed." },
        { "token", "credit_exhausted", 402, "creditsOut", "openfeed credits ran out. Top up at openfeed." },
        { "transactions", "account_not_shared", 403, "noLongerShared", "This account is no longer shared." },
    };

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task Each_refusal_sets_its_state_and_words(string where, string code, int status, string state, string words)
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        await PullKit.LinkAsync(app, connection, account, Bank);
        var path = where switch
        {
            "token" => new Uri(StubOpenfeed.TokenEndpoint).AbsolutePath,
            "accounts" => "/v1/banking/accounts",
            _ => PullKit.DataPath(Bank, where),
        };
        app.Openfeed.Answer(path, (HttpStatusCode)status, code.Length == 0 ? StubOpenfeed.Error("invalid_token") : StubOpenfeed.Error(code));

        var view = await BankFeedApp.Json(await PullKit.SyncAsync(app, app.Client(), account));

        Assert.Equal((state, words, true), ((string?)view["state"], (string?)view["words"], (bool)view["stopped"]!));
        // Sync now's answer names the bank account from the stored link, and only credits running out carries where to top up.
        Assert.Equal(("Example Bank", "Invented Everyday", "xxxx1234"), ((string?)view["institution"], (string?)view["name"], (string?)view["maskedNumber"]));
        Assert.Equal(state == "creditsOut" ? "https://app.feed.example/" : null, (string?)view["topUpUrl"]);
        app.AssertNoSecretsShown();
    }

    [Fact]
    public async Task An_account_no_longer_listed_for_the_grant_is_no_longer_shared_and_is_not_read()
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        var link = await PullKit.LinkAsync(app, connection, account, Bank, listed: false);
        PullKit.List(app, "acct-someone-else");

        await PullKit.PullAsync(app, connection);

        Assert.Equal(BankLinkState.NoLongerShared, (await PullKit.LinkRowAsync(app, link)).State);
        Assert.DoesNotContain(PullKit.DataCalls(app), r => r.Uri.AbsolutePath.StartsWith(PullKit.DataPath(Bank, ""), StringComparison.Ordinal));
        Assert.Equal(BankConnectionState.Working, (await PullKit.ConnectionAsync(app, connection))!.State);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "")]
    [InlineData(HttpStatusCode.TooManyRequests, "{}")]
    [InlineData(HttpStatusCode.BadGateway, "{}")]
    public async Task Temporary_trouble_sets_the_trouble_time_and_leaves_the_link_working(HttpStatusCode status, string body)
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        var link = await PullKit.LinkAsync(app, connection, account, Bank);
        app.Openfeed.Answer(PullKit.DataPath(Bank, "transactions"), status, body);

        var view = await BankFeedApp.Json(await PullKit.SyncAsync(app, app.Client(), account));

        var stored = (await PullKit.ConnectionAsync(app, connection))!;
        Assert.NotNull(stored.TroubleSince);
        Assert.Equal(BankConnectionState.Working, stored.State);
        Assert.Equal(BankLinkState.Working, (await PullKit.LinkRowAsync(app, link)).State);
        Assert.Equal(("working", false), ((string?)view["state"], (bool)view["stopped"]!));
    }

    [Fact]
    public async Task No_answer_at_all_is_temporary_trouble()
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        await PullKit.LinkAsync(app, connection, account, Bank);
        app.Openfeed.Throw = new HttpRequestException("Synthetic connection failure.");

        await PullKit.PullAsync(app, connection);

        var stored = (await PullKit.ConnectionAsync(app, connection))!;
        Assert.NotNull(stored.TroubleSince);
        Assert.Equal(BankConnectionState.Working, stored.State);
    }

    [Fact]
    public async Task A_link_not_pulled_for_24_hours_shows_not_updating_since_its_last_successful_pull()
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        var began = DateTimeOffset.UtcNow.AddHours(-25);
        began = began.AddTicks(-(began.Ticks % TimeSpan.TicksPerSecond));
        var lastPull = began.AddHours(-2);
        var connection = await PullKit.SeedConnectionAsync(app, troubleSince: began);
        var link = await PullKit.LinkAsync(app, connection, account, Bank, lastPullAt: lastPull);
        app.Openfeed.Answer(PullKit.DataPath(Bank, "transactions"), HttpStatusCode.ServiceUnavailable, "{}");

        var view = await BankFeedApp.Json(await PullKit.SyncAsync(app, app.Client(), account));

        Assert.Equal(BankLinkState.NotUpdating, (await PullKit.LinkRowAsync(app, link)).State);
        Assert.Equal(began, (await PullKit.ConnectionAsync(app, connection))!.TroubleSince);
        Assert.Equal("notUpdating", (string?)view["state"]);
        Assert.Equal(BankFeedConnections.Words(BankLinkState.NotUpdating, lastPull, TimeProvider.System.LocalTimeZone), (string?)view["words"]);
        Assert.Equal(lastPull, (await PullKit.LinkRowAsync(app, link)).LastPullAt);
        Assert.StartsWith("Not updating since ", (string?)view["words"]);
        Assert.True((bool)view["stopped"]!);
    }

    [Fact]
    public async Task Trouble_on_the_refresh_shows_not_updating_only_on_links_not_pulled_for_24_hours()
    {
        await using var app = BankFeedApp.Start();
        var stale = await PullKit.AccountAsync(app);
        var recent = await PullKit.AccountAsync(app);
        var never = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app, troubleSince: DateTimeOffset.UtcNow.AddHours(-30));
        var staleLink = await PullKit.LinkAsync(app, connection, stale, "acct-stale", lastPullAt: DateTimeOffset.UtcNow.AddHours(-30));
        var recentLink = await PullKit.LinkAsync(app, connection, recent, "acct-recent", lastPullAt: DateTimeOffset.UtcNow.AddHours(-4));
        var neverLink = await PullKit.LinkAsync(app, connection, never, "acct-never", linkedAt: DateTimeOffset.UtcNow.AddHours(-2));
        app.Openfeed.Answer(new Uri(StubOpenfeed.TokenEndpoint).AbsolutePath, HttpStatusCode.InternalServerError, "{}");

        await PullKit.PullAsync(app, connection);

        Assert.Equal(BankLinkState.NotUpdating, (await PullKit.LinkRowAsync(app, staleLink)).State);
        Assert.Equal(BankLinkState.Working, (await PullKit.LinkRowAsync(app, recentLink)).State);
        Assert.Equal(BankLinkState.Working, (await PullKit.LinkRowAsync(app, neverLink)).State);
        Assert.Empty(PullKit.DataCalls(app));
    }

    [Fact]
    public async Task A_link_that_synced_recently_never_shows_its_connections_older_trouble()
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app, troubleSince: DateTimeOffset.UtcNow.AddHours(-30));
        var link = await PullKit.LinkAsync(app, connection, account, Bank, lastPullAt: DateTimeOffset.UtcNow.AddHours(-4));
        app.Openfeed.Answer(PullKit.DataPath(Bank, "transactions"), HttpStatusCode.ServiceUnavailable, "{}");

        var view = await BankFeedApp.Json(await PullKit.SyncAsync(app, app.Client(), account));

        Assert.Equal(BankLinkState.Working, (await PullKit.LinkRowAsync(app, link)).State);
        Assert.Equal(("working", false), ((string?)view["state"], (bool)view["stopped"]!));
    }

    [Theory]
    [InlineData(25, BankLinkState.NotUpdating)]
    [InlineData(2, BankLinkState.Working)]
    public async Task Rows_ingest_refuses_show_not_updating_once_the_link_has_gone_24_hours_without_a_pull(int linkedHoursAgo, BankLinkState expected)
    {
        await using var app = BankFeedApp.Start();
        // A tracking account takes no plain rows, so ingest refuses every one (linking refuses this account kind; it is stored directly).
        var tracking = await new TestApi(app.Client()).CreateAccount(BudgetKit.Name("House"), group: "tracking", openingCents: 500000, trackingKind: "property");
        var connection = await PullKit.SeedConnectionAsync(app);
        var link = await PullKit.LinkAsync(app, connection, tracking, Bank, linkedAt: DateTimeOffset.UtcNow.AddHours(-linkedHoursAgo));
        app.Openfeed.TransactionPages.Add([Dated("tx-1", "2026-11-02T01:00:00Z")]);

        await PullKit.PullAsync(app, connection);

        Assert.Empty(await PullKit.RowsAsync(app, tracking));
        Assert.Equal(expected, (await PullKit.LinkRowAsync(app, link)).State);
        Assert.Null((await PullKit.LinkRowAsync(app, link)).LastPullAt);
        Assert.NotNull((await PullKit.ConnectionAsync(app, connection))!.TroubleSince);
    }

    [Fact]
    public async Task A_cancelled_pull_still_keeps_the_refresh_token_openfeed_rotated_and_then_stops()
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        await PullKit.LinkAsync(app, connection, account, Bank);
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Openfeed.RefreshHold = hold;
        using var cancel = new CancellationTokenSource();

        var pulling = PullKit.PullAsync(app, connection, ct: cancel.Token);
        try
        {
            await app.Openfeed.RefreshReached.Task.WaitAsync(TimeSpan.FromSeconds(30));
            cancel.Cancel();
        }
        finally
        {
            hold.TrySetResult();
        }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pulling);

        Assert.Equal(StubOpenfeed.RotatedRefreshToken, app.Service<BankFeedTokens>().Unprotect((await PullKit.ConnectionAsync(app, connection))!.RefreshTokenProtected));
        Assert.Empty(PullKit.DataCalls(app));
    }

    private static DateOnly Today() => DateOnly.FromDateTime(TimeProvider.System.GetLocalNow().DateTime);

    private static string WindowFor(DateOnly newest)
    {
        var from = newest.AddDays(-14);
        return (from > PullKit.Start ? from : PullKit.Start).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
    }

    [Fact]
    public async Task A_row_dated_in_the_future_never_moves_the_window_past_today()
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        var link = await PullKit.LinkAsync(app, connection, account, Bank);
        var nextYear = Today().AddYears(1).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        app.Openfeed.TransactionPages.Add([Dated("tx-future", nextYear + "T01:00:00Z")]);

        await PullKit.PullAsync(app, connection);
        Assert.Equal(Today(), (await PullKit.LinkRowAsync(app, link)).NewestPostedDate);
        while (app.Openfeed.Requests.TryDequeue(out _)) { }
        await PullKit.PullAsync(app, connection);

        var call = Assert.Single(PullKit.DataCalls(app), r => r.Uri.AbsolutePath == PullKit.DataPath(Bank, "transactions"));
        Assert.Equal(WindowFor(Today()), QueryHelpers.ParseQuery(call.Uri.Query)["oldestDate"].ToString());
    }

    [Fact]
    public async Task A_stored_newest_date_in_the_future_heals_to_today()
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        await PullKit.LinkAsync(app, connection, account, Bank, Today().AddDays(300));

        await PullKit.PullAsync(app, connection);

        var call = Assert.Single(PullKit.DataCalls(app), r => r.Uri.AbsolutePath == PullKit.DataPath(Bank, "transactions"));
        Assert.Equal(WindowFor(Today()), QueryHelpers.ParseQuery(call.Uri.Query)["oldestDate"].ToString());
    }

    [Fact]
    public async Task Credits_out_is_put_back_to_working_only_after_a_data_call_succeeds()
    {
        await using var app = BankFeedApp.Start();
        var connection = await PullKit.SeedConnectionAsync(app, BankConnectionState.CreditsOut);
        var revision = (await PullKit.ConnectionAsync(app, connection))!.Revision;
        app.Openfeed.RotateOnRefresh = false; // a rotated token is written, and raises the revision, whatever the state

        await PullKit.PullAsync(app, connection); // a refresh, but no link to read

        var stored = (await PullKit.ConnectionAsync(app, connection))!;
        Assert.Equal((BankConnectionState.CreditsOut, revision), (stored.State, stored.Revision));
    }

    [Fact]
    public async Task A_refusal_that_changes_nothing_writes_and_logs_nothing()
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        var since = DateTimeOffset.UtcNow.AddHours(-8);
        var connection = await PullKit.SeedConnectionAsync(app, BankConnectionState.CreditsOut, stateSince: since);
        await PullKit.LinkAsync(app, connection, account, Bank);
        var revision = (await PullKit.ConnectionAsync(app, connection))!.Revision;
        app.Openfeed.Answer(new Uri(StubOpenfeed.TokenEndpoint).AbsolutePath, HttpStatusCode.PaymentRequired, StubOpenfeed.Error("credit_exhausted"));

        await PullKit.PullAsync(app, connection);

        var stored = (await PullKit.ConnectionAsync(app, connection))!;
        Assert.Equal((BankConnectionState.CreditsOut, revision), (stored.State, stored.Revision));
        Assert.DoesNotContain("Bank feed connection state", app.Logs.All);
    }

    [Fact]
    public async Task A_balance_read_that_fails_for_now_keeps_the_last_good_figures_and_when_they_were_read()
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        var link = await PullKit.LinkAsync(app, connection, account, Bank);
        await PullKit.PullAsync(app, connection);
        var good = await PullKit.LinkRowAsync(app, link);
        Assert.Equal(-12050L, good.BankCurrentCents);
        app.Openfeed.Answer(PullKit.DataPath(Bank, "balance"), HttpStatusCode.BadGateway, "{}");
        app.Openfeed.Answer(PullKit.DataPath(Bank, "transactions"), HttpStatusCode.BadGateway, "{}");

        await PullKit.PullAsync(app, connection);
        app.Openfeed.Answer(PullKit.DataPath(Bank, "balance"), HttpStatusCode.BadGateway, "{}");
        await PullKit.PullAsync(app, connection);

        var kept = await PullKit.LinkRowAsync(app, link);
        Assert.Equal((good.BankCurrentCents, good.BankAvailableCents, good.BankLimitCents, good.BalanceReadAt, false),
            (kept.BankCurrentCents, kept.BankAvailableCents, kept.BankLimitCents, kept.BalanceReadAt, kept.BalanceUnavailable));
    }

    private static string Page(string prefix, int count, Func<int, string> merchant) => new JsonObject
    {
        ["data"] = new JsonArray(Enumerable.Range(0, count).Select(i => (JsonNode)Dated($"{prefix}-{i}", "2026-11-02T01:00:00Z", merchant: merchant(i))).ToArray()),
        ["links"] = new JsonObject(),
    }.ToJsonString();

    [Fact]
    public async Task A_pulls_database_reads_do_not_grow_with_its_rows_or_their_payees()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var food = await api.NewCategory(BudgetKit.Name("Food"));
        var fuel = await api.NewCategory(BudgetKit.Name("Fuel"));
        var typed = await PullKit.AccountAsync(app); // where the known payees' last categories were typed by hand
        async Task<(int First, int Again)> CountAsync(int rows, string grant)
        {
            var account = await PullKit.AccountAsync(app);
            var connection = await PullKit.SeedConnectionAsync(app, grant: grant);
            var bank = "acct-cost-" + rows;
            await PullKit.LinkAsync(app, connection, account, bank);
            // Every row has a name of its own: the even rows a payee already known with a last category (two categories in
            // turn), every other odd row a name a payee rule (docs/SPEC.md 4.12) turns into one known payee with a last category,
            // and the rest a new one.
            string Merchant(int i) => i % 2 == 0 ? $"Known {bank} {i}" : i % 4 == 1 ? $"Ruled {bank} {i}" : $"New {bank} {i}";
            for (var i = 0; i < rows; i += 2)
                await api.CreateTransaction(new { accountId = typed, date = "2026-11-01", amountCents = -100, payeeName = Merchant(i), categoryId = i % 4 == 0 ? food : fuel });
            await api.CreateTransaction(new { accountId = typed, date = "2026-11-01", amountCents = -100, payeeName = $"Rule target {bank}", categoryId = food });
            var target = (await api.Get("/api/payees?query=" + Uri.EscapeDataString($"Rule target {bank}"))).EnumerateArray().Single().Id();
            await app.DbIn(async db =>
            {
                db.Add(new Budgeting.Api.Payees.PayeeRule
                {
                    Kind = Budgeting.Api.Payees.PayeeRuleKind.Contains, Text = $"Ruled {bank}", NormalisedText = Budgeting.Api.Payees.Payee.Normalise($"Ruled {bank}"),
                    PayeeId = target, CreatedAt = DateTimeOffset.UtcNow,
                });
                await db.SaveChangesAsync();
            });
            var ruled = Enumerable.Range(0, rows).Count(i => i % 4 == 1);
            var path = PullKit.DataPath(bank, "transactions");
            app.Openfeed.Answer(path, HttpStatusCode.OK, Page(bank, rows, Merchant));
            app.Openfeed.Answer(path, HttpStatusCode.OK, Page(bank, rows, Merchant));
            app.Queries.Start();
            await PullKit.PullAsync(app, connection);
            var first = app.Queries.Reads; // the save's inserts grow with the rows, as they must; the reads must not
            app.Queries.Start();
            await PullKit.PullAsync(app, connection);
            var again = app.Queries.Count;
            app.Queries.On = false;
            var pulled = await PullKit.RowsAsync(app, account);
            Assert.Equal(rows, pulled.Count);
            Assert.Equal(rows / 2 + ruled, pulled.Count(r => r.CategoryId == food || r.CategoryId == fuel));
            Assert.Equal(rows / 2 - ruled, pulled.Count(r => r.CategoryId is null));
            Assert.Equal(ruled, pulled.Count(r => r.PayeeId == target));
            Assert.Equal(rows - ruled + 1, pulled.Select(r => r.PayeeId).Distinct().Count());
            return (first, again);
        }

        var few = await CountAsync(10, "11111111-2222-4333-8444-555555555555");
        var many = await CountAsync(120, "22222222-3333-4444-8555-666666666666");

        Assert.Equal(few, many);
    }


    [Fact]
    public async Task A_pulls_database_reads_do_not_grow_with_its_payments()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        async Task<int> CountAsync(int rows, string grant)
        {
            var account = await PullKit.AccountAsync(app);
            var connection = await PullKit.SeedConnectionAsync(app, grant: grant);
            var bank = "acct-pay-cost-" + rows;
            await PullKit.LinkAsync(app, connection, account, bank);
            var card = await api.CreateAccount(BudgetKit.Name("Invented Card"), "credit", -1000);
            var loan = await api.CreateAccount(BudgetKit.Name("Invented Loan"), "loan", -1000000, loan: new { rateBasisPoints = 500, repaymentCents = 80000, frequency = "monthly", nextDue = "2027-12-21" });
            // Every row's payee is its own, set to pay the card or the loan in turn.
            string Merchant(int i) => $"Pays {bank} {i}";
            await app.DbIn(async db =>
            {
                for (var i = 0; i < rows; i++)
                {
                    var payee = new Budgeting.Api.Payees.Payee { Name = Merchant(i), PaymentAccountId = i % 2 == 0 ? card : loan };
                    db.Add(payee);
                    db.Add(new Budgeting.Api.Payees.PayeeName { PayeeId = payee.Id, Name = payee.Name, NormalisedName = Budgeting.Api.Payees.Payee.Normalise(payee.Name) });
                }
                await db.SaveChangesAsync();
            });
            app.Openfeed.Answer(PullKit.DataPath(bank, "transactions"), HttpStatusCode.OK, Page(bank, rows, Merchant));
            app.Queries.Start();
            await PullKit.PullAsync(app, connection);
            var reads = app.Queries.Reads;
            app.Queries.On = false;
            var pulled = await PullKit.RowsAsync(app, account);
            Assert.Equal((rows / 2, rows / 2), (pulled.Count(r => r.TransferAccountId == card), pulled.Count(r => r.TransferAccountId == loan)));
            return reads;
        }

        var few = await CountAsync(10, "11111111-2222-4333-8444-555555555555");
        var many = await CountAsync(120, "22222222-3333-4444-8555-666666666666");

        Assert.Equal(few, many);
    }

    [Fact]
    public async Task A_successful_pull_clears_the_trouble_and_puts_working_back()
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app, BankConnectionState.CreditsOut, troubleSince: DateTimeOffset.UtcNow.AddHours(-30));
        var link = await PullKit.LinkAsync(app, connection, account, Bank, state: BankLinkState.NotUpdating);

        var view = await BankFeedApp.Json(await PullKit.SyncAsync(app, app.Client(), account));

        var stored = (await PullKit.ConnectionAsync(app, connection))!;
        Assert.Equal((BankConnectionState.Working, (DateTimeOffset?)null), (stored.State, stored.TroubleSince));
        Assert.Equal(BankLinkState.Working, (await PullKit.LinkRowAsync(app, link)).State);
        Assert.Equal(("working", "Working.", false), ((string?)view["state"], (string?)view["words"], (bool)view["stopped"]!));
        Assert.NotNull(view["lastSyncAt"]);
    }

    [Fact]
    public async Task A_revoked_grant_stops_every_remaining_call_and_keeps_the_rows()
    {
        await using var app = BankFeedApp.Start();
        var first = await PullKit.AccountAsync(app);
        var second = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        await PullKit.LinkAsync(app, connection, first, "acct-first", linkedAt: DateTimeOffset.UtcNow.AddDays(-2));
        await PullKit.LinkAsync(app, connection, second, "acct-second", linkedAt: DateTimeOffset.UtcNow.AddDays(-1));
        app.Openfeed.TransactionPages.Add([Dated("tx-1", "2026-11-02T01:00:00Z")]);
        await PullKit.PullAsync(app, connection);
        Assert.Single(await PullKit.RowsAsync(app, first));
        while (app.Openfeed.Requests.TryDequeue(out _)) { }
        app.Openfeed.Answer(PullKit.DataPath("acct-first", "balance"), HttpStatusCode.Forbidden, StubOpenfeed.Error("disclosure_grant_required"));

        await PullKit.PullAsync(app, connection);

        Assert.Equal(BankConnectionState.SharingStopped, (await PullKit.ConnectionAsync(app, connection))!.State);
        var last = PullKit.DataCalls(app).Last();
        Assert.Equal(PullKit.DataPath("acct-first", "balance"), last.Uri.AbsolutePath);
        Assert.Single(await PullKit.RowsAsync(app, first));
        Assert.Single(await PullKit.RowsAsync(app, second));

        // A stopped connection is not called again until it is reconnected.
        while (app.Openfeed.Requests.TryDequeue(out _)) { }
        await PullKit.PullAsync(app, connection);
        Assert.Empty(app.Openfeed.Requests);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_connection_made_with_another_client_id_or_dpop_key_needs_a_reconnect_without_a_request(bool otherClient)
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        var connection = otherClient
            ? await PullKit.SeedConnectionAsync(app, clientId: "app-00000000-1111-4222-8333-444444444444")
            : await PullKit.SeedConnectionAsync(app, thumbprint: "another-thumbprint");
        await PullKit.LinkAsync(app, connection, account, Bank);

        var view = await BankFeedApp.Json(await PullKit.SyncAsync(app, app.Client(), account));

        Assert.Empty(app.Openfeed.Requests);
        Assert.Equal(("reconnectNeeded", "Reconnect needed.", true), ((string?)view["state"], (string?)view["words"], (bool)view["stopped"]!));
    }

    [Fact]
    public async Task A_closed_dosh_account_is_not_pulled()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var account = await new TestApi(app.Client()).CreateAccount(BudgetKit.Name("Closing"));
        var connection = await PullKit.SeedConnectionAsync(app);
        await PullKit.LinkAsync(app, connection, account, Bank);
        await api.Ok(api.Post($"/api/accounts/{account}/close", null));
        app.Openfeed.TransactionPages.Add([Dated("tx-1", "2026-11-02T01:00:00Z")]);

        await PullKit.PullAsync(app, connection);

        Assert.Empty(await PullKit.RowsAsync(app, account));
        Assert.DoesNotContain(PullKit.DataCalls(app), r => r.Uri.AbsolutePath.StartsWith(PullKit.DataPath(Bank, ""), StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_connection_waiting_for_consent_over_an_hour_is_removed_by_the_pull_and_a_newer_one_is_left()
    {
        await using var app = BankFeedApp.Start();
        var stale = await PullKit.SeedConnectionAsync(app, BankConnectionState.AwaitingConsent, stateSince: DateTimeOffset.UtcNow.AddMinutes(-61));
        var fresh = await PullKit.SeedConnectionAsync(app, BankConnectionState.AwaitingConsent, stateSince: DateTimeOffset.UtcNow.AddMinutes(-5));

        await PullKit.PullAsync(app, stale);
        await PullKit.PullAsync(app, fresh);

        Assert.Null(await PullKit.ConnectionAsync(app, stale));
        Assert.NotNull(await PullKit.ConnectionAsync(app, fresh));
        Assert.Empty(app.Openfeed.Requests);
    }

    [Fact]
    public async Task The_balance_read_is_kept_and_a_failed_one_is_unavailable_while_the_rows_still_land()
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        var link = await PullKit.LinkAsync(app, connection, account, Bank);
        app.Openfeed.TransactionPages.Add([Dated("tx-1", "2026-11-02T01:00:00Z")]);

        var view = await BankFeedApp.Json(await PullKit.SyncAsync(app, app.Client(), account));

        var stored = await PullKit.LinkRowAsync(app, link);
        Assert.Equal((-12050L, 487950L, 500000L, false), (stored.BankCurrentCents, stored.BankAvailableCents, stored.BankLimitCents, stored.BalanceUnavailable));
        Assert.NotNull(stored.BalanceReadAt);
        Assert.Equal(-12050, (long)view["bank"]!["currentCents"]!);
        Assert.Equal(487950, (long)view["bank"]!["availableCents"]!);
        Assert.Equal(500000, (long)view["bank"]!["limitCents"]!);
        Assert.False((bool)view["bank"]!["unavailable"]!);

        app.Openfeed.TransactionPages[0].Add(Dated("tx-2", "2026-11-04T01:00:00Z"));
        app.Openfeed.Answer(PullKit.DataPath(Bank, "balance"), HttpStatusCode.Forbidden, StubOpenfeed.Error("balance_unavailable"));
        view = await BankFeedApp.Json(await PullKit.SyncAsync(app, app.Client(), account));

        stored = await PullKit.LinkRowAsync(app, link);
        Assert.True(stored.BalanceUnavailable);
        Assert.Equal(((long?)null, (long?)null, (long?)null), (stored.BankCurrentCents, stored.BankAvailableCents, stored.BankLimitCents));
        Assert.True((bool)view["bank"]!["unavailable"]!);
        Assert.Equal(2, (await PullKit.RowsAsync(app, account)).Count);
        Assert.Equal(BankConnectionState.Working, (await PullKit.ConnectionAsync(app, connection))!.State);
        Assert.Null((await PullKit.ConnectionAsync(app, connection))!.TroubleSince);
    }

    [Fact]
    public async Task A_balance_figure_that_cannot_be_read_is_not_kept()
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        var link = await PullKit.LinkAsync(app, connection, account, Bank);
        app.Openfeed.Answer(PullKit.DataPath(Bank, "balance"), HttpStatusCode.OK, new JsonObject
        {
            ["data"] = new JsonObject { ["currentBalance"] = "1e3", ["availableBalance"] = "20.10", ["creditLimit"] = "99999999999999", ["currency"] = "AUD" },
        }.ToJsonString());

        await PullKit.PullAsync(app, connection);

        var stored = await PullKit.LinkRowAsync(app, link);
        Assert.Equal(((long?)null, (long?)2010, (long?)null, false), (stored.BankCurrentCents, stored.BankAvailableCents, stored.BankLimitCents, stored.BalanceUnavailable));
    }

    [Fact]
    public async Task A_pull_records_no_undo_step()
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        await PullKit.LinkAsync(app, connection, account, Bank);
        app.Openfeed.TransactionPages.Add([Dated("tx-1", "2026-11-02T01:00:00Z")]);
        var steps = 0;
        await app.Db(async db => steps = await db.Set<UndoStep>().IgnoreQueryFilters().CountAsync());

        await PullKit.PullAsync(app, connection);

        Assert.Single(await PullKit.RowsAsync(app, account));
        await app.Db(async db => Assert.Equal(steps, await db.Set<UndoStep>().IgnoreQueryFilters().CountAsync()));
    }

    [Fact]
    public async Task Sync_now_is_busy_while_a_pull_of_the_connection_runs()
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        await PullKit.LinkAsync(app, connection, account, Bank);
        Assert.True(app.Service<BankFeedLocks>().TryEnter(connection, out var held));

        HttpResponseMessage response;
        using (held) response = await PullKit.SyncAsync(app, app.Client(), account);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("bank_feed_busy", await BankFeedApp.Code(response));
        Assert.Equal("This bank feed is already being updated.", await BankFeedApp.Detail(response));
        Assert.Empty(app.Openfeed.Requests);
        // Once it is let go, Sync now runs.
        Assert.Equal(HttpStatusCode.OK, (await PullKit.SyncAsync(app, app.Client(), account)).StatusCode);
    }

    [Fact]
    public async Task Sync_now_answers_404_for_an_account_with_no_feed_and_403_for_a_member()
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        var unlinked = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        await PullKit.LinkAsync(app, connection, account, Bank);
        var member = await app.MemberAsync();
        // The member can see the budget.
        await BudgetKit.GrantAsync(app.Factory.Services, Guid.Parse(member.DefaultRequestHeaders.GetValues(TestHost.UserHeader).Single()), TestHost.DefaultBudgetId);

        var none = await PullKit.SyncAsync(app, app.Client(), unlinked);
        var unknown = await PullKit.SyncAsync(app, app.Client(), Guid.NewGuid());
        var refused = await PullKit.SyncAsync(app, member, account);

        Assert.Equal(HttpStatusCode.NotFound, none.StatusCode);
        Assert.Equal(await BudgetKit.RefusalAsync(none), await BudgetKit.RefusalAsync(unknown));
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Empty(app.Openfeed.Requests);
    }
}
