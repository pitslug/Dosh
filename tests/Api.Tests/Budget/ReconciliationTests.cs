using Budgeting.Api.Accounts;
using Budgeting.Api.Transactions;
using Budgeting.Engine;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Budget;

/// <summary>
/// The budget response must account for every cent held: positive available in every category (payment
/// categories and the Uncategorised bucket included) + Unallocated + future draw - the month's cash overspending
/// = the cash accounts' balance at the end of the month.
/// </summary>
public class ReconciliationTests
{
    private static async Task AssertReconciles(FixedDateApp app, string month)
    {
        var view = await app.Month(month);
        var positive = view.Leaves().Sum(c => Math.Max(0, c.GetProperty("figures").Cents("availableCents")))
            + Math.Max(0, view.Cents("uncategorisedCents"));
        var budgeted = positive + view.Cents("unallocatedCents") + view.Cents("futureDrawCents") - view.Cents("cashOverspentCents");

        var monthEnd = YearMonth.Parse(month).Last;
        long cash = 0;
        await app.WithDbAsync(async db =>
        {
            var cashAccounts = await db.Set<Account>().Where(a => a.Group == AccountGroup.Cash).Select(a => a.Id).ToListAsync();
            cash = (await db.Set<Transaction>().Where(t => t.SplitParentId == null && cashAccounts.Contains(t.AccountId)).ToListAsync())
                .Where(t => t.Date <= monthEnd).Sum(t => t.AmountCents);
        });
        Assert.True(cash == budgeted, $"{month}: budget accounts for {budgeted} but the cash accounts hold {cash}.");
    }

    [Fact]
    public async Task Totals_reconcile_with_cash_across_card_spending_overspending_splits_transfers_and_allocating_ahead()
    {
        using var app = new FixedDateApp("2026-11-30");
        var api = app.Api;
        var everyday = await api.CreateAccount("Everyday", openingCents: 300000, asAt: "2026-10-01");
        var savings = await api.CreateAccount("Savings", openingCents: 50000, asAt: "2026-10-01");
        var card = await api.CreateAccount("Rewards card", group: "credit", openingCents: -12000, asAt: "2026-10-01");
        var groceries = await app.Category("Groceries");
        var fun = await app.Category("Fun");
        var rent = await app.Category("Rent");
        await app.SetNeed(groceries, "weekly", 20000);
        await app.MonthlyBill("Rent", rent, 150000, 1, "2026-10-01", everyday);

        await app.Allocate("2026-10", groceries, 80000);
        await app.Allocate("2026-10", fun, 1000);
        await app.Allocate("2026-10", rent, 150000);
        await app.Allocate("2026-11", rent, 150000);
        await app.Allocate("2026-11", groceries, 40000);
        await app.Allocate("2026-12", groceries, 60000);
        await app.Allocate("2027-01", rent, 150000);

        await api.CreateTransaction(new { accountId = everyday, date = "2026-10-01", amountCents = -150000, payeeName = "Landlord", categoryId = rent });
        await api.CreateTransaction(new { accountId = everyday, date = "2026-10-05", amountCents = -3000, payeeName = "Cinema", categoryId = fun });
        await api.CreateTransaction(new { accountId = card, date = "2026-10-08", amountCents = -30000, payeeName = "Grocer", categoryId = groceries });
        await api.CreateTransaction(new { accountId = card, date = "2026-10-09", amountCents = -2500, payeeName = "Arcade", categoryId = fun });
        await api.CreateTransaction(new { accountId = everyday, date = "2026-10-20", amountCents = -20000, transferAccountId = card });
        await api.CreateTransaction(new { accountId = everyday, date = "2026-10-25", amountCents = -40000, transferAccountId = savings });
        await api.CreateTransaction(new { accountId = everyday, date = "2026-11-02", amountCents = 200000, payeeName = "Employer", isIncome = true });
        await api.CreateTransaction(new
        {
            accountId = everyday, date = "2026-11-06", amountCents = -9000, payeeName = "Big Store",
            splits = new object[] { new { categoryId = groceries, amountCents = -6000 }, new { categoryId = fun, amountCents = -3000 } },
        });
        await api.Ingest(everyday, new { importId = "r:1", date = "2026-11-18", amountCents = -4200, payeeName = "Unknown Kiosk" });
        await api.CreateTransaction(new { accountId = everyday, date = "2026-12-01", amountCents = -150000, payeeName = "Landlord", categoryId = rent });

        foreach (var month in new[] { "2026-10", "2026-11", "2026-12", "2027-01" }) await AssertReconciles(app, month);
    }

    [Fact]
    public async Task Totals_reconcile_with_a_loan_repayment_a_sale_card_refunds_and_an_overpaid_card()
    {
        using var app = new FixedDateApp("2026-12-15");
        var api = app.Api;
        var everyday = await api.CreateAccount("Everyday", openingCents: 500000, asAt: "2026-11-01");
        var card = await api.CreateAccount("Rewards card", asAt: "2026-11-01", group: "credit");
        var loan = await api.CreateAccount("Car loan", group: "loan", openingCents: -1500000, asAt: "2026-11-01",
            loan: new { rateBasisPoints = 750, repaymentCents = 40000, frequency = "monthly", nextDue = "2026-11-20" });
        var shares = await api.CreateAccount("Shares", group: "tracking", trackingKind: "investment", openingCents: 300000, asAt: "2026-11-01");
        var loanPayment = (await api.Account(loan)).GetProperty("paymentCategoryId").GetGuid();
        var clothes = await app.Category("Clothes");
        await app.SetNeed(clothes, "monthly", 10000);

        await app.Allocate("2026-11", loanPayment, 40000);
        await app.Allocate("2026-11", clothes, 10000);
        await api.CreateTransaction(new { accountId = everyday, date = "2026-11-20", amountCents = -40000, transferAccountId = loan, categoryId = loanPayment });
        await api.CreateTransaction(new { accountId = card, date = "2026-11-10", amountCents = -15000, payeeName = "Outfitter", categoryId = clothes });
        await api.CreateTransaction(new { accountId = card, date = "2026-11-25", amountCents = 4000, payeeName = "Outfitter", categoryId = clothes });
        // Paying the card more than its payment category holds.
        await api.CreateTransaction(new { accountId = everyday, date = "2026-11-28", amountCents = -15000, transferAccountId = card });
        // Selling shares into cash is income.
        await api.CreateTransaction(new { accountId = everyday, date = "2026-12-03", amountCents = 50000, transferAccountId = shares, isIncome = true });
        await api.CreateTransaction(new { accountId = card, date = "2026-12-05", amountCents = 2000, payeeName = "Outfitter", categoryId = clothes });

        foreach (var month in new[] { "2026-11", "2026-12" }) await AssertReconciles(app, month);
    }
}
