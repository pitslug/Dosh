using Budgeting.Api.Accounts;
using Budgeting.Api.Categories;
using Budgeting.Api.Data.Migrations;
using Budgeting.Api.Tests.Budget;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Categories;

/// <summary>
/// The groups that hold payment categories are found by their system kind, never by name: a renamed group keeps taking
/// new cards' (or loans') payment categories, and an ordinary group the owner happens to name like one never does. Each
/// test has a fresh database. All names are invented.
/// </summary>
public class PaymentGroupKindTests
{
    private static readonly object Loan = new { rateBasisPoints = 600, repaymentCents = 15000, frequency = "monthly", nextDue = "2026-12-20" };

    [Fact]
    public async Task A_renamed_card_payments_group_still_takes_the_next_cards_payment_category()
    {
        using var app = new FixedDateApp("2026-12-05");
        var first = await app.Api.CreateAccount("Wattle card", group: "credit");
        var group = await GroupOfPaymentAsync(app, first);
        await app.Api.Ok(app.Api.Patch($"/api/category-groups/{group}", new { name = "Cards to pay off" }));

        var second = await app.Api.CreateAccount("Banksia card", group: "credit");

        Assert.Equal(group, await GroupOfPaymentAsync(app, second));
        Assert.Equal(1, await GroupCountAsync(app));
    }

    [Fact]
    public async Task A_renamed_loan_repayments_group_still_takes_the_next_loans_payment_category()
    {
        using var app = new FixedDateApp("2026-12-05");
        var first = await app.Api.CreateAccount("Ute loan", group: "loan", loan: Loan);
        var group = await GroupOfPaymentAsync(app, first);
        await app.Api.Ok(app.Api.Patch($"/api/category-groups/{group}", new { name = "Loans" }));

        var second = await app.Api.CreateAccount("Boat loan", group: "loan", loan: Loan);

        Assert.Equal(group, await GroupOfPaymentAsync(app, second));
    }

    [Fact]
    public async Task An_ordinary_group_named_like_the_card_payments_group_is_not_used_for_payment_categories()
    {
        using var app = new FixedDateApp("2026-12-05");
        var ordinary = await app.Api.CreateGroup(PaymentCategories.CardGroupName);

        var card = await app.Api.CreateAccount("Grevillea card", group: "credit");

        Assert.NotEqual(ordinary, await GroupOfPaymentAsync(app, card));
    }

    [Fact]
    public async Task The_upgrade_statement_marks_one_group_by_each_payment_name_per_budget_and_no_other()
    {
        using var app = new FixedDateApp("2026-12-05");
        Guid cards = Guid.NewGuid(), laterCards = Guid.NewGuid(), loans = Guid.NewGuid(), ordinary = Guid.NewGuid();
        await app.WithDbAsync(async db =>
        {
            db.AddRange(
                new CategoryGroup { Id = laterCards, Name = PaymentCategories.CardGroupName, SortOrder = 4 },
                new CategoryGroup { Id = cards, Name = PaymentCategories.CardGroupName, SortOrder = 2 },
                new CategoryGroup { Id = loans, Name = PaymentCategories.LoanGroupName, SortOrder = 3 },
                new CategoryGroup { Id = ordinary, Name = "Groceries and such", SortOrder = 1 });
            await db.SaveChangesAsync();
        });

        await app.WithDbAsync(db => db.Database.ExecuteSqlRawAsync(PaymentGroupKinds.MarkSql));

        var kinds = new Dictionary<Guid, PaymentGroupKind?>();
        await app.WithDbAsync(async db =>
        {
            foreach (var g in await db.Set<CategoryGroup>().AsNoTracking().ToListAsync()) kinds[g.Id] = g.SystemKind;
        });
        Assert.Equal(PaymentGroupKind.CardPayments, kinds[cards]);
        Assert.Null(kinds[laterCards]);
        Assert.Equal(PaymentGroupKind.LoanPayments, kinds[loans]);
        Assert.Null(kinds[ordinary]);
    }

    private static async Task<Guid> GroupOfPaymentAsync(FixedDateApp app, Guid accountId)
    {
        var group = Guid.Empty;
        await app.WithDbAsync(async db =>
        {
            var account = await db.Set<Account>().AsNoTracking().SingleAsync(a => a.Id == accountId);
            group = (await db.Set<Category>().AsNoTracking().SingleAsync(c => c.Id == account.PaymentCategoryId)).GroupId;
        });
        return group;
    }

    private static async Task<int> GroupCountAsync(FixedDateApp app)
    {
        var count = 0;
        await app.WithDbAsync(async db => count = await db.Set<CategoryGroup>().CountAsync());
        return count;
    }
}
