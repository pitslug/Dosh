using System.Net;
using System.Text.Json.Nodes;
using Budgeting.Api.BankFeed;
using Budgeting.Api.Tests.Budgets;
using Budgeting.Api.Payees;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.BankFeed;

/// <summary>
/// A bank row matched with a typed one as it arrives (docs/SPEC.md 4.19, "On arrival, automatically" and "What a match does"),
/// against <see cref="StubOpenfeed"/>. All values are synthetic.
/// </summary>
public class BankMatchArrivalTests
{
    private const string Bank = "acct-match-1";

    [Theory]
    [InlineData(-3, true)]
    [InlineData(7, true)]
    [InlineData(-4, false)]
    [InlineData(8, false)]
    [InlineData(0, true)]
    public async Task A_typed_row_dated_from_3_days_before_to_7_days_after_the_bank_date_is_matched(int typedOffset, bool matched)
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var (account, connection, link) = await MatchKit.LinkedAsync(app, Bank, MatchKit.Bank("tx-1", "2026-11-12", "-42.50"));
        var typedDate = new DateOnly(2026, 11, 12).AddDays(typedOffset);
        var typed = await MatchKit.TypedAsync(api, account, typedDate.ToString("yyyy-MM-dd"), -4250);

        var summary = await PullKit.PullAsync(app, connection);

        var row = (await MatchKit.RowAsync(app, typed))!;
        var fed = await PullKit.RowsAsync(app, account);
        if (matched)
        {
            Assert.Equal((0, 1), (summary.Links[link].Created, summary.Links[link].Matched));
            Assert.Equal(typed, Assert.Single(fed).Id);
            Assert.Equal(MatchKit.ImportIdOf(Bank, "tx-1"), row.ImportId);
            Assert.Equal((new DateOnly(2026, 11, 12), TransactionState.Uncleared, true), (row.Date, row.State, row.NeedsApproval));
        }
        else
        {
            Assert.Equal((1, 0), (summary.Links[link].Created, summary.Links[link].Matched));
            Assert.NotEqual(typed, Assert.Single(fed).Id);
            Assert.Equal((null, typedDate, TransactionState.Cleared, false), (row.ImportId, row.Date, row.State, row.NeedsApproval));
            Assert.Null(await MatchKit.MatchOfAsync(app, typed));
        }
    }

    [Fact]
    public async Task A_match_keeps_the_typed_payee_category_and_memo_and_records_what_it_replaced()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var (account, connection, _) = await MatchKit.LinkedAsync(app, Bank, MatchKit.Bank("tx-1", "2026-11-12", "-42.50", "Invented Bank Name", "BANK MEMO 7"));
        var typed = await MatchKit.TypedAsync(api, account, "2026-11-10", -4250, payee: "My Grocer", memo: "weekly shop");
        var before = (await MatchKit.RowAsync(app, typed))!;
        var payeesBefore = await PayeeCountAsync(app);

        await PullKit.PullAsync(app, connection);

        var row = (await MatchKit.RowAsync(app, typed))!;
        Assert.Equal((before.PayeeId, before.CategoryId, "weekly shop"), (row.PayeeId, row.CategoryId, row.Memo));
        var match = (await MatchKit.MatchOfAsync(app, typed))!;
        Assert.Equal((new DateOnly(2026, 11, 10), TransactionState.Cleared, false, new DateOnly(2026, 11, 12), -4250L, "Invented Bank Name", "BANK MEMO 7"),
            (match.TypedDate, match.TypedState, match.TypedNeedsApproval, match.BankDate, match.BankAmountCents, match.BankPayeeName, match.BankMemo));
        // No provisional payee and no payee rule for a matched bank row.
        Assert.Equal(payeesBefore, await PayeeCountAsync(app));
        await app.Db(async db => Assert.False(await db.Set<PayeeRule>().IgnoreQueryFilters().AnyAsync()));
        var view = await MatchKit.RegisterRowAsync(api, account, typed);
        Assert.True(view.GetProperty("proposedMatch").GetBoolean());
    }

    [Fact]
    public async Task A_different_amount_or_another_account_is_not_matched()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var (account, connection, link) = await MatchKit.LinkedAsync(app, Bank, MatchKit.Bank("tx-1", "2026-11-12", "-42.50"));
        var other = await PullKit.AccountAsync(app);
        var wrongAmount = await MatchKit.TypedAsync(api, account, "2026-11-12", -4251);
        var otherAccount = await MatchKit.TypedAsync(api, other, "2026-11-12", -4250);

        var summary = await PullKit.PullAsync(app, connection);

        Assert.Equal((1, 0), (summary.Links[link].Created, summary.Links[link].Matched));
        Assert.Null((await MatchKit.RowAsync(app, wrongAmount))!.ImportId);
        Assert.Null((await MatchKit.RowAsync(app, otherAccount))!.ImportId);
    }

    [Fact]
    public async Task A_row_already_matched_is_not_matched_again()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var (account, connection, link) = await MatchKit.LinkedAsync(app, Bank, MatchKit.Bank("tx-1", "2026-11-12", "-42.50"));
        var typed = await MatchKit.TypedAsync(api, account, "2026-11-12", -4250);
        await PullKit.PullAsync(app, connection);
        app.Openfeed.TransactionPages[0].Add(MatchKit.Bank("tx-2", "2026-11-12", "-42.50"));

        var again = await PullKit.PullAsync(app, connection);

        Assert.Equal((1, 1, 0), (again.Links[link].Created, again.Links[link].AlreadyIn, again.Links[link].Matched));
        Assert.Equal(MatchKit.ImportIdOf(Bank, "tx-1"), (await MatchKit.RowAsync(app, typed))!.ImportId);
    }

    [Fact]
    public async Task A_reconciled_row_a_starting_balance_and_a_balancing_row_are_not_matched()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        // The account's starting balance is 100.00 on 1 November.
        var (account, connection, link) = await MatchKit.LinkedAsync(app, Bank,
            MatchKit.Bank("tx-1", "2026-11-12", "-42.50"), MatchKit.Bank("tx-2", "2026-11-03", "100.00"), MatchKit.Bank("tx-3", "2026-11-14", "7.00"));
        var reconciled = await MatchKit.TypedAsync(api, account, "2026-11-12", -4250);
        await MatchKit.SetAsync(app, reconciled, t => t.State = TransactionState.Reconciled);
        var balancing = await MatchKit.TypedAsync(api, account, "2026-11-14", 700);
        await MatchKit.SetAsync(app, balancing, t => t.IsBalancing = true);

        var summary = await PullKit.PullAsync(app, connection);

        Assert.Equal((3, 0), (summary.Links[link].Created, summary.Links[link].Matched));
        Assert.Null((await MatchKit.RowAsync(app, reconciled))!.ImportId);
        Assert.Null((await MatchKit.RowAsync(app, balancing))!.ImportId);
        Assert.DoesNotContain(await MatchKit.AllOnAsync(app, account), t => t.IsStartingBalance && t.ImportId is not null);
    }

    [Fact]
    public async Task A_split_is_matched_as_a_whole_and_its_lines_stay()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var (account, connection, link) = await MatchKit.LinkedAsync(app, Bank, MatchKit.Bank("tx-1", "2026-11-12", "-50.00"));
        var a = await api.Spending();
        var b = await api.NewCategory(BudgetKit.Name("Other"));
        var split = (await api.CreateTransaction(new
        {
            accountId = account, date = "2026-11-11", amountCents = -5000, payeeName = "Split Shop", cleared = true,
            splits = new object[] { new { categoryId = a, amountCents = -3000 }, new { categoryId = b, amountCents = -2000 } },
        })).Id();

        var summary = await PullKit.PullAsync(app, connection);

        Assert.Equal(1, summary.Links[link].Matched);
        var rows = await MatchKit.AllOnAsync(app, account);
        var lines = rows.Where(t => t.SplitParentId == split).ToList();
        Assert.Equal(2, lines.Count);
        Assert.All(rows.Where(t => t.Id == split || t.SplitParentId == split), t =>
            Assert.Equal((new DateOnly(2026, 11, 12), TransactionState.Uncleared, true), (t.Date, t.State, t.NeedsApproval)));
        Assert.Equal(MatchKit.ImportIdOf(Bank, "tx-1"), rows.Single(t => t.Id == split).ImportId);
        Assert.All(lines, l => Assert.Null(l.ImportId));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Either_leg_of_a_transfer_is_matched_and_both_legs_keep_one_date(bool outOfTheLinkedAccount)
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var amount = outOfTheLinkedAccount ? "-80.00" : "80.00";
        var (account, connection, link) = await MatchKit.LinkedAsync(app, Bank, MatchKit.Bank("tx-1", "2026-11-12", amount));
        var savings = await PullKit.AccountAsync(app);
        var created = await api.CreateTransaction(outOfTheLinkedAccount
            ? new { accountId = account, date = "2026-11-10", amountCents = -8000, transferAccountId = savings, cleared = true }
            : (object)new { accountId = savings, date = "2026-11-10", amountCents = -8000, transferAccountId = account, cleared = true });
        var legs = (await MatchKit.AllOnAsync(app, account)).Concat(await MatchKit.AllOnAsync(app, savings)).Where(t => t.TransferPairId is not null).ToList();
        var here = legs.Single(t => t.AccountId == account);
        var there = legs.Single(t => t.AccountId == savings);

        var summary = await PullKit.PullAsync(app, connection);

        Assert.Equal(1, summary.Links[link].Matched);
        var matchedLeg = (await MatchKit.RowAsync(app, here.Id))!;
        var otherLeg = (await MatchKit.RowAsync(app, there.Id))!;
        Assert.Equal((MatchKit.ImportIdOf(Bank, "tx-1"), TransactionState.Uncleared, true), (matchedLeg.ImportId, matchedLeg.State, matchedLeg.NeedsApproval));
        Assert.Equal(new DateOnly(2026, 11, 12), matchedLeg.Date);
        Assert.Equal(new DateOnly(2026, 11, 12), otherLeg.Date);
        // The other leg keeps its own state and has no import id.
        Assert.Equal((there.State, there.NeedsApproval, (string?)null), (otherLeg.State, otherLeg.NeedsApproval, otherLeg.ImportId));
        Assert.Equal(created.Id(), outOfTheLinkedAccount ? here.Id : there.Id);
    }

    [Fact]
    public async Task A_row_typed_after_its_bank_row_came_in_is_not_merged_by_a_later_pull()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var (account, connection, link) = await MatchKit.LinkedAsync(app, Bank, MatchKit.Bank("tx-1", "2026-11-12", "-42.50"));
        await PullKit.PullAsync(app, connection);
        var typed = await MatchKit.TypedAsync(api, account, "2026-11-12", -4250);

        var again = await PullKit.PullAsync(app, connection);

        Assert.Equal((0, 1, 0), (again.Links[link].Created, again.Links[link].AlreadyIn, again.Links[link].Matched));
        Assert.Null((await MatchKit.RowAsync(app, typed))!.ImportId);
    }

    [Fact]
    public async Task The_nearest_typed_date_wins()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var (account, connection, _) = await MatchKit.LinkedAsync(app, Bank, MatchKit.Bank("tx-1", "2026-11-12", "-42.50"));
        var far = await MatchKit.TypedAsync(api, account, "2026-11-10", -4250);
        var near = await MatchKit.TypedAsync(api, account, "2026-11-13", -4250);

        await PullKit.PullAsync(app, connection);

        Assert.NotNull((await MatchKit.RowAsync(app, near))!.ImportId);
        Assert.Null((await MatchKit.RowAsync(app, far))!.ImportId);
    }

    [Fact]
    public async Task A_tie_on_the_nearest_date_matches_nothing()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var (account, connection, link) = await MatchKit.LinkedAsync(app, Bank, MatchKit.Bank("tx-1", "2026-11-12", "-42.50"));
        var before = await MatchKit.TypedAsync(api, account, "2026-11-10", -4250);
        var after = await MatchKit.TypedAsync(api, account, "2026-11-14", -4250);

        var summary = await PullKit.PullAsync(app, connection);

        Assert.Equal((1, 0), (summary.Links[link].Created, summary.Links[link].Matched));
        Assert.Null((await MatchKit.RowAsync(app, before))!.ImportId);
        Assert.Null((await MatchKit.RowAsync(app, after))!.ImportId);
    }

    [Fact]
    public async Task One_typed_row_matches_one_of_two_bank_rows_in_a_pull_and_the_other_is_added()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var (account, connection, link) = await MatchKit.LinkedAsync(app, Bank,
            MatchKit.Bank("tx-1", "2026-11-12", "-42.50"), MatchKit.Bank("tx-2", "2026-11-13", "-42.50"));
        var typed = await MatchKit.TypedAsync(api, account, "2026-11-12", -4250);

        var summary = await PullKit.PullAsync(app, connection);

        Assert.Equal((1, 1), (summary.Links[link].Created, summary.Links[link].Matched));
        Assert.Equal(2, (await PullKit.RowsAsync(app, account)).Count);
        Assert.NotNull((await MatchKit.RowAsync(app, typed))!.ImportId);
    }

    [Fact]
    public async Task A_typed_row_pairs_with_its_nearest_bank_row_even_when_a_farther_one_arrives_first()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var (account, connection, link) = await MatchKit.LinkedAsync(app, Bank,
            MatchKit.Bank("tx-far", "2026-11-15", "-42.50"), MatchKit.Bank("tx-near", "2026-11-12", "-42.50"));
        var typed = await MatchKit.TypedAsync(api, account, "2026-11-12", -4250);

        var summary = await PullKit.PullAsync(app, connection);

        Assert.Equal((1, 1), (summary.Links[link].Created, summary.Links[link].Matched));
        Assert.Equal(MatchKit.ImportIdOf(Bank, "tx-near"), (await MatchKit.RowAsync(app, typed))!.ImportId);
    }

    [Fact]
    public async Task A_typed_row_equally_near_two_bank_rows_matches_nothing()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var (account, connection, link) = await MatchKit.LinkedAsync(app, Bank,
            MatchKit.Bank("tx-1", "2026-11-10", "-42.50"), MatchKit.Bank("tx-2", "2026-11-14", "-42.50"));
        var typed = await MatchKit.TypedAsync(api, account, "2026-11-12", -4250);

        var summary = await PullKit.PullAsync(app, connection);

        Assert.Equal((2, 0), (summary.Links[link].Created, summary.Links[link].Matched));
        Assert.Null((await MatchKit.RowAsync(app, typed))!.ImportId);
    }

    [Fact]
    public async Task Two_typed_rows_each_pair_with_their_own_nearest_bank_row_in_one_pull()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var (account, connection, link) = await MatchKit.LinkedAsync(app, Bank,
            MatchKit.Bank("tx-1", "2026-11-12", "-42.50"), MatchKit.Bank("tx-2", "2026-11-20", "-42.50"));
        var first = await MatchKit.TypedAsync(api, account, "2026-11-11", -4250);
        var second = await MatchKit.TypedAsync(api, account, "2026-11-19", -4250);

        var summary = await PullKit.PullAsync(app, connection);

        Assert.Equal((0, 2), (summary.Links[link].Created, summary.Links[link].Matched));
        Assert.Equal(MatchKit.ImportIdOf(Bank, "tx-1"), (await MatchKit.RowAsync(app, first))!.ImportId);
        Assert.Equal(MatchKit.ImportIdOf(Bank, "tx-2"), (await MatchKit.RowAsync(app, second))!.ImportId);
    }

    [Fact]
    public async Task A_second_pull_after_a_match_counts_the_bank_row_as_already_in()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var (account, connection, link) = await MatchKit.LinkedAsync(app, Bank, MatchKit.Bank("tx-1", "2026-11-12", "-42.50"));
        await MatchKit.TypedAsync(api, account, "2026-11-12", -4250);
        await PullKit.PullAsync(app, connection);

        var again = await PullKit.PullAsync(app, connection);

        Assert.Equal((0, 1, 0), (again.Links[link].Created, again.Links[link].AlreadyIn, again.Links[link].Matched));
        Assert.Single(await PullKit.RowsAsync(app, account));
    }

    [Fact]
    public async Task Deleting_a_matched_row_leaves_a_tombstone_so_a_pull_never_brings_it_back()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var (account, connection, link) = await MatchKit.LinkedAsync(app, Bank, MatchKit.Bank("tx-1", "2026-11-12", "-42.50"));
        var typed = await MatchKit.TypedAsync(api, account, "2026-11-12", -4250);
        await PullKit.PullAsync(app, connection);

        await api.Ok(api.Delete($"/api/transactions/{typed}"));

        Assert.Equal(1, await MatchKit.TombstonesAsync(app, account));
        Assert.Null(await MatchKit.MatchOfAsync(app, typed));
        var again = await PullKit.PullAsync(app, connection);
        Assert.Equal((0, 1), (again.Links[link].Created, again.Links[link].PreviouslyDeleted));
        Assert.Empty(await PullKit.RowsAsync(app, account));
    }

    [Fact]
    public async Task Linking_an_existing_account_matches_its_typed_rows_as_a_pull_does()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        PullKit.List(app, "acct-link-match");
        app.Openfeed.TransactionPages.Add([MatchKit.Bank("tx-1", "2026-11-12", "-42.50")]);
        var typed = await MatchKit.TypedAsync(api, account, "2026-11-11", -4250);

        var linked = await app.Keep(app.Client().PutAsync($"/api/budgets/{TestHost.DefaultBudgetId}/accounts/{account}/bank-link",
            System.Net.Http.Json.JsonContent.Create(new { connectionId = connection, bankAccountId = "acct-link-match", startDate = "2026-11-01" })));

        Assert.True(linked.IsSuccessStatusCode, await linked.Content.ReadAsStringAsync());
        Assert.Equal(typed, Assert.Single(await PullKit.RowsAsync(app, account)).Id);
        Assert.NotNull(await MatchKit.MatchOfAsync(app, typed));
    }

    [Fact]
    public async Task A_pulls_database_reads_do_not_grow_with_its_matches()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        async Task<int> CountAsync(int rows, string grant)
        {
            var account = await PullKit.AccountAsync(app);
            var savings = await PullKit.AccountAsync(app);
            var connection = await PullKit.SeedConnectionAsync(app, grant: grant);
            var bank = "acct-match-cost-" + rows;
            await PullKit.LinkAsync(app, connection, account, bank);
            var page = new List<JsonObject>();
            // Every row an amount of its own; every other row has a typed row to match: a plain row, a split or a transfer leg in turn.
            for (var i = 0; i < rows; i++)
            {
                var cents = -(1000 + i);
                page.Add(MatchKit.Bank($"{bank}-{i}", "2026-11-12", (cents / 100m).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture), $"Merchant {bank} {i}"));
                if (i % 2 != 0) continue;
                object body = (i / 2 % 3) switch
                {
                    0 => new { accountId = account, date = "2026-11-11", amountCents = cents, payeeName = $"Typed {bank} {i}", categoryId = await api.Spending(), cleared = true },
                    1 => new
                    {
                        accountId = account, date = "2026-11-11", amountCents = cents, payeeName = $"Typed {bank} {i}", cleared = true,
                        splits = new object[] { new { categoryId = await api.Spending(), amountCents = cents + 1 }, new { categoryId = await api.Spending(), amountCents = -1 } },
                    },
                    _ => new { accountId = account, date = "2026-11-11", amountCents = cents, transferAccountId = savings, cleared = true },
                };
                await api.CreateTransaction(body);
            }
            app.Openfeed.TransactionPages.Clear();
            app.Openfeed.TransactionPages.Add(page);
            app.Queries.Start();
            var summary = await PullKit.PullAsync(app, connection);
            var reads = app.Queries.Reads;
            app.Queries.On = false;
            var counts = Assert.Single(summary.Links).Value;
            Assert.Equal((rows / 2, rows / 2), (counts.Matched, counts.Created));
            return reads;
        }

        var few = await CountAsync(12, "11111111-2222-4333-8444-555555555555");
        var many = await CountAsync(120, "22222222-3333-4444-8555-666666666666");

        Assert.Equal(few, many);
    }

    private static async Task<int> PayeeCountAsync(BankFeedApp app)
    {
        var count = 0;
        await app.Db(async db => count = await db.Set<Payee>().IgnoreQueryFilters().CountAsync());
        return count;
    }
}
