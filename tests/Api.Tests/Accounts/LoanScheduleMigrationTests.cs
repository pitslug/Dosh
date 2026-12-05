using Budgeting.Api.Accounts;
using Budgeting.Api.Tests.Budgets;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Accounts;

/// <summary>
/// The <c>LoanScheduleHeldOnce</c> migration (docs/SPEC.md 4.8) on Postgres, the only database that migrates: a loan's
/// stored next-due date is kept only while the loan waits for its repayment to be made. Runs only where TEST_POSTGRES is set
/// (CI). All rows are synthetic.
/// </summary>
public class LoanScheduleMigrationTests
{
    [PostgresFact]
    public async Task A_loan_whose_repayment_was_made_loses_its_stored_date_and_one_waiting_for_it_keeps_it()
    {
        await using var db = new SeveralBudgetsMigrationTests.ThrowawayDatabase();
        await db.CreateAsync();
        await db.MigrateAsync("CategoryAliases");

        Guid budget = Guid.NewGuid(), made = Guid.NewGuid(), waiting = Guid.NewGuid();
        await db.ExecuteAsync($"""
            INSERT INTO "Budgets" ("Id", "Name", "NormalisedName", "WeekCountWeekday", "CreatedAt") VALUES ('{budget}', 'Budget', 'BUDGET', 'Friday', now());
            INSERT INTO "Accounts" ("Id", "BudgetId", "Name", "Group", "IsClosed", "SortOrder", "ReconcileRevision") VALUES
                ('{made}', '{budget}', 'Made loan', 'Loan', FALSE, 0, 0),
                ('{waiting}', '{budget}', 'Waiting loan', 'Loan', FALSE, 1, 0);
            INSERT INTO "LoanTerms" ("Id", "BudgetId", "AccountId", "RepaymentCents", "Frequency", "NextDue", "RepaymentNeedMade") VALUES
                ('{Guid.NewGuid()}', '{budget}', '{made}', 320000, 'Monthly', '2026-12-01', TRUE),
                ('{Guid.NewGuid()}', '{budget}', '{waiting}', 150000, 'Fortnightly', '2026-12-09', FALSE);
            """);

        await db.MigrateAsync();

        Assert.Empty(await db.QueryAsync("""SELECT 1 FROM information_schema.columns WHERE table_name = 'LoanTerms' AND column_name = 'NextDue'"""));
        await using var context = db.Context();
        var terms = await context.Set<LoanTerms>().IgnoreQueryFilters().AsNoTracking().ToDictionaryAsync(t => t.AccountId);
        Assert.Null(terms[made].PendingNextDue);
        Assert.Equal(new DateOnly(2026, 12, 9), terms[waiting].PendingNextDue);
        Assert.Equal((150000L, LoanFrequency.Fortnightly, false), (terms[waiting].RepaymentCents, terms[waiting].Frequency, terms[waiting].RepaymentNeedMade));
    }
}
