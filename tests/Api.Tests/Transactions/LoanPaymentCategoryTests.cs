using System.Net;
using System.Text.Json;
using Budgeting.Api.Tests.Undo;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;
using static Budgeting.Api.Tests.Ingest.ImportKit;
using ImportKit = Budgeting.Api.Tests.Ingest.ImportKit;

namespace Budgeting.Api.Tests.Transactions;

/// <summary>
/// A loan payment (a transfer between cash and a loan) always uses the loan's payment category, a payment into the loan and
/// a redraw out of it alike (owner, 4 December 2026; docs/SPEC.md 4.4). Hand writes set it on the cash leg and refuse any
/// other category or income; stored rows keep what they have until a hand write; imports keep the source's. All data is
/// invented.
/// </summary>
public class LoanPaymentCategoryTests(TestHost host) : IClassFixture<TestHost>
{
    private const string Refusal = "A payment to or from a loan always uses the loan's payment category, so it takes no other category or income.";
    private static readonly object Loan = new { rateBasisPoints = 600, repaymentCents = 150000, frequency = "monthly", nextDue = "2026-12-01" };

    private readonly TestApi _api = new(host.CreateClient());

    private async Task<(Guid Cash, Guid Loan, Guid Payment)> Accounts(string name)
    {
        var cash = await _api.CreateAccount($"{name} Cash", openingCents: 500000);
        var loan = await _api.CreateAccount($"{name} Loan", group: "loan", openingCents: -1000000, loan: Loan);
        var payment = (await _api.Account(loan)).GetProperty("paymentCategoryId").GetGuid();
        return (cash, loan, payment);
    }

    private Task<HttpResponseMessage> Create(object body) => _api.Post("/api/transactions", body);

    private Task<HttpResponseMessage> Patch(Guid row, object body) => _api.Patch($"/api/transactions/{row}", body);

    private async Task<Transaction> Stored(Guid id)
    {
        Transaction? row = null;
        await host.WithDbAsync(async db => row = await db.Set<Transaction>().AsNoTracking().SingleAsync(t => t.Id == id));
        return row!;
    }

    /// <summary>The stored leg of the transfer on <paramref name="account"/> whose pair includes <paramref name="leg"/>.</summary>
    private async Task<Transaction> LegOn(Guid account, Guid leg)
    {
        var pairId = (await Stored(leg)).TransferPairId!.Value;
        Transaction? row = null;
        await host.WithDbAsync(async db => row = await db.Set<Transaction>().AsNoTracking().SingleAsync(t => t.TransferPairId == pairId && t.AccountId == account));
        return row!;
    }

    private static void AssertFixed(JsonElement row, Guid payment)
    {
        var effect = row.GetProperty("transferCategory");
        Assert.Equal(payment, effect.GetProperty("categoryId").GetGuid());
        Assert.False(effect.GetProperty("isIncome").GetBoolean());
        Assert.True(effect.GetProperty("fixed").GetBoolean());
    }

    private static async Task AssertRefused(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{(int)response.StatusCode}: {text}");
        var body = JsonDocument.Parse(text).RootElement;
        Assert.Equal(Refusal, body.Str("detail"));
        Assert.Equal("loan_payment_category", body.Str("code"));
    }

    [Fact]
    public async Task A_payment_into_a_loan_sent_with_no_category_takes_the_loans_payment_category_on_its_cash_leg()
    {
        var (cash, loan, payment) = await Accounts("Lp Into");
        var id = (await _api.CreateTransaction(new { accountId = cash, date = "2026-11-12", amountCents = -150000, transferAccountId = loan })).Id();

        var cashLeg = await LegOn(cash, id);
        Assert.Equal(payment, cashLeg.CategoryId);
        Assert.False(cashLeg.IsIncome);
        Assert.Null((await LegOn(loan, id)).CategoryId);
        AssertFixed(await _api.Transaction(cash, id), payment);
        AssertFixed(await _api.Transaction(loan, (await LegOn(loan, id)).Id), payment);
    }

    [Fact]
    public async Task A_redraw_entered_from_either_side_takes_the_loans_payment_category_not_unallocated()
    {
        var (cash, loan, payment) = await Accounts("Lp Redraw");
        var fromLoan = (await _api.CreateTransaction(new { accountId = loan, date = "2026-11-12", amountCents = -20000, transferAccountId = cash })).Id();
        var fromCash = (await _api.CreateTransaction(new { accountId = cash, date = "2026-11-13", amountCents = 30000, transferAccountId = loan })).Id();

        foreach (var leg in new[] { await LegOn(cash, fromLoan), await LegOn(cash, fromCash) })
        {
            Assert.Equal(payment, leg.CategoryId);
            Assert.False(leg.IsIncome);
        }
        AssertFixed(await _api.Transaction(loan, fromLoan), payment);
    }

    [Fact]
    public async Task Sending_the_payment_category_itself_or_income_false_is_accepted()
    {
        var (cash, loan, payment) = await Accounts("Lp Same");
        var id = (await _api.CreateTransaction(new { accountId = loan, date = "2026-11-12", amountCents = 5000, transferAccountId = cash, categoryId = payment, isIncome = false })).Id();

        Assert.Equal(payment, (await LegOn(cash, id)).CategoryId);
        await _api.Ok(Patch(id, new { categoryId = payment }));
        await _api.Ok(Patch(id, new { isIncome = false }));
        Assert.Equal(payment, (await LegOn(cash, id)).CategoryId);
    }

    [Fact]
    public async Task A_new_loan_payment_with_another_category_or_income_is_refused()
    {
        var (cash, loan, _) = await Accounts("Lp New Refused");
        var food = await _api.NewCategory("Lp New Refused Food");

        await AssertRefused(await Create(new { accountId = cash, date = "2026-11-12", amountCents = -5000, transferAccountId = loan, categoryId = food }));
        await AssertRefused(await Create(new { accountId = loan, date = "2026-11-12", amountCents = -5000, transferAccountId = cash, isIncome = true }));
        Assert.Empty((await _api.Transactions(loan)).EnumerateArray().Where(t => t.GetProperty("transferAccountId").ValueKind == JsonValueKind.String));
    }

    [Fact]
    public async Task An_edit_from_either_leg_to_another_category_income_or_none_is_refused_and_changes_nothing()
    {
        var (cash, loan, payment) = await Accounts("Lp Edit Refused");
        var food = await _api.NewCategory("Lp Edit Refused Food");
        var id = (await _api.CreateTransaction(new { accountId = cash, date = "2026-11-12", amountCents = -5000, transferAccountId = loan })).Id();
        var loanLeg = (await LegOn(loan, id)).Id;

        foreach (var leg in new[] { id, loanLeg })
        {
            await AssertRefused(await Patch(leg, new { categoryId = food }));
            await AssertRefused(await Patch(leg, new { categoryId = (Guid?)null }));
            await AssertRefused(await Patch(leg, new { isIncome = true }));
            await AssertRefused(await Patch(leg, new { memo = "moved", categoryId = food }));
        }
        var stored = await LegOn(cash, id);
        Assert.Equal(payment, stored.CategoryId);
        Assert.Equal("", stored.Memo);
    }

    [Fact]
    public async Task A_plain_row_made_a_loan_payment_takes_the_payment_category()
    {
        var (cash, loan, payment) = await Accounts("Lp Becomes");
        var food = await _api.NewCategory("Lp Becomes Food");
        var id = (await _api.CreateTransaction(new { accountId = cash, date = "2026-11-12", amountCents = -5000, payeeName = "Lp Shop", categoryId = food })).Id();

        await _api.Ok(Patch(id, new { transferAccountId = loan }));

        Assert.Equal(payment, (await Stored(id)).CategoryId);
        AssertFixed(await _api.Transaction(cash, id), payment);
    }

    [Fact]
    public async Task A_stored_loan_payment_keeps_its_category_until_a_hand_write_gives_it_the_payment_category()
    {
        var (cash, loan, payment) = await Accounts("Lp Stored");
        var food = await _api.NewCategory("Lp Stored Food");
        var imported = (await AddAsync(host.Services, ImportKit.Transfer(cash, "lp:stored:1", loan, "lp:stored:2", amountCents: -7000, categoryId: food))).TransactionId!.Value;
        var redraw = (await AddAsync(host.Services, ImportKit.Transfer(cash, "lp:stored:3", loan, "lp:stored:4", amountCents: 9000) with { IsIncome = true })).TransactionId!.Value;

        // As stored: the source's category and the income, shown as fixed.
        Assert.Equal(food, (await Stored(imported)).CategoryId);
        var view = (await _api.Transaction(cash, redraw)).GetProperty("transferCategory");
        Assert.True(view.GetProperty("isIncome").GetBoolean());
        Assert.True(view.GetProperty("fixed").GetBoolean());

        // Any hand write to the transfer, from either leg, gives it the payment category.
        await _api.Ok(Patch(imported, new { memo = "edited" }));
        await _api.Ok(Patch((await LegOn(loan, redraw)).Id, new { memo = "edited" }));

        foreach (var id in new[] { imported, redraw })
        {
            var leg = await Stored(id);
            Assert.Equal(payment, leg.CategoryId);
            Assert.False(leg.IsIncome);
        }
    }

    [Fact]
    public async Task Ticking_an_uncategorised_imported_loan_payment_gives_it_the_payment_category_and_clears_it()
    {
        var (cash, loan, payment) = await Accounts("Lp Tick");
        var id = (await AddAsync(host.Services, ImportKit.Transfer(cash, "lp:tick:1", loan, "lp:tick:2", state: TransactionState.Uncleared))).TransactionId!.Value;
        var loanLeg = (await LegOn(loan, id)).Id;
        Assert.True((await _api.Transaction(loan, loanLeg)).GetProperty("needsCategory").GetBoolean());

        await _api.Ok(Patch(loanLeg, new { state = "cleared" }));

        Assert.Equal(payment, (await Stored(id)).CategoryId);
        Assert.Equal(TransactionState.Cleared, (await Stored(loanLeg)).State);
    }

    [Fact]
    public async Task Bulk_clear_gives_an_uncategorised_loan_payment_the_payment_category_from_either_leg()
    {
        var (cash, loan, payment) = await Accounts("Lp Bulk");
        var first = (await AddAsync(host.Services, ImportKit.Transfer(cash, "lp:bulk:1", loan, "lp:bulk:2", state: TransactionState.Uncleared))).TransactionId!.Value;
        var second = (await AddAsync(host.Services, ImportKit.Transfer(cash, "lp:bulk:3", loan, "lp:bulk:4", amountCents: 4000, state: TransactionState.Uncleared) with { IsIncome = true }))
            .TransactionId!.Value;
        var secondLoanLeg = (await LegOn(loan, second)).Id;

        var result = await _api.Ok(_api.Post("/api/transactions/bulk", new { ids = new[] { first, secondLoanLeg }, action = "clear" }));

        Assert.Equal(2, result.GetProperty("changed").GetInt32());
        Assert.Equal(0, result.GetProperty("skippedNoCategory").GetInt32());
        foreach (var id in new[] { first, second })
        {
            var leg = await Stored(id);
            Assert.Equal(payment, leg.CategoryId);
            Assert.False(leg.IsIncome);
        }
    }

    [Fact]
    public async Task Bulk_unclear_gives_a_stored_loan_payment_the_payment_category()
    {
        var (cash, loan, payment) = await Accounts("Lp Unclear");
        var food = await _api.NewCategory("Lp Unclear Food");
        var id = (await AddAsync(host.Services, ImportKit.Transfer(cash, "lp:unclear:1", loan, "lp:unclear:2", categoryId: food))).TransactionId!.Value;

        await _api.Ok(_api.Post("/api/transactions/bulk", new { ids = new[] { id }, action = "unclear" }));

        Assert.Equal(payment, (await Stored(id)).CategoryId);
    }

    [Fact]
    public async Task A_reconciled_loan_payment_may_take_only_the_payment_category()
    {
        var (cash, loan, payment) = await Accounts("Lp Reconciled");
        var food = await _api.NewCategory("Lp Reconciled Food");
        var id = (await AddAsync(host.Services, ImportKit.Transfer(cash, "lp:rec:1", loan, "lp:rec:2", amountCents: 6000) with { IsIncome = true })).TransactionId!.Value;
        var cleared = (await _api.Account(cash)).Cents("clearedBalanceCents");
        await _api.Ok(_api.Post($"/api/accounts/{cash}/reconcile", new { bankBalanceCents = cleared, addBalancingTransaction = false }));
        Assert.Equal(TransactionState.Reconciled, (await Stored(id)).State);

        await AssertRefused(await Patch(id, new { categoryId = food }));
        Assert.True((await Stored(id)).IsIncome);

        await _api.Ok(Patch(id, new { categoryId = payment }));
        var stored = await Stored(id);
        Assert.Equal(payment, stored.CategoryId);
        Assert.False(stored.IsIncome);
        Assert.Equal(TransactionState.Reconciled, stored.State);
    }

    [Fact]
    public async Task An_import_keeps_the_sources_category_on_a_loan_payment()
    {
        var (cash, loan, _) = await Accounts("Lp Import");
        var food = await _api.NewCategory("Lp Import Food");
        var id = (await AddAsync(host.Services, ImportKit.Transfer(cash, "lp:imp:1", loan, "lp:imp:2", categoryId: food))).TransactionId!.Value;

        Assert.Equal(food, (await Stored(id)).CategoryId);
    }

    [Fact]
    public async Task A_transfer_with_a_tracking_account_still_takes_the_category_chosen()
    {
        var cash = await _api.CreateAccount("Lp Super Cash", openingCents: 100000);
        var super = await _api.CreateAccount("Lp Super", group: "tracking", openingCents: 500000, trackingKind: "super");
        var extra = await _api.NewCategory("Lp Super Extra");
        var other = await _api.NewCategory("Lp Super Other");
        var id = (await _api.CreateTransaction(new { accountId = cash, date = "2026-11-12", amountCents = -3000, transferAccountId = super, categoryId = extra })).Id();

        await _api.Ok(Patch(id, new { categoryId = other }));

        Assert.Equal(other, (await Stored(id)).CategoryId);
        Assert.False((await _api.Transaction(cash, id)).GetProperty("transferCategory").GetProperty("fixed").GetBoolean());
    }
}

/// <summary>Undo puts back a stored loan payment's category exactly as it was before the hand write that fixed it.</summary>
public class LoanPaymentCategoryUndoTests : IDisposable
{
    private readonly UndoApp _app = new();

    public void Dispose() => _app.Dispose();

    [Fact]
    public async Task Undoing_the_edit_that_gave_a_stored_redraw_the_payment_category_puts_its_income_back()
    {
        var api = _app.Api;
        var cash = await api.CreateAccount("Lu Cash", openingCents: 100000);
        var loan = await api.CreateAccount("Lu Loan", group: "loan", openingCents: -1000000,
            loan: new { rateBasisPoints = 600, repaymentCents = 150000, frequency = "monthly", nextDue = "2026-12-01" });
        var payment = (await api.Account(loan)).GetProperty("paymentCategoryId").GetGuid();
        var id = (await AddAsync(_app.Services, ImportKit.Transfer(cash, "lu:1", loan, "lu:2", amountCents: 5000) with { IsIncome = true })).TransactionId!.Value;

        var step = UndoApp.StepOf(await api.Ok(api.Patch($"/api/transactions/{id}", new { memo = "edited" })));
        Transaction? row = null;
        await _app.WithDbAsync(async db => row = await db.Set<Transaction>().AsNoTracking().SingleAsync(t => t.Id == id));
        Assert.Equal(payment, row!.CategoryId);

        await _app.Undo(step);

        await _app.WithDbAsync(async db => row = await db.Set<Transaction>().AsNoTracking().SingleAsync(t => t.Id == id));
        Assert.Null(row!.CategoryId);
        Assert.True(row.IsIncome);
        Assert.Equal("", row.Memo);
    }
}
