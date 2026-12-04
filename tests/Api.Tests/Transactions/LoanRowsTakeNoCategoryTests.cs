using System.Data.Common;
using System.Net;
using System.Text.Json;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore.Diagnostics;
using static Budgeting.Api.Tests.Ingest.ImportKit;

namespace Budgeting.Api.Tests.Transactions;

/// <summary>
/// A row on a loan account changes no budget figure (SPEC 2.4: "Loan, Tracking | anything | none"), so it never needs a
/// category, as a row on a tracking account never does (owner, 1 December 2026). A transfer between cash and a loan
/// still needs one on its cash leg, income on a loan is still refused, and a card is untouched. Invented figures.
/// </summary>
public class LoanRowsTakeNoCategoryTests(TestHost host) : IClassFixture<TestHost>
{
    private readonly TestApi _api = new(host.CreateClient());

    private static object Terms => new { rateBasisPoints = 600, repaymentCents = 150000, frequency = "monthly", nextDue = "2026-12-01" };

    private Task<Guid> NewLoan(string name) => _api.CreateAccount(name, group: "loan", openingCents: -40000000, loan: Terms);

    private async Task<int> AttentionCount(Guid accountId) => (await _api.Account(accountId)).GetProperty("attentionCount").GetInt32();

    [Fact]
    public async Task A_plain_row_typed_in_on_a_loan_with_no_category_is_saved_and_needs_no_category()
    {
        var loan = await NewLoan("No Cat Home Loan");

        var gift = await _api.CreateTransaction(new { accountId = loan, date = "2026-11-20", amountCents = 2500000, payeeName = "Family gift", cleared = true });
        var interest = await _api.CreateTransaction(new { accountId = loan, date = "2026-11-30", amountCents = -180000, payeeName = "Interest added" });

        foreach (var row in new[] { gift, interest })
        {
            var stored = await _api.Transaction(loan, row.Id());
            Assert.Equal(JsonValueKind.Null, stored.GetProperty("categoryId").ValueKind);
            Assert.False(stored.GetProperty("needsCategory").GetBoolean());
            Assert.False(stored.GetProperty("needsAttention").GetBoolean());
        }
        Assert.Equal("cleared", (await _api.Transaction(loan, gift.Id())).Str("state"));
        Assert.Equal(0, await AttentionCount(loan));
    }

    [Fact]
    public async Task An_imported_uncleared_loan_row_with_no_category_can_be_cleared_one_by_one_or_in_bulk()
    {
        var loan = await NewLoan("Approve Home Loan");
        var ids = (await _api.Ingest(loan,
                new { importId = "loan-nocat:1", date = "2026-11-28", amountCents = -175000, payeeName = "Interest" },
                new { importId = "loan-nocat:2", date = "2026-11-29", amountCents = -1500, payeeName = "Fee" }))
            .GetProperty("results").EnumerateArray().Select(r => r.GetProperty("transactionId").GetGuid()).ToList();

        await _api.Ok(_api.Patch($"/api/transactions/{ids[0]}", new { state = "cleared" }));
        var bulk = await _api.Ok(_api.Post("/api/transactions/bulk", new { ids = new[] { ids[1] }, action = "clear" }));

        Assert.Equal(0, bulk.GetProperty("skippedNoCategory").GetInt32());
        Assert.Equal(1, bulk.GetProperty("changed").GetInt32());
        foreach (var id in ids)
        {
            var row = await _api.Transaction(loan, id);
            Assert.Equal("cleared", row.Str("state"));
            Assert.False(row.GetProperty("needsApproval").GetBoolean());
        }
        Assert.Equal(0, await AttentionCount(loan));
    }

    [Fact]
    public async Task A_loans_attention_count_leaves_out_uncategorised_rows_but_counts_rows_waiting_for_approval()
    {
        var loan = await NewLoan("Count Home Loan");
        await AddAsync(host.Services, Plain(loan, "loan-count:approved", needsApproval: false));
        await AddAsync(host.Services, Plain(loan, "loan-count:approved-2", needsApproval: false, state: TransactionState.Cleared));
        var waiting = (await AddAsync(host.Services, Plain(loan, "loan-count:waiting", needsApproval: true))).TransactionId!.Value;

        Assert.Equal(1, await AttentionCount(loan));
        var row = await _api.Transaction(loan, waiting);
        Assert.False(row.GetProperty("needsCategory").GetBoolean());
        Assert.True(row.GetProperty("needsAttention").GetBoolean());
    }

    [Fact]
    public async Task A_transfer_between_cash_and_a_loan_sent_with_no_category_takes_the_payment_category_and_a_stored_one_without_still_needs_one()
    {
        var cash = await _api.CreateAccount("Loan Rule Cash", openingCents: 500000);
        var loan = await NewLoan("Loan Rule Loan");
        var payment = (await _api.Account(loan)).GetProperty("paymentCategoryId").GetGuid();

        // By hand it is never without one: it takes the loan's payment category from either side (owner, 4 December 2026).
        foreach (var (from, to, amount) in new[] { (cash, loan, -100000L), (loan, cash, 100000L) })
        {
            var row = await _api.CreateTransaction(new { accountId = from, date = "2026-11-15", amountCents = amount, transferAccountId = to });
            Assert.Equal(payment, row.GetProperty("transferCategory").GetProperty("categoryId").GetGuid());
            Assert.False(row.GetProperty("needsCategory").GetBoolean());
        }

        // An imported one stored with none still asks for one.
        var cash2 = await _api.CreateAccount("Loan Rule Cash 2", openingCents: 500000);
        await AddAsync(host.Services, Transfer(cash2, "loan-rule:repay", loan, "loan-rule:repay-loan", state: TransactionState.Uncleared, otherNeedsApproval: false));
        var cashLeg = (await _api.Transactions(cash2)).EnumerateArray().Single(t => t.GetProperty("transferAccountId").ValueKind != JsonValueKind.Null);
        Assert.True(cashLeg.GetProperty("needsCategory").GetBoolean());
        Assert.Equal(1, await AttentionCount(cash2));
    }

    [Fact]
    public async Task Income_on_a_loan_is_still_refused()
    {
        var loan = await NewLoan("Income Home Loan");

        var detail = await TestApi.Problem(
            await _api.Post("/api/transactions", new { accountId = loan, date = "2026-11-20", amountCents = 2500000, isIncome = true, payeeName = "Gift" }), HttpStatusCode.BadRequest);

        Assert.Equal("Only a cash account receives income.", detail);
    }

    [Fact]
    public async Task A_card_row_with_no_category_still_needs_one()
    {
        var card = await _api.CreateAccount("Still Needs Card", group: "credit", openingCents: -20000);

        var detail = await TestApi.Problem(
            await _api.Post("/api/transactions", new { accountId = card, date = "2026-11-20", amountCents = -4500, payeeName = "Cafe" }), HttpStatusCode.BadRequest);
        Assert.Equal(TransactionRules.ChooseCategory, detail);

        var stored = (await AddAsync(host.Services, Plain(card, "card-nocat:1", needsApproval: false))).TransactionId!.Value;
        Assert.True((await _api.Transaction(card, stored)).GetProperty("needsCategory").GetBoolean());
        Assert.Equal(1, await AttentionCount(card));
    }

    [Fact]
    public async Task A_category_already_on_a_loan_row_is_kept_and_can_be_changed_or_removed_even_when_cleared()
    {
        var loan = await NewLoan("Keeps Cat Home Loan");
        var first = await _api.NewCategory("Loan row cat one");
        var second = await _api.NewCategory("Loan row cat two");
        var row = await _api.CreateTransaction(new { accountId = loan, date = "2026-11-20", amountCents = -9000, payeeName = "Bank fee", categoryId = first, cleared = true });
        Assert.Equal(first, row.GetProperty("categoryId").GetGuid());

        var changed = await _api.Ok(_api.Patch($"/api/transactions/{row.Id()}", new { categoryId = second }));
        Assert.Equal(second, changed.GetProperty("categoryId").GetGuid());
        var removed = await _api.Ok(_api.Patch($"/api/transactions/{row.Id()}", new { categoryId = (Guid?)null }));

        Assert.Equal(JsonValueKind.Null, removed.GetProperty("categoryId").ValueKind);
        Assert.Equal("cleared", removed.Str("state"));
        Assert.False(removed.GetProperty("needsCategory").GetBoolean());
    }
    /// <summary>Counts the SELECTs a request issues while switched on.</summary>
    private sealed class SelectCounter : DbCommandInterceptor
    {
        public bool Counting { get; set; }
        public int Count { get; set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (Counting && command.CommandText.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase)) Count++;
            return ValueTask.FromResult(result);
        }
    }

    [Fact]
    public async Task Bulk_clearing_more_uncategorised_loan_rows_reads_no_more_than_clearing_one()
    {
        var counter = new SelectCounter();
        using var fresh = new TestHost();
        fresh.Interceptors.Add(counter);
        var api = new TestApi(fresh.CreateClient());
        var loan = await api.CreateAccount("Bulk Read Loan", group: "loan", openingCents: -40000000, loan: Terms);

        async Task<int> SelectsToClear(int rows)
        {
            var ids = new List<Guid>();
            for (var i = 0; i < rows; i++)
                ids.Add((await api.CreateTransaction(new { accountId = loan, date = "2026-11-20", amountCents = -100 - i, payeeName = "Interest" })).Id());
            counter.Count = 0;
            counter.Counting = true;
            var bulk = await api.Ok(api.Post("/api/transactions/bulk", new { ids, action = "clear" }));
            counter.Counting = false;
            Assert.Equal((rows, 0), (bulk.GetProperty("changed").GetInt32(), bulk.GetProperty("skippedNoCategory").GetInt32()));
            return counter.Count;
        }

        var forOne = await SelectsToClear(1);
        var forFive = await SelectsToClear(5);

        Assert.Equal(forOne, forFive);
    }
}
