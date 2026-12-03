using System.Data.Common;
using Budgeting.Api.Tests.Budgets;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore.Diagnostics;
using static Budgeting.Api.Tests.Ingest.ImportKit;

namespace Budgeting.Api.Tests.Accounts;

/// <summary>
/// Each account's <c>attentionCount</c> (SPEC 4.2): its transactions waiting for approval or with no category in the
/// sense of SPEC 3. A row is counted once whatever the reasons; a split once, by its parent. All data is invented.
/// </summary>
public class AttentionCountTests(TestHost host) : IClassFixture<TestHost>
{
    private readonly TestApi _api = new(host.CreateClient());

    private static readonly object Loan = new { rateBasisPoints = 600, repaymentCents = 150000, frequency = "monthly", nextDue = "2026-12-01" };

    private async Task<int> Count(Guid accountId, TestApi? api = null) =>
        (await (api ?? _api).Account(accountId)).GetProperty("attentionCount").GetInt32();

    [Fact]
    public async Task An_account_with_nothing_waiting_reports_zero()
    {
        var id = await _api.CreateAccount("Quiet Cash", openingCents: 50000);
        await _api.CreateTransaction(new { accountId = id, date = "2026-11-05", amountCents = -1000, categoryId = await _api.Spending(), cleared = true });

        Assert.Equal(0, await Count(id));
    }

    [Fact]
    public async Task A_row_waiting_for_approval_counts_even_with_a_category()
    {
        var id = await _api.CreateAccount("Waiting Cash");
        await AddAsync(host.Services, Plain(id, "att:approve", categoryId: await _api.Spending()));

        Assert.Equal(1, await Count(id));
    }

    [Fact]
    public async Task An_approved_row_with_no_category_counts()
    {
        var id = await _api.CreateAccount("Uncategorised Cash");
        await AddAsync(host.Services, Plain(id, "att:nocat", needsApproval: false));

        Assert.Equal(1, await Count(id));
    }

    [Fact]
    public async Task A_row_both_waiting_and_uncategorised_counts_once()
    {
        var id = await _api.CreateAccount("Both Cash");
        await _api.Ingest(id, new { importId = "att:both", date = "2026-11-10", amountCents = -2500, payeeName = "Att Shop" });

        Assert.Equal(1, await Count(id));
    }

    [Fact]
    public async Task Income_a_split_a_starting_balance_and_a_transfer_between_cash_accounts_do_not_count()
    {
        var id = await _api.CreateAccount("Settled Cash", openingCents: 100000);
        var other = await _api.CreateAccount("Settled Savings");
        var food = await _api.NewCategory("Att Food");
        var fuel = await _api.NewCategory("Att Fuel");
        await _api.CreateTransaction(new { accountId = id, date = "2026-11-03", amountCents = 200000, isIncome = true, cleared = true });
        await AddAsync(host.Services, Plain(id, "att:split", -3000, state: TransactionState.Cleared, needsApproval: false) with
        {
            Splits = [new SplitInput(food, -2000, null), new SplitInput(fuel, -1000, null)],
        });
        await _api.CreateTransaction(new { accountId = id, date = "2026-11-04", amountCents = -5000, transferAccountId = other });

        Assert.Equal(0, await Count(id));
        Assert.Equal(0, await Count(other));
    }

    [Fact]
    public async Task A_split_waiting_for_approval_counts_once_by_its_parent()
    {
        var id = await _api.CreateAccount("Split Cash");
        var food = await _api.NewCategory("Att Split Food");
        var fuel = await _api.NewCategory("Att Split Fuel");
        await AddAsync(host.Services, Plain(id, "att:split-waiting", -3000) with
        {
            Splits = [new SplitInput(food, -2000, null), new SplitInput(fuel, -1000, null)],
        });

        Assert.Equal(1, await Count(id));
    }

    [Fact]
    public async Task A_transfer_with_a_loan_needs_a_category_and_counts_once_on_its_cash_leg_until_it_has_one()
    {
        var cash = await _api.CreateAccount("Repaying Cash");
        var loan = await _api.CreateAccount("Att Loan", group: "loan", openingCents: -1000000, loan: Loan);
        await AddAsync(host.Services, Transfer(cash, "att:repay", loan, "att:repay-loan", state: TransactionState.Uncleared, otherNeedsApproval: false));

        // Owner, 3 December 2026: the category sits on the cash leg, so the transfer counts there only.
        Assert.Equal(1, await Count(cash));
        Assert.Equal(0, await Count(loan));
    }

    [Fact]
    public async Task A_transfer_with_a_loan_whose_cash_leg_has_a_category_counts_on_neither_leg()
    {
        var cash = await _api.CreateAccount("Repaid Cash");
        var loan = await _api.CreateAccount("Att Repaid Loan", group: "loan", openingCents: -1000000, loan: Loan);
        await AddAsync(host.Services, Transfer(cash, "att:repaid", loan, "att:repaid-loan", categoryId: await _api.Spending(),
            state: TransactionState.Uncleared, otherNeedsApproval: false));

        Assert.Equal(0, await Count(cash));
        Assert.Equal(0, await Count(loan));
    }

    [Fact]
    public async Task The_balancing_row_reconcile_adds_on_a_card_does_not_count()
    {
        var card = await _api.CreateAccount("Att Card", group: "credit", openingCents: -20000);
        await _api.Ok(_api.Post($"/api/accounts/{card}/reconcile", new { bankBalanceCents = -21000, addBalancingTransaction = true }));

        Assert.Equal(2, (await _api.Transactions(card)).GetArrayLength());
        Assert.Equal(0, await Count(card));
    }

    [Fact]
    public async Task A_tracking_account_reports_zero()
    {
        var cash = await _api.CreateAccount("Investing Cash");
        var shares = await _api.CreateAccount("Att Shares", group: "tracking", trackingKind: "investment", openingCents: 100000);
        await AddAsync(host.Services, Transfer(cash, "att:invest", shares, "att:invest-shares", state: TransactionState.Uncleared));

        Assert.Equal(1, await Count(cash));
        Assert.Equal(0, await Count(shares));
    }

    [Fact]
    public async Task A_closed_account_still_reports_its_count()
    {
        var id = await _api.CreateAccount("Closing Cash");
        await _api.Ingest(id,
            new { importId = "att:in", date = "2026-11-10", amountCents = 4000, payeeName = "Att Refund" },
            new { importId = "att:out", date = "2026-11-11", amountCents = -4000, payeeName = "Att Shop" });
        await _api.Ok(_api.Post($"/api/accounts/{id}/close", null));

        Assert.Equal(2, await Count(id));
    }

    [Fact]
    public async Task The_count_falls_to_zero_after_categorising_and_approving()
    {
        var id = await _api.CreateAccount("Clearing Cash");
        var result = await _api.Ingest(id, new { importId = "att:fix", date = "2026-11-10", amountCents = -2500, payeeName = "Att Fix Shop" });
        var row = result.GetProperty("results")[0].GetProperty("transactionId").GetGuid();

        await _api.Ok(_api.Patch($"/api/transactions/{row}", new { categoryId = await _api.Spending() }));
        Assert.Equal(1, await Count(id));

        await _api.Ok(_api.Patch($"/api/transactions/{row}", new { state = "cleared" }));
        Assert.Equal(0, await Count(id));
    }

    [Fact]
    public async Task Rows_in_another_budget_are_never_counted()
    {
        var mine = await _api.CreateAccount("Isolated Cash");
        var elsewhere = _api.ForBudget(await BudgetKit.CreateBudgetAsync(_api.Client, BudgetKit.Name("Attention elsewhere")));
        var theirs = await elsewhere.CreateAccount("Isolated Cash");
        await elsewhere.Ingest(theirs, new { importId = "att:elsewhere", date = "2026-11-10", amountCents = -2500, payeeName = "Att Shop" });

        Assert.Equal(0, await Count(mine));
        Assert.Equal(1, await Count(theirs, elsewhere));
    }
}

/// <summary>The accounts list works out every account's count in a fixed number of queries, not one per account.</summary>
public class AttentionCountQueryCostTests
{
    private sealed class CommandCounter : DbCommandInterceptor
    {
        public bool Counting { get; set; }
        public int Count { get; set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (Counting) Count++;
            return ValueTask.FromResult(result);
        }
    }

    private static async Task<int> CommandsForList(TestApi api, CommandCounter counter)
    {
        counter.Count = 0;
        counter.Counting = true;
        var accounts = await api.Get("/api/accounts");
        counter.Counting = false;
        // Every account in this fresh budget holds one row waiting from the bank.
        Assert.All(accounts.EnumerateArray(), a => Assert.Equal(1, a.GetProperty("attentionCount").GetInt32()));
        return counter.Count;
    }

    [Fact]
    public async Task Listing_more_accounts_with_waiting_rows_issues_no_more_queries()
    {
        var counter = new CommandCounter();
        using var host = new TestHost();
        host.Interceptors.Add(counter);
        var api = new TestApi(host.CreateClient());

        async Task AddWaitingAccount(int n)
        {
            var id = await api.CreateAccount($"Cost Cash {n}");
            await api.Ingest(id, new { importId = $"cost:{n}", date = "2026-11-10", amountCents = -2500, payeeName = "Cost Shop" });
        }

        await AddWaitingAccount(1);
        var withOne = await CommandsForList(api, counter);
        for (var n = 2; n <= 5; n++) await AddWaitingAccount(n);
        var withFive = await CommandsForList(api, counter);

        Assert.Equal(withOne, withFive);
    }
}
