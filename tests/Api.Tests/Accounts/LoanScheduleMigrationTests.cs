using Budgeting.Api.Accounts;
using Budgeting.Api.Data;
using Budgeting.Api.Tests.Budgets;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Accounts;

/// <summary>
/// The <c>LoanScheduleHeldOnce</c> migration (docs/SPEC.md 4.8) on Postgres, the only database that migrates: it renames a
/// loan's stored next-due date and makes it nullable, and clears none; the start-up step then hands a date to a readable
/// need by a date. Runs only where TEST_POSTGRES is set (CI). All rows are synthetic.
/// </summary>
public class LoanScheduleMigrationTests
{
    [PostgresFact]
    public async Task The_migration_keeps_every_stored_date_and_the_start_up_step_clears_only_where_a_readable_need_by_a_date_is_shown()
    {
        await using var db = new SeveralBudgetsMigrationTests.ThrowawayDatabase();
        await db.CreateAsync();
        await db.MigrateAsync("CategoryAliases");

        Guid budget = Guid.NewGuid(), group = Guid.NewGuid(), made = Guid.NewGuid(), waiting = Guid.NewGuid(), monthly = Guid.NewGuid(),
            madeCategory = Guid.NewGuid(), monthlyCategory = Guid.NewGuid();
        await db.ExecuteAsync($"""
            INSERT INTO "Budgets" ("Id", "Name", "NormalisedName", "WeekCountWeekday", "CreatedAt") VALUES ('{budget}', 'Budget', 'BUDGET', 'Friday', now());
            INSERT INTO "CategoryGroups" ("Id", "BudgetId", "Name", "SortOrder", "SystemKind") VALUES ('{group}', '{budget}', 'Loan Payments', 0, 'LoanPayments');
            INSERT INTO "Categories" ("Id", "BudgetId", "GroupId", "Name", "Kind", "Priority", "SortOrder", "IsHidden", "IsMonthlyBuffer", "ItemsVersion") VALUES
                ('{madeCategory}', '{budget}', '{group}', 'Made loan', 'LoanPayment', 'Critical', 0, FALSE, FALSE, 0),
                ('{monthlyCategory}', '{budget}', '{group}', 'Monthly loan', 'LoanPayment', 'Critical', 1, FALSE, FALSE, 0);
            INSERT INTO "Accounts" ("Id", "BudgetId", "Name", "Group", "IsClosed", "SortOrder", "ReconcileRevision", "PaymentCategoryId") VALUES
                ('{made}', '{budget}', 'Made loan', 'Loan', FALSE, 0, 0, '{madeCategory}'),
                ('{waiting}', '{budget}', 'Waiting loan', 'Loan', FALSE, 1, 0, NULL),
                ('{monthly}', '{budget}', 'Monthly loan', 'Loan', FALSE, 2, 0, '{monthlyCategory}');
            INSERT INTO "ScheduledItems" ("Id", "BudgetId", "Kind", "Name", "AmountCents", "CategoryId", "StartDate", "IsActive",
                    "Pattern", "EveryN", "DayOfMonth", "OffsetDays", "WeekendRule", "Mode", "SwitchedOffByClose") VALUES
                ('{Guid.NewGuid()}', '{budget}', 'Bill', 'Made loan', 320000, '{madeCategory}', '2026-12-01', TRUE, 'MonthlyOnDay', 1, 1, 0, 'None', 'TopUp', FALSE);
            INSERT INTO "Needs" ("Id", "BudgetId", "CategoryId", "Kind", "AmountCents", "Mode") VALUES
                ('{Guid.NewGuid()}', '{budget}', '{monthlyCategory}', 'Monthly', 320000, 'TopUp');
            INSERT INTO "LoanTerms" ("Id", "BudgetId", "AccountId", "RepaymentCents", "Frequency", "NextDue", "RepaymentNeedMade") VALUES
                ('{Guid.NewGuid()}', '{budget}', '{made}', 320000, 'Monthly', '2026-12-01', TRUE),
                ('{Guid.NewGuid()}', '{budget}', '{waiting}', 150000, 'Fortnightly', '2026-12-09', FALSE),
                ('{Guid.NewGuid()}', '{budget}', '{monthly}', 320000, 'Monthly', '2026-12-21', TRUE);
            """);

        await db.MigrateAsync();

        Assert.Empty(await db.QueryAsync("""SELECT 1 FROM information_schema.columns WHERE table_name = 'LoanTerms' AND column_name = 'NextDue'"""));
        await using var context = db.Context();
        var terms = await context.Set<LoanTerms>().IgnoreQueryFilters().AsNoTracking().ToDictionaryAsync(t => t.AccountId);
        // The migration itself clears nothing.
        Assert.Equal(new DateOnly(2026, 12, 1), terms[made].OwnNextDue);
        Assert.Equal(new DateOnly(2026, 12, 9), terms[waiting].OwnNextDue);
        Assert.Equal(new DateOnly(2026, 12, 21), terms[monthly].OwnNextDue);

        // The start-up step hands the date to the readable need by a date the made loan's category shows, and only there.
        // The step saves budget data, which the save override stamps from the current budget, as the start-up step's own scope does.
        var current = new CurrentBudget();
        current.Set(budget);
        await using (var step = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(db.ConnectionString).Options, current))
        {
            var bills = await step.Set<Budgeting.Api.Scheduled.ScheduledItem>().IgnoreQueryFilters().AsNoTracking().ToListAsync();
            var needRows = await step.Set<Budgeting.Api.Categories.Need>().IgnoreQueryFilters().AsNoTracking().Select(n => n.CategoryId).ToListAsync();
            var accounts = await step.Set<Account>().IgnoreQueryFilters().AsNoTracking().ToListAsync();
            var all = await step.Set<LoanTerms>().IgnoreQueryFilters().ToListAsync();
            Assert.Equal(1, Budgeting.Api.Scheduled.LoanRepaymentBackfill.HandDatesToNeeds(all, accounts, bills, needRows, new DateOnly(2026, 11, 30)));
            await step.SaveChangesAsync();
        }
        await using var after = db.Context();
        var settled = await after.Set<LoanTerms>().IgnoreQueryFilters().AsNoTracking().ToDictionaryAsync(t => t.AccountId);
        Assert.Null(settled[made].OwnNextDue);
        Assert.Equal(new DateOnly(2026, 12, 9), settled[waiting].OwnNextDue);
        Assert.Equal(new DateOnly(2026, 12, 21), settled[monthly].OwnNextDue);
        Assert.Equal((150000L, LoanFrequency.Fortnightly, false), (terms[waiting].RepaymentCents, terms[waiting].Frequency, terms[waiting].RepaymentNeedMade));
    }
}
