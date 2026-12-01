using Budgeting.Api.Accounts;
using Budgeting.Api.Budget;
using Budgeting.Api.Categories;
using Budgeting.Api.Scheduled;
using Budgeting.Api.Tests.Budgets;
using Budgeting.Api.Transactions;
using Budgeting.Engine;
using Budgeting.Engine.Needs;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Scheduled;

/// <summary>
/// The one-way <c>NeedsByDate</c> migration (docs/SPEC.md 4.15) on Postgres, which is the only database that migrates.
/// Runs only where TEST_POSTGRES is set (CI). All rows are synthetic.
/// </summary>
public class NeedsByDateMigrationTests
{
    [PostgresFact]
    public async Task A_linked_transaction_and_a_bill_with_an_account_migrate_and_the_budget_still_reads_with_the_bill_top_up()
    {
        await using var db = new SeveralBudgetsMigrationTests.ThrowawayDatabase();
        await db.CreateAsync();
        await db.MigrateAsync("SessionsAndAdminRoster");

        Guid budget = Guid.NewGuid(), account = Guid.NewGuid(), group = Guid.NewGuid(), category = Guid.NewGuid(),
            bill = Guid.NewGuid(), pay = Guid.NewGuid(), transaction = Guid.NewGuid();
        await db.ExecuteAsync($"""
            INSERT INTO "Budgets" ("Id", "Name", "NormalisedName", "WeekCountWeekday", "CreatedAt") VALUES ('{budget}', 'Budget', 'BUDGET', 'Friday', now());
            INSERT INTO "Accounts" ("Id", "BudgetId", "Name", "Group", "IsClosed", "SortOrder", "ReconcileRevision") VALUES ('{account}', '{budget}', 'Everyday', 'Cash', FALSE, 0, 0);
            INSERT INTO "CategoryGroups" ("Id", "BudgetId", "Name", "SortOrder") VALUES ('{group}', '{budget}', 'Bills', 0);
            INSERT INTO "Categories" ("Id", "BudgetId", "GroupId", "Name", "Kind", "Priority", "SortOrder", "IsHidden")
                VALUES ('{category}', '{budget}', '{group}', 'Streaming', 'Normal', 'Important', 0, FALSE);
            INSERT INTO "ScheduledItems" ("Id", "BudgetId", "Kind", "Name", "AmountCents", "CategoryId", "AccountId", "StartDate", "IsActive",
                    "Pattern", "EveryN", "DayOfMonth", "OffsetDays", "WeekendRule") VALUES
                ('{bill}', '{budget}', 'Bill', 'Reelhouse', 2800, '{category}', '{account}', '2026-11-15', TRUE, 'MonthlyOnDay', 1, 15, 0, 'None'),
                ('{pay}', '{budget}', 'Pay', 'Pay, Alex', 250000, NULL, '{account}', '2026-11-06', TRUE, 'MonthlyOnDay', 1, 6, 0, 'None');
            INSERT INTO "Transactions" ("Id", "BudgetId", "AccountId", "Date", "AmountCents", "CategoryId", "Memo", "State", "NeedsApproval",
                    "IsIncome", "IsStartingBalance", "IsBalancing", "CreatedAt", "Revision", "ScheduledItemId", "ScheduledDate")
                VALUES ('{transaction}', '{budget}', '{account}', '2026-11-15', -2800, '{category}', '', 'Cleared', FALSE, FALSE, FALSE, FALSE, now(), 0, '{bill}', '2026-11-15');
            """);

        await db.MigrateAsync();

        var modes = (await db.QueryAsync("""SELECT "Id", "Mode" FROM "ScheduledItems" """)).ToDictionary(r => (Guid)r[0]!, r => (string)r[1]!);
        Assert.Equal(new Dictionary<Guid, string> { [bill] = "TopUp", [pay] = "TopUp" }, modes);
        foreach (var (table, column) in new[] { ("Transactions", "ScheduledItemId"), ("Transactions", "ScheduledDate"), ("ScheduledItems", "AccountId") })
            Assert.Empty(await db.QueryAsync($"""SELECT 1 FROM information_schema.columns WHERE table_name = '{table}' AND column_name = '{column}'"""));
        Assert.Single(await db.QueryAsync($"""SELECT 1 FROM "Transactions" WHERE "Id" = '{transaction}' """));

        // The model reads every migrated row, and the budget works out from them.
        await using var context = db.Context();
        var snapshot = new BudgetSnapshot
        {
            Today = new DateOnly(2026, 12, 10),
            Weekday = DayOfWeek.Friday,
            Accounts = await context.Set<Account>().IgnoreQueryFilters().AsNoTracking().ToListAsync(),
            Groups = await context.Set<CategoryGroup>().IgnoreQueryFilters().AsNoTracking().ToListAsync(),
            Categories = await context.Set<Category>().IgnoreQueryFilters().AsNoTracking().ToListAsync(),
            Allocations = await context.Set<Allocation>().IgnoreQueryFilters().AsNoTracking().ToListAsync(),
            Transactions = await context.Set<Transaction>().IgnoreQueryFilters().AsNoTracking().ToListAsync(),
            NeedRows = await context.Set<Budgeting.Api.Categories.Need>().IgnoreQueryFilters().AsNoTracking().ToListAsync(),
            ScheduledItems = await context.Set<ScheduledItem>().IgnoreQueryFilters().AsNoTracking().ToListAsync(),
        };
        Assert.All(snapshot.ScheduledItems, i => Assert.Equal(NeedMode.TopUp, i.Mode));
        var view = BudgetMonthShaper.Shape(BudgetComputation.Run(snapshot, new YearMonth(2026, 12)), Scale.Month, BudgetMode.Now);
        var streaming = view.Groups.Single().Categories.Single();
        Assert.Equal(2800, streaming.Figures.MonthNeededCents);
        Assert.Equal(new DateOnly(2026, 12, 15), streaming.Bill!.NextDue);
    }
}
