using System.Net;
using Budgeting.Api.BankFeed;
using Budgeting.Api.Data;
using Budgeting.Api.Payees;
using Budgeting.Api.Tests.Auth;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.BankFeed;

/// <summary>
/// Matching's edges (docs/SPEC.md 4.19): a reconciled other leg, a transfer between two linked accounts, a bank row made a
/// transfer with an imported row, transfer legs and splits through Merge, Unmatch and undo, a race with an approve, a changed date,
/// and the clock. All values are synthetic.
/// </summary>
public class BankMatchEdgeTests
{
    private const string Bank = "acct-edge-1";

    private static Task<HttpResponseMessage> Merge(TestApi api, Guid bankId, Guid typedId) => api.Post("/api/transactions/merge", new { bankId, typedId });

    private static Task<HttpResponseMessage> Unmatch(TestApi api, Guid id) => api.Post($"/api/transactions/{id}/unmatch", null);

    private static async Task<Guid> Step(Task<HttpResponseMessage> request, TestApi api) => (await api.Ok(request)).GetProperty("undoStepId").GetGuid();

    /// <summary>A transfer typed by hand from <paramref name="from"/> to <paramref name="to"/>: (the leg on from, the leg on to).</summary>
    private static async Task<(Transaction From, Transaction To)> TransferAsync(BankFeedApp app, TestApi api, Guid from, Guid to, string date, long cents)
    {
        await api.CreateTransaction(new { accountId = from, date, amountCents = cents, transferAccountId = to, cleared = true });
        var legs = (await MatchKit.AllOnAsync(app, from)).Concat(await MatchKit.AllOnAsync(app, to)).Where(t => t.TransferPairId is not null).ToList();
        return (legs.Single(t => t.AccountId == from), legs.Single(t => t.AccountId == to));
    }

    [Fact]
    public async Task A_typed_leg_whose_reconciled_other_leg_would_move_date_is_not_matched_on_arrival()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var (account, connection, link) = await MatchKit.LinkedAsync(app, Bank, MatchKit.Bank("tx-1", "2026-11-12", "-80.00"));
        var savings = await PullKit.AccountAsync(app);
        var (here, there) = await TransferAsync(app, api, account, savings, "2026-11-10", -8000);
        await MatchKit.SetAsync(app, there.Id, t => t.State = TransactionState.Reconciled);

        var summary = await PullKit.PullAsync(app, connection);

        Assert.Equal((1, 0), (summary.Links[link].Created, summary.Links[link].Matched));
        Assert.Equal(((string?)null, new DateOnly(2026, 11, 10)), ((await MatchKit.RowAsync(app, here.Id))!.ImportId, (await MatchKit.RowAsync(app, here.Id))!.Date));
        Assert.Equal(new DateOnly(2026, 11, 10), (await MatchKit.RowAsync(app, there.Id))!.Date);
    }

    [Fact]
    public async Task A_typed_leg_whose_reconciled_other_leg_keeps_its_date_is_still_matched_on_arrival()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var (account, connection, link) = await MatchKit.LinkedAsync(app, Bank, MatchKit.Bank("tx-1", "2026-11-12", "-80.00"));
        var savings = await PullKit.AccountAsync(app);
        var (here, there) = await TransferAsync(app, api, account, savings, "2026-11-12", -8000);
        await MatchKit.SetAsync(app, there.Id, t => t.State = TransactionState.Reconciled);

        var summary = await PullKit.PullAsync(app, connection);

        Assert.Equal(1, summary.Links[link].Matched);
        Assert.NotNull((await MatchKit.RowAsync(app, here.Id))!.ImportId);
    }

    [Fact]
    public async Task Merge_refuses_when_it_would_move_a_reconciled_other_legs_date()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var (account, connection, _) = await MatchKit.LinkedAsync(app, Bank, MatchKit.Bank("tx-1", "2026-11-12", "-80.00"));
        await PullKit.PullAsync(app, connection);
        var bank = Assert.Single(await PullKit.RowsAsync(app, account));
        var savings = await PullKit.AccountAsync(app);
        var (here, there) = await TransferAsync(app, api, account, savings, "2026-11-25", -8000);
        await MatchKit.SetAsync(app, there.Id, t => t.State = TransactionState.Reconciled);

        var response = await Merge(api, bank.Id, here.Id);

        Assert.Equal(TransactionRules.OtherLegReconciled, await TestApi.Problem(response, HttpStatusCode.Conflict));
        Assert.Null((await MatchKit.RowAsync(app, here.Id))!.ImportId);
        Assert.Equal(new DateOnly(2026, 11, 25), (await MatchKit.RowAsync(app, there.Id))!.Date);
        Assert.NotNull(await MatchKit.RowAsync(app, bank.Id));
    }

    [Fact]
    public async Task Unmatch_refuses_when_it_would_move_a_reconciled_other_legs_date()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var (account, connection, _) = await MatchKit.LinkedAsync(app, Bank, MatchKit.Bank("tx-1", "2026-11-12", "-80.00"));
        var savings = await PullKit.AccountAsync(app);
        var (here, there) = await TransferAsync(app, api, account, savings, "2026-11-10", -8000);
        await PullKit.PullAsync(app, connection);
        Assert.NotNull((await MatchKit.RowAsync(app, here.Id))!.ImportId);
        await MatchKit.SetAsync(app, there.Id, t => t.State = TransactionState.Reconciled);

        var response = await Unmatch(api, here.Id);

        Assert.Equal(TransactionRules.OtherLegReconciled, await TestApi.Problem(response, HttpStatusCode.Conflict));
        Assert.NotNull(await MatchKit.MatchOfAsync(app, here.Id));
        Assert.Equal(new DateOnly(2026, 11, 12), (await MatchKit.RowAsync(app, there.Id))!.Date);
    }

    [Fact]
    public async Task Both_legs_of_a_transfer_between_two_linked_accounts_match_and_the_second_moves_no_date()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var everyday = await PullKit.AccountAsync(app);
        var savings = await PullKit.AccountAsync(app);
        var first = await PullKit.SeedConnectionAsync(app, grant: "11111111-2222-4333-8444-555555555555");
        var second = await PullKit.SeedConnectionAsync(app, grant: "22222222-3333-4444-8555-666666666666");
        await PullKit.LinkAsync(app, first, everyday, "acct-edge-a");
        await PullKit.LinkAsync(app, second, savings, "acct-edge-b");
        var (out_, in_) = await TransferAsync(app, api, everyday, savings, "2026-11-10", -8000);
        app.Openfeed.TransactionPages.Add([MatchKit.Bank("tx-a", "2026-11-12", "-80.00")]);
        await PullKit.PullAsync(app, first);
        app.Openfeed.TransactionPages.Clear();
        app.Openfeed.TransactionPages.Add([MatchKit.Bank("tx-b", "2026-11-13", "80.00")]);

        await PullKit.PullAsync(app, second);

        var outRow = (await MatchKit.RowAsync(app, out_.Id))!;
        var inRow = (await MatchKit.RowAsync(app, in_.Id))!;
        Assert.Equal((MatchKit.ImportIdOf("acct-edge-a", "tx-a"), new DateOnly(2026, 11, 12)), (outRow.ImportId, outRow.Date));
        Assert.Equal((MatchKit.ImportIdOf("acct-edge-b", "tx-b"), new DateOnly(2026, 11, 12), TransactionState.Uncleared, true),
            (inRow.ImportId, inRow.Date, inRow.State, inRow.NeedsApproval));
        Assert.False((await MatchKit.MatchOfAsync(app, in_.Id))!.DateMoved);

        await api.Ok(Unmatch(api, in_.Id));
        Assert.Equal(new DateOnly(2026, 11, 12), (await MatchKit.RowAsync(app, in_.Id))!.Date);
        Assert.Equal(new DateOnly(2026, 11, 12), (await MatchKit.RowAsync(app, out_.Id))!.Date);
        Assert.Null((await MatchKit.RowAsync(app, in_.Id))!.ImportId);

        await api.Ok(Unmatch(api, out_.Id));
        Assert.Equal(new DateOnly(2026, 11, 10), (await MatchKit.RowAsync(app, out_.Id))!.Date);
        Assert.Equal(new DateOnly(2026, 11, 10), (await MatchKit.RowAsync(app, in_.Id))!.Date);
    }

    [Fact]
    public async Task Merge_refuses_a_bank_row_made_a_transfer_with_an_imported_row()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var (account, connection, _) = await MatchKit.LinkedAsync(app, Bank, MatchKit.Bank("tx-1", "2026-11-12", "-80.00"));
        await PullKit.PullAsync(app, connection);
        var bank = Assert.Single(await PullKit.RowsAsync(app, account));
        var savings = await PullKit.AccountAsync(app);
        var other = (await Ingest.ImportKit.AddAsync(app.Factory.Services, Ingest.ImportKit.Plain(savings, "bank-feed:other-side", amountCents: 8000, date: "2026-11-12"))).TransactionId!.Value;
        var pair = Guid.NewGuid();
        await MatchKit.SetAsync(app, bank.Id, t => { t.TransferAccountId = savings; t.TransferPairId = pair; t.PayeeId = null; });
        await MatchKit.SetAsync(app, other, t => { t.TransferAccountId = account; t.TransferPairId = pair; t.PayeeId = null; });
        var typed = await MatchKit.TypedAsync(api, account, "2026-11-28", -8000);

        var response = await Merge(api, bank.Id, typed);

        Assert.Equal(BankMatchWriter.BankLegImportedText, await TestApi.Problem(response, HttpStatusCode.Conflict));
        Assert.NotNull(await MatchKit.RowAsync(app, other));
        Assert.NotNull(await MatchKit.RowAsync(app, bank.Id));
    }

    [Fact]
    public async Task Merge_unmatch_undo_and_redo_on_a_transfer_leg_move_both_legs_dates_together()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var (account, connection, _) = await MatchKit.LinkedAsync(app, Bank, MatchKit.Bank("tx-1", "2026-11-12", "-80.00"));
        await PullKit.PullAsync(app, connection);
        var bank = Assert.Single(await PullKit.RowsAsync(app, account));
        var savings = await PullKit.AccountAsync(app);
        var (here, there) = await TransferAsync(app, api, account, savings, "2026-11-28", -8000);
        async Task Dates(string expected)
        {
            var date = DateOnly.Parse(expected, System.Globalization.CultureInfo.InvariantCulture);
            Assert.Equal((date, date), ((await MatchKit.RowAsync(app, here.Id))!.Date, (await MatchKit.RowAsync(app, there.Id))!.Date));
        }

        var merged = await Step(Merge(api, bank.Id, here.Id), api);
        await Dates("2026-11-12");
        // The other leg keeps its own state and approval.
        Assert.Equal((there.State, there.NeedsApproval), ((await MatchKit.RowAsync(app, there.Id))!.State, (await MatchKit.RowAsync(app, there.Id))!.NeedsApproval));
        await api.Ok(api.Post($"/api/undo-steps/{merged}/undo", null));
        await Dates("2026-11-28");
        await api.Ok(api.Post($"/api/undo-steps/{merged}/redo", null));
        await Dates("2026-11-12");

        var unmatched = await Step(Unmatch(api, here.Id), api);
        await Dates("2026-11-28");
        await api.Ok(api.Post($"/api/undo-steps/{unmatched}/undo", null));
        await Dates("2026-11-12");
        await api.Ok(api.Post($"/api/undo-steps/{unmatched}/redo", null));
        await Dates("2026-11-28");
    }

    [Fact]
    public async Task Merge_unmatch_undo_and_redo_on_a_split_move_its_lines_with_it()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var (account, connection, _) = await MatchKit.LinkedAsync(app, Bank, MatchKit.Bank("tx-1", "2026-11-12", "-50.00"));
        await PullKit.PullAsync(app, connection);
        var bank = Assert.Single(await PullKit.RowsAsync(app, account));
        var split = (await api.CreateTransaction(new
        {
            accountId = account, date = "2026-11-28", amountCents = -5000, payeeName = "Split Shop", cleared = true,
            splits = new object[] { new { categoryId = await api.Spending(), amountCents = -3000 }, new { categoryId = await api.Spending(), amountCents = -2000 } },
        })).Id();
        async Task Rows(string date, TransactionState state, bool waiting)
        {
            var expected = (DateOnly.Parse(date, System.Globalization.CultureInfo.InvariantCulture), state, waiting);
            var rows = (await MatchKit.AllOnAsync(app, account)).Where(t => t.Id == split || t.SplitParentId == split).ToList();
            Assert.Equal(3, rows.Count);
            foreach (var row in rows) Assert.Equal(expected, (row.Date, row.State, row.NeedsApproval));
        }

        var merged = await Step(Merge(api, bank.Id, split), api);
        await Rows("2026-11-12", TransactionState.Uncleared, true);
        await api.Ok(api.Post($"/api/undo-steps/{merged}/undo", null));
        await Rows("2026-11-28", TransactionState.Cleared, false);
        await api.Ok(api.Post($"/api/undo-steps/{merged}/redo", null));
        await Rows("2026-11-12", TransactionState.Uncleared, true);

        var unmatched = await Step(Unmatch(api, split), api);
        await Rows("2026-11-28", TransactionState.Cleared, false);
        await api.Ok(api.Post($"/api/undo-steps/{unmatched}/undo", null));
        await Rows("2026-11-12", TransactionState.Uncleared, true);
    }

    [Fact]
    public async Task A_merge_racing_an_approve_of_its_bank_row_saves_nothing()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var (account, connection, _) = await MatchKit.LinkedAsync(app, Bank, MatchKit.Bank("tx-1", "2026-11-12", "-42.50"));
        await PullKit.PullAsync(app, connection);
        var bank = Assert.Single(await PullKit.RowsAsync(app, account));
        var typed = await MatchKit.TypedAsync(api, account, "2026-11-28", -4250);
        var category = await api.Spending();
        app.BeforeSave.Arm(db => db.ChangeTracker.Entries<BankMatch>().Any(e => e.State == EntityState.Added),
            async () => await api.Ok(new TestApi(app.Client()).Patch($"/api/transactions/{bank.Id}", new { categoryId = category, cleared = true })));

        var response = await Merge(api, bank.Id, typed);

        Assert.True(app.BeforeSave.Ran);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Null((await MatchKit.RowAsync(app, typed))!.ImportId);
        Assert.Null(await MatchKit.MatchOfAsync(app, typed));
        Assert.Equal((false, TransactionState.Cleared), ((await MatchKit.RowAsync(app, bank.Id))!.NeedsApproval, (await MatchKit.RowAsync(app, bank.Id))!.State));
    }

    [Fact]
    public async Task Unmatch_keeps_a_date_the_person_changed_after_the_match()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var (account, connection, _) = await MatchKit.LinkedAsync(app, Bank, MatchKit.Bank("tx-1", "2026-11-12", "-42.50"));
        var typed = await MatchKit.TypedAsync(api, account, "2026-11-10", -4250);
        await PullKit.PullAsync(app, connection);
        await api.Ok(api.Patch($"/api/transactions/{typed}", new { date = "2026-11-20" }));

        await api.Ok(Unmatch(api, typed));

        var row = (await MatchKit.RowAsync(app, typed))!;
        Assert.Equal((new DateOnly(2026, 11, 20), TransactionState.Cleared, (string?)null), (row.Date, row.State, row.ImportId));
    }

    [Fact]
    public async Task A_pull_logs_how_many_bank_rows_it_matched()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var (account, connection, link) = await MatchKit.LinkedAsync(app, Bank, MatchKit.Bank("tx-1", "2026-11-12", "-42.50"), MatchKit.Bank("tx-2", "2026-11-14", "-7.00"));
        await MatchKit.TypedAsync(api, account, "2026-11-12", -4250);

        await PullKit.PullAsync(app, connection);

        Assert.Contains($"Bank feed link pulled {link} 1 1 0", app.Logs.All);
    }

    [Fact]
    public async Task Unmatch_and_an_automatic_payee_rule_take_their_times_from_the_injected_clock()
    {
        var clock = new ManualClock { Now = Timestamps.ToMicroseconds(DateTimeOffset.UtcNow.AddMinutes(-97)) };
        await using var app = BankFeedApp.Start(clock: clock);
        var api = new TestApi(app.Client());
        var (account, connection, _) = await MatchKit.LinkedAsync(app, Bank, MatchKit.Bank("tx-1", "2026-11-12", "-42.50", "Invented Clock Grocer"),
            MatchKit.Bank("tx-2", "2026-11-20", "-9.00", "Invented Provisional Name"));
        var typed = await MatchKit.TypedAsync(api, account, "2026-11-12", -4250);
        await PullKit.PullAsync(app, connection);

        await api.Ok(Unmatch(api, typed));
        var waiting = (await PullKit.RowsAsync(app, account)).Single(t => t.AmountCents == -900);
        await api.Ok(api.Patch($"/api/transactions/{waiting.Id}", new { payeeName = "Typed Grocer" }));

        Assert.Equal(clock.Now, (await PullKit.RowsAsync(app, account)).Single(t => t.AmountCents == -4250 && t.Id != typed).CreatedAt);
        PayeeRule? rule = null;
        await app.Db(async db => rule = await db.Set<PayeeRule>().IgnoreQueryFilters().AsNoTracking().SingleAsync());
        Assert.Equal(clock.Now, rule!.CreatedAt);
    }

    [Fact]
    public async Task A_register_read_loads_only_the_bank_matches_of_rows_still_waiting()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var (account, connection, _) = await MatchKit.LinkedAsync(app, Bank, MatchKit.Bank("tx-1", "2026-11-12", "-42.50"));
        await PullKit.PullAsync(app, connection);
        await api.Transactions(account);
        app.Queries.Start();

        await api.Transactions(account);

        app.Queries.On = false;
        var read = Assert.Single(app.Queries.Texts, t => t.Contains("\"BankMatches\"", StringComparison.Ordinal));
        // Narrowed to the rows being returned, not every record in the budget (whose filter alone would also make a WHERE).
        Assert.Contains("\"TransactionId\"", read[read.IndexOf("WHERE", StringComparison.Ordinal)..], StringComparison.Ordinal);
    }
}
