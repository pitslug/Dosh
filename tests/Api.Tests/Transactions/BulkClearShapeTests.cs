using Budgeting.Api.Transactions;

namespace Budgeting.Api.Tests.Transactions;

/// <summary>
/// Bulk <c>clear</c> asks <see cref="TransactionShape.Check"/> whether each row may be cleared, as the tick and Save do
/// (docs/SPEC.md 4.4): a row it refuses is skipped and counted with <c>skippedNoCategory</c>, never refused. All names and
/// figures are invented.
/// </summary>
public class BulkClearShapeTests(TestHost host) : IClassFixture<TestHost>
{
    private readonly TestApi _api = new(host.CreateClient());

    [Fact]
    public async Task A_stored_row_the_shape_rules_refuse_is_skipped_by_bulk_clear_and_the_rest_are_cleared()
    {
        var card = await _api.CreateAccount("Shape Clear Card", group: "credit");
        var payment = (await _api.Account(card)).GetProperty("paymentCategoryId").GetGuid();
        var fine = (await _api.CreateTransaction(new { accountId = card, date = "2026-11-05", amountCents = -100, categoryId = await _api.Spending() })).Id();
        // Card spending on a payment category, which no write path accepts: stored directly, as old data might be.
        var broken = Guid.NewGuid();
        await host.WithDbAsync(async db =>
        {
            db.Add(new Transaction { Id = broken, AccountId = card, Date = new DateOnly(2026, 11, 6), AmountCents = -200, CategoryId = payment, CreatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        });

        var result = await _api.Ok(_api.Post("/api/transactions/bulk", new { ids = new[] { fine, broken }, action = "clear" }));

        Assert.Equal(1, result.GetProperty("changed").GetInt32());
        Assert.Equal(1, result.GetProperty("skippedNoCategory").GetInt32());
        Assert.Equal("cleared", (await _api.Transaction(card, fine)).Str("state"));
        Assert.Equal("uncleared", (await _api.Transaction(card, broken)).Str("state"));
    }

    [Fact]
    public async Task A_transfer_leg_is_cleared_on_the_category_its_other_leg_carries_and_skipped_without_one()
    {
        var cash = await _api.CreateAccount("Shape Clear Cash", openingCents: 100_000);
        var loan = await _api.CreateAccount("Shape Clear Loan", group: "loan", openingCents: -500_000,
            loan: new { rateBasisPoints = 600, repaymentCents = 15_000, frequency = "monthly", nextDue = "2026-12-01" });
        var category = await _api.Spending();
        await _api.CreateTransaction(new { accountId = cash, date = "2026-11-07", amountCents = -15_000, transferAccountId = loan, categoryId = category });
        var loanLeg = (await _api.Transactions(loan)).EnumerateArray().Single(t => t.GetProperty("transferAccountId").ValueKind != System.Text.Json.JsonValueKind.Null).Id();
        // An uncategorised cash-to-loan transfer, stored directly as an uncleared import of both legs might leave it.
        Guid bareCash = Guid.NewGuid(), bareLoan = Guid.NewGuid(), pair = Guid.NewGuid();
        await host.WithDbAsync(async db =>
        {
            db.Add(new Transaction { Id = bareCash, AccountId = cash, Date = new DateOnly(2026, 11, 8), AmountCents = -1_000, TransferAccountId = loan, TransferPairId = pair, CreatedAt = DateTimeOffset.UtcNow });
            db.Add(new Transaction { Id = bareLoan, AccountId = loan, Date = new DateOnly(2026, 11, 8), AmountCents = 1_000, TransferAccountId = cash, TransferPairId = pair, CreatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        });

        var result = await _api.Ok(_api.Post("/api/transactions/bulk", new { ids = new[] { loanLeg, bareLoan }, action = "clear" }));

        Assert.Equal(1, result.GetProperty("changed").GetInt32());
        Assert.Equal(1, result.GetProperty("skippedNoCategory").GetInt32());
        Assert.Equal("cleared", (await _api.Transaction(loan, loanLeg)).Str("state"));
        Assert.Equal("uncleared", (await _api.Transaction(loan, bareLoan)).Str("state"));
    }

    [Fact]
    public async Task A_row_already_cleared_is_left_alone_and_never_counted_as_skipped_even_when_the_shape_rules_refuse_it()
    {
        // skippedNoCategory counts only rows that needed clearing (review of 3 December 2026).
        var card = await _api.CreateAccount("Shape Cleared Card", group: "credit");
        var payment = (await _api.Account(card)).GetProperty("paymentCategoryId").GetGuid();
        var broken = Guid.NewGuid();
        await host.WithDbAsync(async db =>
        {
            db.Add(new Transaction
            {
                Id = broken, AccountId = card, Date = new DateOnly(2026, 11, 6), AmountCents = -200, CategoryId = payment,
                State = TransactionState.Cleared, CreatedAt = DateTimeOffset.UtcNow,
            });
            await db.SaveChangesAsync();
        });

        var result = await _api.Ok(_api.Post("/api/transactions/bulk", new { ids = new[] { broken }, action = "clear" }));

        Assert.Equal((0, 0), (result.GetProperty("changed").GetInt32(), result.GetProperty("skippedNoCategory").GetInt32()));
        Assert.Equal("cleared", (await _api.Transaction(card, broken)).Str("state"));
    }

    /// <summary>Counts the SELECTs a request issues while switched on.</summary>
    private sealed class SelectCounter : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
    {
        public bool Counting { get; set; }
        public int Count { get; set; }

        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader>> ReaderExecutingAsync(
            System.Data.Common.DbCommand command, Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (Counting && command.CommandText.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase)) Count++;
            return ValueTask.FromResult(result);
        }
    }

    [Fact]
    public async Task Bulk_clearing_more_transfer_legs_reads_no_more_than_clearing_one()
    {
        // The other legs are read in one query, not one per leg (review of 3 December 2026).
        var counter = new SelectCounter();
        using var fresh = new TestHost();
        fresh.Interceptors.Add(counter);
        var api = new TestApi(fresh.CreateClient());
        var cash = await api.CreateAccount("Bulk Legs Cash", openingCents: 1_000_000);
        var savings = await api.CreateAccount("Bulk Legs Savings");
        var loan = await api.CreateAccount("Bulk Legs Loan", group: "loan", openingCents: -500_000,
            loan: new { rateBasisPoints = 600, repaymentCents = 15_000, frequency = "monthly", nextDue = "2026-12-01" });
        var category = await api.Spending();

        async Task<int> SelectsToClear(int transfers)
        {
            for (var i = 0; i < transfers; i++)
            {
                await api.CreateTransaction(new { accountId = cash, date = "2026-11-20", amountCents = -100 - i, transferAccountId = savings });
                await api.CreateTransaction(new { accountId = cash, date = "2026-11-21", amountCents = -200 - i, transferAccountId = loan, categoryId = category });
            }
            var ids = new List<Guid>();
            foreach (var account in new[] { savings, loan })
                ids.AddRange((await api.Transactions(account)).EnumerateArray()
                    .Where(t => t.GetProperty("transferAccountId").ValueKind != System.Text.Json.JsonValueKind.Null && t.Str("state") == "uncleared")
                    .Select(t => t.Id()));
            counter.Count = 0;
            counter.Counting = true;
            var bulk = await api.Ok(api.Post("/api/transactions/bulk", new { ids, action = "clear" }));
            counter.Counting = false;
            Assert.Equal((transfers * 2, 0), (bulk.GetProperty("changed").GetInt32(), bulk.GetProperty("skippedNoCategory").GetInt32()));
            return counter.Count;
        }

        var forOne = await SelectsToClear(1);
        var forFive = await SelectsToClear(5);

        Assert.Equal(forOne, forFive);
    }
}
