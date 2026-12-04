using System.Data.Common;
using System.Net;
using System.Text.Json;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore.Diagnostics;
using static Budgeting.Api.Tests.Ingest.ImportKit;
using ImportKit = Budgeting.Api.Tests.Ingest.ImportKit;

namespace Budgeting.Api.Tests.Transactions;

/// <summary>
/// Every leg of a transfer says what budget effect the transfer has (<c>transferCategory</c>, SPEC 4.4), whichever leg
/// stores it, and a PATCH from either leg sets, changes and clears it on the cash leg. All data is invented.
/// </summary>
public class TransferCategoryTests(TestHost host) : IClassFixture<TestHost>
{
    private readonly TestApi _api = new(host.CreateClient());

    private static readonly object Loan = new { rateBasisPoints = 600, repaymentCents = 150000, frequency = "monthly", nextDue = "2026-12-01" };

    private sealed record Effect(Guid? CategoryId, string? CategoryName, bool IsIncome, bool Fixed);

    private static Effect? EffectOf(JsonElement row)
    {
        var e = row.GetProperty("transferCategory");
        if (e.ValueKind == JsonValueKind.Null) return null;
        var id = e.GetProperty("categoryId");
        return new Effect(id.ValueKind == JsonValueKind.Null ? null : id.GetGuid(), e.Str("categoryName"),
            e.GetProperty("isIncome").GetBoolean(), e.GetProperty("fixed").GetBoolean());
    }

    private async Task<(Guid Here, Guid There)> Legs(Guid from, Guid to, Guid fromLeg)
    {
        var cents = (await _api.Transaction(from, fromLeg)).Cents("amountCents");
        return (fromLeg, (await _api.Transactions(to)).EnumerateArray().Single(t =>
            t.GetProperty("transferAccountId") is { ValueKind: JsonValueKind.String } o && o.GetGuid() == from && t.Cents("amountCents") == -cents).Id());
    }

    private async Task<Effect?> EffectOn(Guid account, Guid id) => EffectOf(await _api.Transaction(account, id));

    private async Task<Guid> Transfer(Guid from, Guid to, long cents, Guid? categoryId = null, bool? isIncome = null) =>
        (await _api.CreateTransaction(new { accountId = from, date = "2026-11-12", amountCents = cents, transferAccountId = to, categoryId, isIncome })).Id();

    [Fact]
    public async Task A_repayment_shows_the_loans_payment_category_on_both_legs_as_fixed()
    {
        var cash = await _api.CreateAccount("Tc Repay Cash");
        var loan = await _api.CreateAccount("Tc Repay Loan", group: "loan", openingCents: -1000000, loan: Loan);
        var payment = (await _api.Account(loan)).GetProperty("paymentCategoryId").GetGuid();
        var (cashLeg, loanLeg) = await Legs(cash, loan, await Transfer(cash, loan, -5000));

        var expected = new Effect(payment, "Tc Repay Loan", false, true);
        Assert.Equal(expected, await EffectOn(cash, cashLeg));
        Assert.Equal(expected, await EffectOn(loan, loanLeg));
        // The stored fields keep their meaning: the category sits on the cash leg only.
        Assert.Equal(JsonValueKind.Null, (await _api.Transaction(loan, loanLeg)).GetProperty("categoryId").ValueKind);
    }

    [Fact]
    public async Task A_redraw_entered_from_the_loan_shows_the_loans_payment_category_on_both_legs()
    {
        var cash = await _api.CreateAccount("Tc Redraw Cash");
        var loan = await _api.CreateAccount("Tc Redraw Loan", group: "loan", openingCents: -1000000, loan: Loan);
        var payment = (await _api.Account(loan)).GetProperty("paymentCategoryId").GetGuid();
        var (loanLeg, cashLeg) = await Legs(loan, cash, await Transfer(loan, cash, -20000));

        var expected = new Effect(payment, "Tc Redraw Loan", false, true);
        Assert.Equal(expected, await EffectOn(cash, cashLeg));
        Assert.Equal(expected, await EffectOn(loan, loanLeg));
    }

    [Fact]
    public async Task An_imported_transfer_with_a_loan_or_tracking_account_and_no_category_shows_none_on_both_legs()
    {
        var cash = await _api.CreateAccount("Tc None Cash");
        var loan = await _api.CreateAccount("Tc None Loan", group: "loan", openingCents: -1000000, loan: Loan);
        var tracking = await _api.CreateAccount("Tc None Super", group: "tracking", openingCents: 500000, trackingKind: "super");
        var (toLoan, loanLeg) = await Legs(cash, loan, (await AddAsync(host.Services, ImportKit.Transfer(cash, "tc:none:loan", loan, "tc:none:loan-2", state: TransactionState.Uncleared))).TransactionId!.Value);
        var (toSuper, superLeg) = await Legs(cash, tracking, (await AddAsync(host.Services, ImportKit.Transfer(cash, "tc:none:super", tracking, "tc:none:super-2", state: TransactionState.Uncleared))).TransactionId!.Value);

        var none = new Effect(null, null, false, false);
        // A loan payment's category is fixed: what is stored (none) is shown, and a hand write gives it the payment category.
        Assert.Equal(none with { Fixed = true }, await EffectOn(cash, toLoan));
        Assert.Equal(none with { Fixed = true }, await EffectOn(loan, loanLeg));
        Assert.Equal(none, await EffectOn(cash, toSuper));
        Assert.Equal(none, await EffectOn(tracking, superLeg));
    }

    [Fact]
    public async Task A_transfer_with_a_tracking_account_entered_from_either_side_shows_its_category_on_both_legs()
    {
        var cash = await _api.CreateAccount("Tc Super Cash");
        var tracking = await _api.CreateAccount("Tc Super", group: "tracking", openingCents: 500000, trackingKind: "super");
        var extra = await _api.NewCategory("Tc Super Extra");
        var (fromCash, superLeg) = await Legs(cash, tracking, await Transfer(cash, tracking, -3000, extra));
        var (fromSuper, cashLeg) = await Legs(tracking, cash, await Transfer(tracking, cash, 4000, extra));

        var expected = new Effect(extra, "Tc Super Extra", false, false);
        foreach (var (account, id) in new[] { (cash, fromCash), (tracking, superLeg), (tracking, fromSuper), (cash, cashLeg) })
            Assert.Equal(expected, await EffectOn(account, id));
    }

    [Fact]
    public async Task A_card_payment_shows_the_cards_payment_category_as_fixed_on_both_legs_and_stores_nothing()
    {
        var cash = await _api.CreateAccount("Tc Pay Cash");
        var card = await _api.CreateAccount("Tc Pay Card", group: "credit", openingCents: -9000);
        var paymentId = (await _api.Account(card)).GetProperty("paymentCategoryId").GetGuid();
        var (cashLeg, cardLeg) = await Legs(cash, card, await Transfer(cash, card, -4000));
        var (fromCard, cashLeg2) = await Legs(card, cash, await Transfer(card, cash, 5000));

        var expected = new Effect(paymentId, "Tc Pay Card", false, true);
        foreach (var (account, id) in new[] { (cash, cashLeg), (card, cardLeg), (card, fromCard), (cash, cashLeg2) })
        {
            Assert.Equal(expected, await EffectOn(account, id));
            var row = await _api.Transaction(account, id);
            Assert.Equal(JsonValueKind.Null, row.GetProperty("categoryId").ValueKind);
            Assert.False(row.GetProperty("needsCategory").GetBoolean());
        }
    }

    [Fact]
    public async Task A_transfer_with_no_budget_effect_and_a_plain_row_show_none()
    {
        var cash = await _api.CreateAccount("Tc Plain Cash", openingCents: 100000);
        var savings = await _api.CreateAccount("Tc Plain Savings");
        var card = await _api.CreateAccount("Tc Plain Card", group: "credit");
        var card2 = await _api.CreateAccount("Tc Plain Card 2", group: "credit");
        var loan = await _api.CreateAccount("Tc Plain Loan", group: "loan", openingCents: -1000000, loan: Loan);
        var tracking = await _api.CreateAccount("Tc Plain Super", group: "tracking", openingCents: 500000, trackingKind: "super");
        var (a, b) = await Legs(cash, savings, await Transfer(cash, savings, -1000));
        var (c, d) = await Legs(card, card2, await Transfer(card, card2, -1000));
        var (e, f) = await Legs(loan, tracking, await Transfer(loan, tracking, -1000));
        var plain = (await _api.CreateTransaction(new { accountId = cash, date = "2026-11-12", amountCents = -1000, categoryId = await _api.Spending(), payeeName = "Tc Shop" })).Id();

        foreach (var (account, id) in new[] { (cash, a), (savings, b), (card, c), (card2, d), (loan, e), (tracking, f), (cash, plain) })
            Assert.Null(await EffectOn(account, id));
    }

    [Fact]
    public async Task Closed_accounts_still_show_the_transfers_category()
    {
        var cash = await _api.CreateAccount("Tc Closed Cash", openingCents: 100000);
        var card = await _api.CreateAccount("Tc Closed Card", group: "credit", openingCents: -3000);
        var loan = await _api.CreateAccount("Tc Closed Loan", group: "loan", openingCents: -6000, loan: Loan);
        var paymentId = (await _api.Account(card)).GetProperty("paymentCategoryId").GetGuid();
        var (cardPay, cardLeg) = await Legs(cash, card, await Transfer(cash, card, -3000));
        var loanPayment = (await _api.Account(loan)).GetProperty("paymentCategoryId").GetGuid();
        var (loanPay, loanLeg) = await Legs(cash, loan, await Transfer(cash, loan, -6000));
        await _api.Ok(_api.Post($"/api/accounts/{card}/close", null));
        await _api.Ok(_api.Post($"/api/accounts/{loan}/close", null));

        Assert.Equal(new Effect(paymentId, "Tc Closed Card", false, true), await EffectOn(cash, cardPay));
        Assert.Equal(new Effect(paymentId, "Tc Closed Card", false, true), await EffectOn(card, cardLeg));
        Assert.Equal(new Effect(loanPayment, "Tc Closed Loan", false, true), await EffectOn(cash, loanPay));
        Assert.Equal(new Effect(loanPayment, "Tc Closed Loan", false, true), await EffectOn(loan, loanLeg));
    }

    [Fact]
    public async Task The_tracking_leg_shows_the_category_of_a_reconciled_cash_leg_and_can_change_it_but_not_the_amount()
    {
        var cash = await _api.CreateAccount("Tc Locked Cash", openingCents: 100000);
        var loan = await _api.CreateAccount("Tc Locked Super", group: "tracking", openingCents: 500000, trackingKind: "super");
        var food = await _api.NewCategory("Tc Locked Food");
        var fuel = await _api.NewCategory("Tc Locked Fuel");
        var (cashLeg, loanLeg) = await Legs(cash, loan, await Transfer(cash, loan, -5000, food));
        await _api.Ok(_api.Patch($"/api/transactions/{cashLeg}", new { cleared = true }));
        await _api.Ok(_api.Post($"/api/accounts/{cash}/reconcile", new { bankBalanceCents = 95000, addBalancingTransaction = false }));

        Assert.Equal(new Effect(food, "Tc Locked Food", false, false), await EffectOn(loan, loanLeg));
        // A category changes no balance, so it changes on the reconciled cash leg without an unlock (owner, 2 December 2026).
        await _api.Ok(_api.Patch($"/api/transactions/{loanLeg}", new { categoryId = fuel }));
        var stored = await _api.Transaction(cash, cashLeg);
        Assert.Equal((fuel, "reconciled"), (stored.GetProperty("categoryId").GetGuid(), stored.Str("state")));
        var refused = await _api.Patch($"/api/transactions/{loanLeg}", new { categoryId = food, amountCents = 6000 });
        Assert.Equal(TransactionRules.OtherLegReconciled, await TestApi.Problem(refused, HttpStatusCode.Conflict));
        Assert.Equal(fuel, (await _api.Transaction(cash, cashLeg)).GetProperty("categoryId").GetGuid());
    }

    /// <summary>A transfer between cash and an account of this group with no category, as an import brings it, and both its legs.</summary>
    private async Task<(Guid Cash, Guid CashLeg, Guid Other, Guid OtherLeg)> Uncategorised(string name, string group)
    {
        var cash = await _api.CreateAccount($"{name} Cash");
        var other = group == "loan"
            ? await _api.CreateAccount($"{name} Loan", group: "loan", openingCents: -1000000, loan: Loan)
            : await _api.CreateAccount($"{name} Super", group: "tracking", openingCents: 500000, trackingKind: "super");
        var id = (await AddAsync(host.Services, ImportKit.Transfer(cash, $"{name}:a", other, $"{name}:b", state: TransactionState.Uncleared))).TransactionId!.Value;
        var (cashLeg, otherLeg) = await Legs(cash, other, id);
        return (cash, cashLeg, other, otherLeg);
    }

    private async Task<(Guid? Category, bool Income)> StoredOn(Guid account, Guid id)
    {
        var row = await _api.Transaction(account, id);
        var c = row.GetProperty("categoryId");
        return (c.ValueKind == JsonValueKind.Null ? null : c.GetGuid(), row.GetProperty("isIncome").GetBoolean());
    }

    // A loan payment's category is fixed (LoanPaymentCategoryTests); a tracking transfer's is chosen and changed freely.
    [Theory]
    [InlineData("tracking", true)]
    [InlineData("tracking", false)]
    public async Task A_patch_from_either_leg_sets_changes_and_clears_the_category_on_the_cash_leg(string group, bool fromCashLeg)
    {
        var (cash, cashLeg, other, otherLeg) = await Uncategorised($"Tc Edit {group} {fromCashLeg}", group);
        var edited = fromCashLeg ? cashLeg : otherLeg;
        var food = await _api.NewCategory($"Tc Edit Food {group} {fromCashLeg}");
        var fuel = await _api.NewCategory($"Tc Edit Fuel {group} {fromCashLeg}");

        async Task Expect(Guid? category, bool income)
        {
            Assert.Equal((category, income), await StoredOn(cash, cashLeg));
            Assert.Equal(((Guid?)null, false), await StoredOn(other, otherLeg));
            var effect = new Effect(category, null, income, false);
            Assert.Equal(effect, (await EffectOn(cash, cashLeg))! with { CategoryName = null });
            Assert.Equal(effect, (await EffectOn(other, otherLeg))! with { CategoryName = null });
        }

        await _api.Ok(_api.Patch($"/api/transactions/{edited}", new { categoryId = food }));
        await Expect(food, false);
        await _api.Ok(_api.Patch($"/api/transactions/{edited}", new { categoryId = fuel }));
        await Expect(fuel, false);
        await _api.Ok(_api.Patch($"/api/transactions/{edited}", new { isIncome = true }));
        await Expect(null, true);
        await _api.Ok(_api.Patch($"/api/transactions/{edited}", new { categoryId = food }));
        await Expect(food, false);
        await _api.Ok(_api.Patch($"/api/transactions/{edited}", new { categoryId = (Guid?)null }));
        await Expect(null, false);
    }
}

/// <summary>Reading a register with more payments and repayments in it costs no more queries than with one of each.</summary>
public class TransferCategoryQueryCostTests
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

    [Fact]
    public async Task Reading_a_register_with_several_payments_issues_no_more_queries_than_with_one()
    {
        var counter = new CommandCounter();
        using var host = new TestHost();
        host.Interceptors.Add(counter);
        var api = new TestApi(host.CreateClient());
        var loan = new { rateBasisPoints = 600, repaymentCents = 150000, frequency = "monthly", nextDue = "2026-12-01" };

        async Task<int> CommandsFor(Guid accountId)
        {
            counter.Count = 0;
            counter.Counting = true;
            var rows = await api.Transactions(accountId);
            counter.Counting = false;
            Assert.All(rows.EnumerateArray().Where(r => r.GetProperty("transferAccountId").ValueKind != JsonValueKind.Null),
                r => Assert.NotEqual(JsonValueKind.Null, r.GetProperty("transferCategory").ValueKind));
            return counter.Count;
        }

        var one = await api.CreateAccount("Cost One Cash");
        var five = await api.CreateAccount("Cost Five Cash");
        for (var n = 1; n <= 5; n++)
        {
            var target = await api.CreateAccount($"Cost Loan {n}", group: "loan", openingCents: -100000, loan: loan);
            var card = await api.CreateAccount($"Cost Card {n}", group: "credit", openingCents: -100000);
            foreach (var (from, count) in new[] { (one, 1), (five, 5) })
            {
                if (n > count) continue;
                await api.CreateTransaction(new { accountId = from, date = "2026-11-12", amountCents = -1000, transferAccountId = target });
                await api.CreateTransaction(new { accountId = from, date = "2026-11-12", amountCents = -1000, transferAccountId = card });
            }
        }

        var forOne = await CommandsFor(one);
        Assert.True(forOne > 0, "the counter saw no query, so the comparison proves nothing");
        Assert.Equal(forOne, await CommandsFor(five));
    }
}
