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
