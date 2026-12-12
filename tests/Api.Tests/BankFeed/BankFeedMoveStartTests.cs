using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Budgeting.Api.BankFeed;
using Budgeting.Api.Tests.Budgets;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.BankFeed;

/// <summary>
/// Moving a linked account's start date earlier (docs/SPEC.md 4.18 "Move the start date earlier"): <c>PATCH
/// /accounts/{id}/bank-link</c> against <see cref="StubOpenfeed"/>. A linked account here is made empty and linked from
/// 2026-11-01 with one bank transaction on 2026-11-02 (-12.34), so Link wrote a starting balance on 2026-10-31 of the stub's
/// current balance (-120.50) less that: -108.16. All values are synthetic.
/// </summary>
public class BankFeedMoveStartTests
{
    private const string Bank = "acct-move-1";

    private static Task<HttpResponseMessage> Move(BankFeedApp app, HttpClient client, Guid account, string startDate) =>
        app.Keep(client.PatchAsync($"/api/budgets/{TestHost.DefaultBudgetId}/accounts/{account}/bank-link", JsonContent.Create(new { startDate })));

    /// <summary>An empty account linked through Link from 2026-11-01, with tx-1 (2026-11-02, -12.34) brought in.</summary>
    private static async Task<(Guid Account, Guid Connection)> LinkedAsync(BankFeedApp app, string bank = Bank)
    {
        var account = await new TestApi(app.Client()).CreateAccount(BudgetKit.Name("Fed"));
        var connection = await PullKit.SeedConnectionAsync(app);
        PullKit.List(app, bank);
        Pages(app, StubOpenfeed.Transaction("tx-1", bank));
        var linked = await app.Keep(app.Client().PutAsJsonAsync($"/api/budgets/{TestHost.DefaultBudgetId}/accounts/{account}/bank-link",
            new { connectionId = connection, bankAccountId = bank, startDate = "2026-11-01" }));
        Assert.True(linked.IsSuccessStatusCode, await linked.Content.ReadAsStringAsync());
        return (account, connection);
    }

    /// <summary>What the bank lists from now on, every call.</summary>
    private static void Pages(BankFeedApp app, params JsonObject[] transactions)
    {
        app.Openfeed.TransactionPages.Clear();
        app.Openfeed.TransactionPages.Add([.. transactions]);
    }

    private static JsonObject On(string id, string date, string amount, string bank = Bank)
    {
        var t = StubOpenfeed.Transaction(id, bank, amount);
        t["postedDateTime"] = date;
        return t;
    }

    private static async Task<List<Transaction>> RowsAsync(BankFeedApp app, Guid account)
    {
        List<Transaction> rows = [];
        await app.Db(async db => rows = await db.Set<Transaction>().IgnoreQueryFilters().AsNoTracking().Where(t => t.AccountId == account).ToListAsync());
        return rows;
    }

    private static async Task<BankLink> LinkOfAsync(BankFeedApp app, Guid account)
    {
        BankLink? link = null;
        await app.Db(async db => link = await db.Set<BankLink>().IgnoreQueryFilters().AsNoTracking().SingleAsync(l => l.AccountId == account));
        return link!;
    }

    private static long Balance(IEnumerable<Transaction> rows) => rows.Where(r => r.SplitParentId is null).Sum(r => r.AmountCents);

    [Fact]
    public async Task The_banks_rows_from_the_gap_come_in_and_the_starting_balance_moves_so_the_balance_does_not_change()
    {
        await using var app = BankFeedApp.Start();
        var (account, _) = await LinkedAsync(app);
        var before = Balance(await RowsAsync(app, account));
        Pages(app, On("tx-0", "2026-10-15", "-20.00"), On("tx-00", "2026-10-20", "5.00"), StubOpenfeed.Transaction("tx-1", Bank),
            On("tx-late", "2026-11-03", "-7.00"), On("tx-too-old", "2026-09-20", "-1.00"));
        app.Transactions.Clear();

        var answer = await BankFeedApp.Json(await Move(app, app.Client(), account, "2026-10-01"));

        Assert.Equal((2, "moved"), (answer["added"]!.GetValue<int>(), (string?)answer["startingBalance"]));
        Assert.Equal("2026-10-01", (string?)answer["link"]!["startDate"]);
        Assert.Equal("working", (string?)answer["link"]!["state"]);
        var rows = await RowsAsync(app, account);
        Assert.Equal(before, Balance(rows));
        var start = Assert.Single(rows, r => r.IsStartingBalance);
        Assert.Equal((new DateOnly(2026, 9, 30), -10816L - (-2000 + 500)), (start.Date, start.AmountCents));
        var fed = rows.Where(r => r.ImportId is not null).ToList();
        Assert.Equal(3, fed.Count);
        Assert.Contains(fed, r => r.ImportId == FeedRows.ImportIdFor(Bank, "tx-0") && r.Date == new DateOnly(2026, 10, 15));
        Assert.All(fed, r => Assert.True(r.NeedsApproval && r.State == TransactionState.Uncleared));
        // On or after the old start date is the pull's to bring; before the new one is not asked for.
        Assert.DoesNotContain(fed, r => r.ImportId == FeedRows.ImportIdFor(Bank, "tx-late") || r.ImportId == FeedRows.ImportIdFor(Bank, "tx-too-old"));
        Assert.Equal(new DateOnly(2026, 10, 1), (await LinkOfAsync(app, account)).StartDate);
        Assert.Contains(System.Data.IsolationLevel.Serializable, app.Transactions.Seen);
        Assert.Contains(PullKit.DataCalls(app), r => r.Uri.PathAndQuery.Contains("/transactions?oldestDate=2026-10-01", StringComparison.Ordinal));
        Assert.Contains("Bank feed start moved", app.Logs.All);
        Assert.DoesNotContain(Bank, app.Logs.All);
        app.AssertNoSecretsShown();
    }

    /// <summary>
    /// Move matches nothing (docs/SPEC.md 4.18): the bank row of 30 October is in the starting balance, and the person typed the
    /// same -20.00 on 3 November, within the match window after the old start. Matched, the typed row would take the bank row's
    /// place while the starting balance still held it, leaving the account 20.00 off the bank for good. Instead the bank row comes
    /// in as its own row, the starting balance gives it back, and Merge by hand then leaves the account at the bank's balance.
    /// </summary>
    [Fact]
    public async Task A_gap_row_that_a_typed_row_could_match_comes_in_as_a_bank_row_so_the_account_ends_at_the_banks_balance()
    {
        await using var app = BankFeedApp.Start();
        var (account, _) = await LinkedAsync(app);
        var api = new TestApi(app.Client());
        var typed = (await api.CreateTransaction(new { accountId = account, date = "2026-11-03", amountCents = -2000, categoryId = await api.Spending(), payeeName = "Corner Deli" })).Id();
        Pages(app, On("tx-0", "2026-10-30", "-20.00"), StubOpenfeed.Transaction("tx-1", Bank));

        var answer = await BankFeedApp.Json(await Move(app, app.Client(), account, "2026-10-01"));

        Assert.Equal((1, "moved"), (answer["added"]!.GetValue<int>(), (string?)answer["startingBalance"]));
        var rows = await RowsAsync(app, account);
        Assert.Equal(-10816 + 2000, Assert.Single(rows, r => r.IsStartingBalance).AmountCents);
        var bankRow = Assert.Single(rows, r => r.ImportId == FeedRows.ImportIdFor(Bank, "tx-0"));
        Assert.Null(Assert.Single(rows, r => r.Id == typed).ImportId);
        // Every row but the typed one is the bank's: they add up to its balance.
        Assert.Equal(-12050, Balance(rows.Where(r => r.Id != typed)));

        await api.Ok(api.Post("/api/transactions/merge", new { bankId = bankRow.Id, typedId = typed }));
        Assert.Equal(-12050, Balance(await RowsAsync(app, account)));
    }

    [Fact]
    public async Task An_import_id_already_on_the_account_or_deleted_never_comes_in()
    {
        await using var app = BankFeedApp.Start();
        var (account, _) = await LinkedAsync(app);
        var before = Balance(await RowsAsync(app, account));
        // tx-0 is already here (the bank dated it on the start date before), tx-00 was deleted by the person.
        await app.DbIn(async db =>
        {
            db.Add(new Transaction
            {
                AccountId = account, Date = new DateOnly(2026, 11, 1), AmountCents = -2000, State = TransactionState.Uncleared, NeedsApproval = true,
                ImportId = FeedRows.ImportIdFor(Bank, "tx-0"), CreatedAt = DateTimeOffset.UtcNow,
            });
            db.Add(new ImportTombstone { AccountId = account, ImportId = FeedRows.ImportIdFor(Bank, "tx-00") });
            await db.SaveChangesAsync();
        });
        Pages(app, On("tx-0", "2026-10-15", "-20.00"), On("tx-00", "2026-10-20", "5.00"), On("tx-new", "2026-10-10", "-3.00"));

        var answer = await BankFeedApp.Json(await Move(app, app.Client(), account, "2026-10-01"));

        Assert.Equal((1, "moved"), (answer["added"]!.GetValue<int>(), (string?)answer["startingBalance"]));
        var rows = await RowsAsync(app, account);
        Assert.Single(rows, r => r.ImportId == FeedRows.ImportIdFor(Bank, "tx-0"));
        Assert.DoesNotContain(rows, r => r.ImportId == FeedRows.ImportIdFor(Bank, "tx-00"));
        Assert.Single(rows, r => r.ImportId == FeedRows.ImportIdFor(Bank, "tx-new"));
        Assert.Equal(before - 2000, Balance(rows)); // the seeded row changed it; the move did not
        Assert.Equal(-10816 + 300, Assert.Single(rows, r => r.IsStartingBalance).AmountCents);
    }

    [Fact]
    public async Task A_starting_balance_that_comes_to_zero_is_removed()
    {
        await using var app = BankFeedApp.Start();
        var (account, _) = await LinkedAsync(app);
        Pages(app, On("tx-0", "2026-10-15", "-108.16"));

        var answer = await BankFeedApp.Json(await Move(app, app.Client(), account, "2026-10-01"));

        Assert.Equal((1, "removed"), (answer["added"]!.GetValue<int>(), (string?)answer["startingBalance"]));
        var rows = await RowsAsync(app, account);
        Assert.DoesNotContain(rows, r => r.IsStartingBalance);
        Assert.Equal(-12050, Balance(rows));
    }

    [Fact]
    public async Task With_no_starting_balance_at_all_a_non_zero_result_writes_one()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var account = await api.CreateAccount(BudgetKit.Name("No opening")); // no starting balance anywhere
        await api.CreateTransaction(new { accountId = account, date = "2026-11-05", amountCents = -100, payeeName = "Typed Shop", categoryId = await api.Spending() });
        var connection = await PullKit.SeedConnectionAsync(app);
        await PullKit.LinkAsync(app, connection, account, Bank);
        var before = Balance(await RowsAsync(app, account));
        Pages(app, On("tx-0", "2026-10-15", "-20.00"));

        var answer = await BankFeedApp.Json(await Move(app, app.Client(), account, "2026-10-01"));

        Assert.Equal((1, "written"), (answer["added"]!.GetValue<int>(), (string?)answer["startingBalance"]));
        var rows = await RowsAsync(app, account);
        Assert.Equal(before, Balance(rows));
        var written = Assert.Single(rows, r => r.IsStartingBalance && r.Date == new DateOnly(2026, 9, 30));
        Assert.Equal(2000, written.AmountCents);
    }

    [Fact]
    public async Task An_own_starting_balance_on_or_after_the_start_is_409_has_history_and_sends_nothing()
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app); // its own opening row is dated on the start date: nothing is before it
        var connection = await PullKit.SeedConnectionAsync(app);
        await PullKit.LinkAsync(app, connection, account, Bank);
        var sent = app.Openfeed.Requests.Count;
        Pages(app, On("tx-0", "2026-10-15", "-20.00"));

        var response = await Move(app, app.Client(), account, "2026-10-01");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("bank_feed_start_has_history", await BankFeedApp.Code(response));
        Assert.Equal("This account has its own starting balance or transactions from before its bank feed started, so the start date cannot move earlier.", await BankFeedApp.Detail(response));
        Assert.Equal(sent, app.Openfeed.Requests.Count);
        Assert.Single(await RowsAsync(app, account), r => r.IsStartingBalance);
        Assert.Equal(PullKit.Start, (await LinkOfAsync(app, account)).StartDate);
    }

    [Fact]
    public async Task No_rows_in_the_gap_moves_the_start_date_and_re_dates_the_starting_balance_keeping_its_amount()
    {
        await using var app = BankFeedApp.Start();
        var (account, _) = await LinkedAsync(app);
        Pages(app, StubOpenfeed.Transaction("tx-1", Bank));

        var answer = await BankFeedApp.Json(await Move(app, app.Client(), account, "2026-10-01"));

        // Re-dated is moved: unchanged means no starting balance was written, moved or removed.
        Assert.Equal((0, "moved"), (answer["added"]!.GetValue<int>(), (string?)answer["startingBalance"]));
        var start = Assert.Single(await RowsAsync(app, account), r => r.IsStartingBalance);
        // Dated the day before the new start date, so a later move finds it where Link would have put it.
        Assert.Equal((new DateOnly(2026, 9, 30), -10816L), (start.Date, start.AmountCents));
        Assert.Equal(new DateOnly(2026, 10, 1), (await LinkOfAsync(app, account)).StartDate);
    }

    [Fact]
    public async Task The_same_date_answers_the_link_as_it_stands_and_sends_nothing_to_openfeed()
    {
        await using var app = BankFeedApp.Start();
        var (account, _) = await LinkedAsync(app);
        var sent = app.Openfeed.Requests.Count;
        var rowsBefore = await RowsAsync(app, account);

        var answer = await BankFeedApp.Json(await Move(app, app.Client(), account, "2026-11-01"));

        Assert.Equal((0, "unchanged", "2026-11-01"), (answer["added"]!.GetValue<int>(), (string?)answer["startingBalance"], (string?)answer["link"]!["startDate"]));
        Assert.Equal(sent, app.Openfeed.Requests.Count);
        Assert.Equal(rowsBefore.Select(r => (r.Id, r.Date, r.AmountCents)).OrderBy(x => x.Id), (await RowsAsync(app, account)).Select(r => (r.Id, r.Date, r.AmountCents)).OrderBy(x => x.Id));
    }

    [Fact]
    public async Task A_later_date_is_400_and_a_date_outside_the_app_s_dates_is_400_invalid()
    {
        await using var app = BankFeedApp.Start();
        var (account, _) = await LinkedAsync(app);
        var sent = app.Openfeed.Requests.Count;

        var later = await Move(app, app.Client(), account, "2026-11-02");
        var tooEarly = await Move(app, app.Client(), account, "1900-01-01"); // its starting balance would be before the first date

        Assert.Equal(HttpStatusCode.BadRequest, later.StatusCode);
        Assert.Equal("bank_feed_start_later", await BankFeedApp.Code(later));
        Assert.Equal("The start date can only move earlier.", await BankFeedApp.Detail(later));
        Assert.Equal(HttpStatusCode.BadRequest, tooEarly.StatusCode);
        Assert.Equal("bank_feed_start_invalid", await BankFeedApp.Code(tooEarly));
        Assert.Equal(sent, app.Openfeed.Requests.Count);
        Assert.Equal(new DateOnly(2026, 11, 1), (await LinkOfAsync(app, account)).StartDate);
    }

    [Fact]
    public async Task A_row_before_the_start_other_than_the_starting_balance_is_409_has_history_and_sends_nothing()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var (account, _) = await LinkedAsync(app);
        await api.CreateTransaction(new { accountId = account, date = "2026-10-20", amountCents = -100, payeeName = "Typed Shop", categoryId = await api.Spending() });
        var sent = app.Openfeed.Requests.Count;
        Pages(app, On("tx-0", "2026-10-15", "-20.00"));

        var response = await Move(app, app.Client(), account, "2026-10-01");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("bank_feed_start_has_history", await BankFeedApp.Code(response));
        Assert.Equal("This account has its own starting balance or transactions from before its bank feed started, so the start date cannot move earlier.", await BankFeedApp.Detail(response));
        Assert.Equal(sent, app.Openfeed.Requests.Count);
        Assert.DoesNotContain(await RowsAsync(app, account), r => r.ImportId == FeedRows.ImportIdFor(Bank, "tx-0"));
    }

    [Fact]
    public async Task A_row_added_before_the_start_while_the_bank_is_read_refuses_the_move_and_nothing_is_saved()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var (account, _) = await LinkedAsync(app);
        var category = await api.Spending();
        Pages(app, On("tx-0", "2026-10-15", "-20.00"));
        // The rotated token's save happens while the bank is read, before anything of the move is staged. Link stored the
        // rotated token, so the move's renewal answers the first one again, which is a rotation too.
        app.Openfeed.RotateOnRefresh = false;
        app.BeforeSave.Arm(db => db.ChangeTracker.Entries<BankConnection>().Any(e => e.State == EntityState.Modified),
            async () => await api.CreateTransaction(new { accountId = account, date = "2026-10-20", amountCents = -100, payeeName = "Typed Shop", categoryId = category }));

        var response = await Move(app, app.Client(), account, "2026-10-01");

        Assert.True(app.BeforeSave.Ran);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("bank_feed_start_has_history", await BankFeedApp.Code(response));
        Assert.DoesNotContain(await RowsAsync(app, account), r => r.ImportId == FeedRows.ImportIdFor(Bank, "tx-0"));
        Assert.Equal(new DateOnly(2026, 11, 1), (await LinkOfAsync(app, account)).StartDate);
    }

    [Fact]
    public async Task A_reconciled_starting_balance_is_409_locked()
    {
        await using var app = BankFeedApp.Start();
        var (account, _) = await LinkedAsync(app);
        await app.DbIn(async db =>
        {
            var start = await db.Set<Transaction>().SingleAsync(t => t.AccountId == account && t.IsStartingBalance);
            start.State = TransactionState.Reconciled;
            await db.SaveChangesAsync();
        });
        var sent = app.Openfeed.Requests.Count;

        var response = await Move(app, app.Client(), account, "2026-10-01");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("bank_feed_start_locked", await BankFeedApp.Code(response));
        Assert.Equal("The starting balance is reconciled, so the start date cannot move earlier. Unlock it first.", await BankFeedApp.Detail(response));
        Assert.Equal(sent, app.Openfeed.Requests.Count);
    }

    [Fact]
    public async Task A_connection_that_is_not_working_or_a_bank_account_no_longer_listed_is_409_unavailable()
    {
        await using var app = BankFeedApp.Start();
        var stopped = await new TestApi(app.Client()).CreateAccount(BudgetKit.Name("Stopped")); // no starting balance: only the connection refuses
        var stoppedConnection = await PullKit.SeedConnectionAsync(app, BankConnectionState.ReconnectNeeded, grant: "4d5e6f7a-8b9c-4d0e-a1f2-b3c4d5e6f7a8");
        await PullKit.LinkAsync(app, stoppedConnection, stopped, "acct-move-stopped");
        var unlisted = await new TestApi(app.Client()).CreateAccount(BudgetKit.Name("Unlisted"));
        var connection = await PullKit.SeedConnectionAsync(app);
        await PullKit.LinkAsync(app, connection, unlisted, "acct-move-gone", listed: false);
        PullKit.List(app, "acct-move-other");

        var fromStopped = await Move(app, app.Client(), stopped, "2026-10-01");
        var fromUnlisted = await Move(app, app.Client(), unlisted, "2026-10-01");

        Assert.Equal(HttpStatusCode.Conflict, fromStopped.StatusCode);
        Assert.Equal("bank_feed_account_unavailable", await BankFeedApp.Code(fromStopped));
        Assert.Equal("This account's bank feed cannot reach its bank account just now. Try again later, or connect the bank again.", await BankFeedApp.Detail(fromStopped));
        Assert.Equal(HttpStatusCode.Conflict, fromUnlisted.StatusCode);
        Assert.Equal("bank_feed_account_unavailable", await BankFeedApp.Code(fromUnlisted));
        Assert.Equal("This account's bank feed cannot reach its bank account just now. Try again later, or connect the bank again.", await BankFeedApp.Detail(fromUnlisted));
        Assert.DoesNotContain(PullKit.DataCalls(app), r => r.Uri.AbsolutePath.Contains("/transactions", StringComparison.Ordinal));
        Assert.Equal(PullKit.Start, (await LinkOfAsync(app, stopped)).StartDate);
        Assert.Equal(PullKit.Start, (await LinkOfAsync(app, unlisted)).StartDate);
    }

    [Fact]
    public async Task Rows_with_no_starting_balance_that_net_to_zero_answer_unchanged()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var account = await api.CreateAccount(BudgetKit.Name("Netting"));
        var connection = await PullKit.SeedConnectionAsync(app);
        await PullKit.LinkAsync(app, connection, account, Bank);
        Pages(app, On("tx-0", "2026-10-15", "-20.00"), On("tx-00", "2026-10-20", "20.00"));

        var answer = await BankFeedApp.Json(await Move(app, app.Client(), account, "2026-10-01"));

        Assert.Equal((2, "unchanged"), (answer["added"]!.GetValue<int>(), (string?)answer["startingBalance"]));
        Assert.DoesNotContain(await RowsAsync(app, account), r => r.IsStartingBalance);
    }

    [Fact]
    public async Task A_starting_balance_beyond_the_amounts_the_app_accepts_refuses_with_the_moves_own_words()
    {
        await using var app = BankFeedApp.Start();
        var (account, _) = await LinkedAsync(app);
        await app.DbIn(async db =>
        {
            var start = await db.Set<Transaction>().SingleAsync(t => t.AccountId == account && t.IsStartingBalance);
            start.AmountCents = Budgeting.Api.Import.ImportPlanner.MaxCents;
            await db.SaveChangesAsync();
        });
        Pages(app, On("tx-0", "2026-10-15", "-1.00"));

        var response = await Move(app, app.Client(), account, "2026-10-01");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("bank_feed_account_unavailable", await BankFeedApp.Code(response));
        Assert.Equal("The starting balance would be too large, so the start date cannot move earlier.", await BankFeedApp.Detail(response));
        Assert.DoesNotContain(await RowsAsync(app, account), r => r.ImportId == FeedRows.ImportIdFor(Bank, "tx-0"));
    }

    [Fact]
    public async Task A_closed_linked_account_is_refused_before_anything_is_sent_and_its_token_is_left_as_stored()
    {
        await using var app = BankFeedApp.Start();
        var (account, connection) = await LinkedAsync(app);
        await app.DbIn(async db =>
        {
            var row = await db.Set<Budgeting.Api.Accounts.Account>().SingleAsync(a => a.Id == account);
            row.IsClosed = true;
            await db.SaveChangesAsync();
        });
        // The next renewal would rotate the stored token: a refusal judged after it would leave a new token behind.
        app.Openfeed.RotateOnRefresh = false;
        var token = (await PullKit.ConnectionAsync(app, connection))!.RefreshTokenProtected;
        var sent = app.Openfeed.Requests.Count;

        var response = await Move(app, app.Client(), account, "2026-10-01");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("bank_feed_account_kind", await BankFeedApp.Code(response));
        Assert.Equal("Only an open account can take a bank feed. Reopen it first.", await BankFeedApp.Detail(response));
        Assert.Equal(sent, app.Openfeed.Requests.Count);
        Assert.Equal(token, (await PullKit.ConnectionAsync(app, connection))!.RefreshTokenProtected);
    }

    [Fact]
    public async Task While_a_pull_of_the_connection_runs_moving_is_409_busy_and_sends_nothing()
    {
        await using var app = BankFeedApp.Start();
        var (account, connection) = await LinkedAsync(app);
        var sent = app.Openfeed.Requests.Count;
        Assert.True(app.Service<BankFeedLocks>().TryEnter(connection, out var held));
        using (held)
        {
            var response = await Move(app, app.Client(), account, "2026-10-01");

            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal("bank_feed_busy", await BankFeedApp.Code(response));
            Assert.Equal(sent, app.Openfeed.Requests.Count);
        }
    }

    [Fact]
    public async Task An_account_with_no_bank_feed_is_404_and_a_member_is_refused()
    {
        await using var app = BankFeedApp.Start();
        var plain = await PullKit.AccountAsync(app);
        var (account, _) = await LinkedAsync(app);
        var memberId = await BudgetKit.AddUserAsync(app.Factory.Services, "move.member");
        await BudgetKit.GrantAsync(app.Factory.Services, memberId, TestHost.DefaultBudgetId);
        var sent = app.Openfeed.Requests.Count;

        var none = await Move(app, app.Client(), plain, "2026-10-01");
        var member = await Move(app, TestHost.As(app.Client(), memberId), account, "2026-10-01");

        Assert.Equal(HttpStatusCode.NotFound, none.StatusCode);
        Assert.Equal("That account has no bank feed.", await BankFeedApp.Detail(none));
        Assert.Equal(HttpStatusCode.Forbidden, member.StatusCode);
        Assert.Equal(sent, app.Openfeed.Requests.Count);
        Assert.Equal(new DateOnly(2026, 11, 1), (await LinkOfAsync(app, account)).StartDate);
    }
}
