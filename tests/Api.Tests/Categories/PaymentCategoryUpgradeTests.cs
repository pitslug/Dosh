using Budgeting.Api.Accounts;
using Budgeting.Api.Categories;
using Budgeting.Api.Data.Migrations;
using Budgeting.Api.Tests.Budget;
using Budgeting.Api.Tests.Budgets;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Categories;

/// <summary>
/// The one-off upgrade (migration <c>HidePaymentCategoriesOfClosedAccounts</c>) hides the payment categories of accounts
/// that were already closed, and nothing else. Postgres is the only database that migrates, so the sqlite test runs the
/// migration's statement itself against the model's schema. All rows are synthetic.
/// </summary>
public class PaymentCategoryUpgradeTests
{
    [Fact]
    public async Task The_upgrade_statement_hides_the_payment_categories_of_closed_accounts_and_touches_no_other_category()
    {
        using var app = new FixedDateApp("2026-12-05");
        var closedLoan = await app.Api.CreateAccount("Tractor loan", group: "loan",
            loan: new { rateBasisPoints = 700, repaymentCents = 20000, frequency = "monthly", nextDue = "2026-12-15" });
        var closedCard = await app.Api.CreateAccount("Coolabah card", group: "credit");
        var openCard = await app.Api.CreateAccount("Ironbark card", group: "credit");
        var closedCash = await app.Api.CreateAccount("Old jar", group: "cash");
        var ordinary = await app.Api.NewCategory("Firewood");
        var hiddenOrdinary = await app.Api.NewCategory("Old hobby");
        await app.Api.Ok(app.Api.Patch($"/api/categories/{hiddenOrdinary}", new { isHidden = true }));
        // As the data stood before this change: closed accounts whose payment categories were never hidden.
        var payments = new Dictionary<Guid, Guid>();
        await app.WithDbAsync(async db =>
        {
            foreach (var account in await db.Set<Account>().ToListAsync())
            {
                if (account.Id == closedLoan || account.Id == closedCard || account.Id == closedCash) account.IsClosed = true;
                if (account.PaymentCategoryId is Guid payment) payments[account.Id] = payment;
            }
            foreach (var category in await db.Set<Category>().Where(c => c.Kind != CategoryKind.Normal).ToListAsync()) category.IsHidden = false;
            await db.SaveChangesAsync();
        });
        var before = await HiddenByIdAsync(app);

        await app.WithDbAsync(db => db.Database.ExecuteSqlRawAsync(HidePaymentCategoriesOfClosedAccounts.Sql));

        var after = await HiddenByIdAsync(app);
        Assert.True(after[payments[closedLoan]]);
        Assert.True(after[payments[closedCard]]);
        Assert.False(after[payments[openCard]]);
        Assert.False(after[ordinary]);
        Assert.True(after[hiddenOrdinary]);
        var changed = before.Keys.Where(id => before[id] != after[id]).Order().ToList();
        Assert.Equal(new[] { payments[closedLoan], payments[closedCard] }.Order().ToList(), changed);
    }

    private static async Task<Dictionary<Guid, bool>> HiddenByIdAsync(FixedDateApp app)
    {
        var hidden = new Dictionary<Guid, bool>();
        await app.WithDbAsync(async db =>
        {
            foreach (var c in await db.Set<Category>().IgnoreQueryFilters().AsNoTracking().ToListAsync()) hidden[c.Id] = c.IsHidden;
        });
        return hidden;
    }

    [PostgresFact]
    public async Task On_Postgres_the_migration_hides_the_payment_categories_of_closed_accounts_and_touches_no_other_category()
    {
        await using var db = new SeveralBudgetsMigrationTests.ThrowawayDatabase();
        await db.CreateAsync();
        await db.MigrateAsync("NeedsByDate");

        Guid budget = Guid.NewGuid(), other = Guid.NewGuid(), group = Guid.NewGuid(), otherGroup = Guid.NewGuid();
        Guid closedLoan = Guid.NewGuid(), openCard = Guid.NewGuid(), closedCard = Guid.NewGuid(), closedCash = Guid.NewGuid();
        Guid loanPayment = Guid.NewGuid(), openPayment = Guid.NewGuid(), otherPayment = Guid.NewGuid(), ordinary = Guid.NewGuid();
        await db.ExecuteAsync($"""
            INSERT INTO "Budgets" ("Id", "Name", "NormalisedName", "WeekCountWeekday", "CreatedAt") VALUES
                ('{budget}', 'Budget', 'BUDGET', 'Friday', now()), ('{other}', 'Other', 'OTHER', 'Friday', now());
            INSERT INTO "CategoryGroups" ("Id", "BudgetId", "Name", "SortOrder") VALUES
                ('{group}', '{budget}', 'Loan repayments', 0), ('{otherGroup}', '{other}', 'Credit card payments', 0);
            INSERT INTO "Categories" ("Id", "BudgetId", "GroupId", "Name", "Kind", "Priority", "SortOrder", "IsHidden") VALUES
                ('{loanPayment}', '{budget}', '{group}', 'Tractor loan', 'LoanPayment', 'Critical', 0, FALSE),
                ('{openPayment}', '{budget}', '{group}', 'Ironbark card', 'CardPayment', 'Important', 1, FALSE),
                ('{ordinary}', '{budget}', '{group}', 'Firewood', 'Normal', 'Important', 2, FALSE),
                ('{otherPayment}', '{other}', '{otherGroup}', 'Coolabah card', 'CardPayment', 'Important', 0, FALSE);
            INSERT INTO "Accounts" ("Id", "BudgetId", "Name", "Group", "IsClosed", "SortOrder", "ReconcileRevision", "PaymentCategoryId") VALUES
                ('{closedLoan}', '{budget}', 'Tractor loan', 'Loan', TRUE, 0, 0, '{loanPayment}'),
                ('{openCard}', '{budget}', 'Ironbark card', 'Credit', FALSE, 1, 0, '{openPayment}'),
                ('{closedCash}', '{budget}', 'Old jar', 'Cash', TRUE, 2, 0, NULL),
                ('{closedCard}', '{other}', 'Coolabah card', 'Credit', TRUE, 0, 0, '{otherPayment}');
            """);

        await db.MigrateAsync();

        var hidden = (await db.QueryAsync("""SELECT "Id", "IsHidden" FROM "Categories" """)).ToDictionary(r => (Guid)r[0]!, r => (bool)r[1]!);
        Assert.Equal(new Dictionary<Guid, bool> { [loanPayment] = true, [openPayment] = false, [ordinary] = false, [otherPayment] = true }, hidden);
    }
}
