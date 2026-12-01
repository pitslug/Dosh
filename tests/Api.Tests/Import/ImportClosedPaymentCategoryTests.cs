using Budgeting.Api.Accounts;
using Budgeting.Api.Categories;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Import;

/// <summary>
/// An account the import closes (closed in the source, at zero here) has its payment category hidden by the same close as
/// one closed by hand, unless the category holds money this month. Every name and figure is invented.
/// </summary>
public class ImportClosedPaymentCategoryTests
{
    private static async Task<(Account Account, Category Payment)> ImportedAsync(ImportApp app, string externalId)
    {
        (Account, Category) found = default;
        await app.WithDbAsync(async db =>
        {
            var account = await db.Set<Account>().SingleAsync(a => a.ExternalId == externalId);
            found = (account, await db.Set<Category>().SingleAsync(c => c.Id == account.PaymentCategoryId));
        });
        return found;
    }

    [Fact]
    public async Task A_loan_closed_in_the_source_and_paid_off_lands_closed_with_its_payment_category_hidden()
    {
        using var app = new ImportApp();
        var x = ExportBuilder.Household();
        var paidOff = x.Account("Scooter Loan", "personalLoan", closed: true, id: "acct-scooter-loan");
        x.Tx(paidOff, -60_000, "2026-01-01", payee: ExportBuilder.StartingBalancePayeeName);
        x.Transfer(paidOff, "acct-everyday", 60_000, "2026-06-01", toCategoryId: "cat-fun");
        app.X = x;

        await app.ImportOk();

        var (account, payment) = await ImportedAsync(app, paidOff);
        Assert.True(account.IsClosed);
        Assert.True(payment.IsHidden);
    }

    /// <summary>Three cards and a loan closed in the source at zero: one card's payment category holds money this month, one card's holds money in a later month.</summary>
    private static ExportBuilder SeveralClosed()
    {
        var x = new ExportBuilder();
        var cash = x.Account("Everyday");
        x.Account("Old Waratah", "creditCard", closed: true, id: "acct-old-waratah");
        x.Account("Old Banksia", "creditCard", closed: true, id: "acct-old-banksia");
        x.Account("Old Wattle", "creditCard", closed: true, id: "acct-old-wattle");
        var loan = x.Account("Old Scooter Loan", "personalLoan", closed: true, id: "acct-old-scooter");
        var payments = x.Group("Credit Card Payments", isInternal: true);
        var waratah = x.Category(payments, "Old Waratah");
        x.Category(payments, "Old Banksia");
        var wattle = x.Category(payments, "Old Wattle");
        var repayments = x.Category(x.Group("Living"), "Scooter repayments");
        var (inflow, _) = x.Internals();
        x.Tx(cash, 50_000, "2026-11-01", payee: "Employer", categoryId: inflow);
        x.Tx(loan, -20_000, "2026-01-01", payee: ExportBuilder.StartingBalancePayeeName);
        x.Transfer(loan, cash, 20_000, "2026-06-01", toCategoryId: repayments);
        x.Month("2026-11-01", (waratah, 700));
        x.Month("2026-12-01", (wattle, 400));
        return x;
    }

    [Fact]
    public async Task Of_several_accounts_the_import_closes_only_the_payment_categories_holding_nothing_from_this_month_on_are_hidden()
    {
        using var app = new ImportApp();
        app.X = SeveralClosed();

        await app.ImportOk();

        foreach (var (id, hidden) in new[] { ("acct-old-waratah", false), ("acct-old-banksia", true), ("acct-old-wattle", false), ("acct-old-scooter", true) })
        {
            var (account, payment) = await ImportedAsync(app, id);
            Assert.True(account.IsClosed, id);
            Assert.True(hidden == payment.IsHidden, $"{id}: expected hidden {hidden}");
        }
    }

    [Fact]
    public async Task An_import_closing_several_cards_and_loans_reads_the_whole_budget_once()
    {
        var counter = new ApplyCostCounter();
        using var app = new ImportApp(extra: [counter], quietLogs: true);
        app.X = SeveralClosed();
        var preview = await app.PreviewOk();
        counter.Reset();
        counter.Armed = true;
        await app.Api.Ok(app.Apply(preview.Str("planHash")!));
        counter.Armed = false;

        var loads = counter.Shapes.Where(s => s.Key.StartsWith("-- " + Budgeting.Api.Budget.BudgetSnapshotLoader.LoadTag, StringComparison.Ordinal)).Sum(s => s.Value);
        // One for the plan the apply re-makes before writing, one for the four closes together (closes change no Available).
        Assert.Equal(2, loads);
    }

    [Fact]
    public async Task A_card_closed_in_the_source_whose_payment_category_holds_money_this_month_lands_closed_with_it_visible()
    {
        using var app = new ImportApp();
        var x = new ExportBuilder();
        var cash = x.Account("Everyday");
        var card = x.Account("Old Waratah", "creditCard", closed: true, id: "acct-old-waratah");
        var payment = x.Category(x.Group("Credit Card Payments", isInternal: true), "Old Waratah");
        var (inflow, _) = x.Internals();
        x.Tx(cash, 50_000, "2026-11-01", payee: "Employer", categoryId: inflow);
        x.Month("2026-11-01", (payment, 700));
        app.X = x;

        await app.ImportOk();

        var (account, category) = await ImportedAsync(app, card);
        Assert.True(account.IsClosed);
        Assert.False(category.IsHidden);
    }
}
