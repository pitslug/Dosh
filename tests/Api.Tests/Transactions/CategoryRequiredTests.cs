using System.Net;
using System.Text.Json;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Transactions;

/// <summary>SPEC 3: everything needs a category. Invented names and figures.</summary>
public class CategoryRequiredTests(TestHost host) : IClassFixture<TestHost>
{
    private readonly TestApi _api = new(host.CreateClient());

    private static object Loan => new { rateBasisPoints = 600, repaymentCents = 10000, frequency = "monthly", nextDue = "2026-12-01" };

    [Fact]
    public async Task A_typed_in_row_without_a_category_is_refused()
    {
        var cash = await _api.CreateAccount("Needs Category Cash");

        var detail = await TestApi.Problem(await _api.Post("/api/transactions", new { accountId = cash, date = "2026-11-05", amountCents = -100 }), HttpStatusCode.BadRequest);
        Assert.Equal("Choose a category for this transaction.", detail);
        await TestApi.Problem(await _api.Post("/api/transactions", new { accountId = cash, date = "2026-11-05", amountCents = -100, cleared = true }), HttpStatusCode.BadRequest);
        Assert.Equal(0, (await _api.Transactions(cash)).GetArrayLength());
    }

    [Fact]
    public async Task Income_a_split_and_a_transfer_between_cash_accounts_each_count_as_a_category()
    {
        var cash = await _api.CreateAccount("Counts Cash");
        var savings = await _api.CreateAccount("Counts Savings");
        var food = await _api.NewCategory("Counts food");

        await _api.CreateTransaction(new { accountId = cash, date = "2026-11-05", amountCents = 50000, isIncome = true, cleared = true });
        await _api.CreateTransaction(new { accountId = cash, date = "2026-11-06", amountCents = -300, cleared = true, splits = new[] { new { categoryId = food, amountCents = -300 } } });
        await _api.CreateTransaction(new { accountId = cash, date = "2026-11-07", amountCents = -1000, cleared = true, transferAccountId = savings });

        Assert.Equal(3, (await _api.Transactions(cash)).GetArrayLength());
    }

    [Fact]
    public async Task A_transfer_between_cash_and_a_tracking_account_needs_a_category_and_a_loan_payment_takes_the_loans_own()
    {
        var cash = await _api.CreateAccount("Loan Transfer Cash");
        var super = await _api.CreateAccount("Loan Transfer Super", group: "tracking", openingCents: 100000, trackingKind: "super");
        var loan = await _api.CreateAccount("Loan Transfer Loan", group: "loan", openingCents: -100000, loan: Loan);
        var repayment = (await _api.Account(loan)).GetProperty("paymentCategoryId").GetGuid();

        await TestApi.Problem(await _api.Post("/api/transactions", new { accountId = cash, date = "2026-11-05", amountCents = -10000, transferAccountId = super }), HttpStatusCode.BadRequest);
        // A loan payment needs none sent: it always takes the loan's payment category (owner, 4 December 2026).
        var ok = await _api.CreateTransaction(new { accountId = cash, date = "2026-11-05", amountCents = -10000, transferAccountId = loan });
        Assert.Equal(repayment, ok.GetProperty("categoryId").GetGuid());
    }

    [Fact]
    public async Task No_uncategorised_row_becomes_cleared_whether_or_not_it_waits_for_approval()
    {
        var cash = await _api.CreateAccount("Never Cleared Cash");
        var imported = (await _api.Ingest(cash, new { importId = "nc:1", date = "2026-11-05", amountCents = -700, payeeName = "Kiosk" }))
            .GetProperty("results")[0].GetProperty("transactionId").GetGuid();
        // A stored row with no category that is not waiting for approval (for example from before this rule).
        var legacy = Guid.NewGuid();
        await host.WithDbAsync(async db =>
        {
            db.Add(new Transaction { Id = legacy, AccountId = cash, Date = new DateOnly(2026, 11, 6), AmountCents = -800, CreatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        });

        foreach (var id in new[] { imported, legacy })
        {
            await TestApi.Problem(await _api.Patch($"/api/transactions/{id}", new { state = "cleared" }), HttpStatusCode.Conflict);
            await TestApi.Problem(await _api.Patch($"/api/transactions/{id}", new { cleared = true }), HttpStatusCode.Conflict);
        }
        var bulk = await _api.Ok(_api.Post("/api/transactions/bulk", new { ids = new[] { imported, legacy }, action = "clear" }));

        Assert.Equal(2, bulk.GetProperty("skippedNoCategory").GetInt32());
        Assert.Equal(0, bulk.GetProperty("changed").GetInt32());
        Assert.All((await _api.Transactions(cash)).EnumerateArray(), t => Assert.Equal("uncleared", t.Str("state")));
    }

    [Fact]
    public async Task A_cleared_rows_category_cannot_be_removed_until_it_is_uncleared()
    {
        var cash = await _api.CreateAccount("Keep Category Cash");
        var row = await _api.CreateTransaction(new { accountId = cash, date = "2026-11-05", amountCents = -100, cleared = true, categoryId = await _api.Spending() });

        await TestApi.Problem(await _api.Send(HttpMethod.Patch, $"/api/transactions/{row.Id()}", """{"categoryId":null}"""), HttpStatusCode.Conflict);
        Assert.Equal(await _api.Spending(), (await _api.Transaction(cash, row.Id())).GetProperty("categoryId").GetGuid());

        await _api.Ok(_api.Patch($"/api/transactions/{row.Id()}", new { cleared = false }));
        var cleared = await _api.Ok(_api.Send(HttpMethod.Patch, $"/api/transactions/{row.Id()}", """{"categoryId":null}"""));
        Assert.Equal(JsonValueKind.Null, cleared.GetProperty("categoryId").ValueKind);
    }

    [Fact]
    public async Task Reconcile_locks_only_categorised_rows_and_a_cards_balancing_row_may_stay_uncategorised()
    {
        var card = await _api.CreateAccount("Balancing Card", group: "credit");
        await _api.CreateTransaction(new { accountId = card, date = "2026-11-05", amountCents = -2000, cleared = true, categoryId = await _api.Spending() });
        var imported = (await _api.Ingest(card, new { importId = "bal:1", date = "2026-11-06", amountCents = -300, payeeName = "Kiosk" }))
            .GetProperty("results")[0].GetProperty("transactionId").GetGuid();

        var result = await _api.Ok(_api.Post($"/api/accounts/{card}/reconcile", new { bankBalanceCents = -2500, addBalancingTransaction = true }));

        Assert.True(result.GetProperty("reconciled").GetBoolean());
        var rows = (await _api.Transactions(card)).EnumerateArray().ToList();
        // Everything locked has a category, except the system balancing row; the uncategorised import is left uncleared.
        Assert.All(rows.Where(r => r.Str("state") == "reconciled"),
            r => Assert.True(r.GetProperty("categoryId").ValueKind != JsonValueKind.Null || r.Str("memo") == "Balancing transaction"));
        Assert.Equal("uncleared", rows.Single(r => r.Id() == imported).Str("state"));
        var balancing = rows.Single(r => r.Str("memo") == "Balancing transaction");
        Assert.Equal(-500, balancing.Cents("amountCents"));
        Assert.Equal(JsonValueKind.Null, balancing.GetProperty("categoryId").ValueKind);

        // Unlocked, the balancing row can still be edited while cleared without a category.
        await _api.Ok(_api.Patch($"/api/transactions/{balancing.Id()}", new { unlock = true }));
        var edited = await _api.Ok(_api.Patch($"/api/transactions/{balancing.Id()}", new { memo = "Bank fee adjustment" }));
        Assert.Equal("cleared", edited.Str("state"));
        await host.WithDbAsync(async db => Assert.True((await db.Set<Transaction>().SingleAsync(t => t.Id == balancing.Id())).IsBalancing));
    }

    [Fact]
    public async Task A_cash_accounts_balancing_row_is_income_and_a_starting_balance_stays_editable()
    {
        var cash = await _api.CreateAccount("Balancing Cash", openingCents: 1000);
        await _api.Ok(_api.Post($"/api/accounts/{cash}/reconcile", new { bankBalanceCents = 1200, addBalancingTransaction = true }));

        var rows = (await _api.Transactions(cash)).EnumerateArray().ToList();
        Assert.True(rows.Single(r => r.Str("memo") == "Balancing transaction").GetProperty("isIncome").GetBoolean());

        var opening = rows.Single(r => r.GetProperty("isStartingBalance").GetBoolean());
        await _api.Ok(_api.Patch($"/api/transactions/{opening.Id()}", new { unlock = true }));
        var edited = await _api.Ok(_api.Patch($"/api/transactions/{opening.Id()}", new { amountCents = 1100 }));
        Assert.Equal(1100, edited.Cents("amountCents"));
        Assert.Equal("cleared", edited.Str("state"));
    }
}
