using Budgeting.Api.Accounts;
using Budgeting.Api.Categories;
using Budgeting.Api.Data;
using Budgeting.Api.Logging;
using Microsoft.EntityFrameworkCore;
using BudgetRow = Budgeting.Api.Budgets.Budget;

namespace Budgeting.Api.Scheduled;

/// <summary>
/// The one-off start-up step for loans saved before repayments were made automatically (docs/SPEC.md 4.9, "Loans"): every
/// loan with terms whose payment category never had a need (<see cref="LoanTerms.RepaymentNeedMade"/> false) gets its
/// repayment through <see cref="LoanRepaymentBill.SyncAsync"/>'s own creation path; a repayment the owner deleted stays
/// deleted. Idempotent: what it makes, or a need it finds, marks the loan, and so do terms with nothing to make a repayment
/// on (no payment category, or an account that is not a loan), so the next start finds nothing to do. Each budget is worked
/// in its own scope, under its own current budget, with one <c>SaveChanges</c>. A budget that fails is logged by its id and
/// the exception's type and left for the next start; the others carry on, and the app starts. A clash on the one-need index
/// (another instance starting at the same time made the same repayment) is let go: that instance's save stands.
/// Logged by count only.
/// </summary>
public static class LoanRepaymentBackfill
{
    /// <summary>Runs over every budget and answers how many repayments it made.</summary>
    public static async Task<int> RunAsync(IServiceProvider services, ILogger logger, CancellationToken cancellationToken = default)
    {
        List<Guid> budgets;
        await using (var scope = services.CreateAsyncScope())
            budgets = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Set<BudgetRow>().Select(b => b.Id).ToListAsync(cancellationToken);

        var made = 0;
        foreach (var budgetId in budgets)
        {
            try
            {
                made += await RunBudgetAsync(services, budgetId, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException && OneNeed.IsUniqueClash(ex))
            {
                // Another instance saved the same repayment first; its marker stands.
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                AppEvents.LoanRepaymentBackfillFailed(logger, budgetId, ex.GetType().Name);
            }
        }
        return made;
    }

    private static async Task<int> RunBudgetAsync(IServiceProvider services, Guid budgetId, CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<CurrentBudget>().Set(budgetId);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var today = scope.ServiceProvider.GetRequiredService<TimeProvider>().Today();
        var waiting = await db.Set<LoanTerms>().Where(t => !t.RepaymentNeedMade).ToListAsync(cancellationToken);
        if (waiting.Count == 0) return 0;
        var accountIds = waiting.Select(t => t.AccountId).ToList();
        var accounts = await db.Set<Account>().Where(a => accountIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, cancellationToken);
        var made = 0;
        foreach (var terms in waiting)
        {
            // Nothing to make a repayment on: marked, so no start reads these terms again.
            if (!accounts.TryGetValue(terms.AccountId, out var account) || account.Group != AccountGroup.Loan || account.PaymentCategoryId is null)
            {
                terms.RepaymentNeedMade = true;
                terms.PendingNextDue = null;
                continue;
            }
            var before = db.ChangeTracker.Entries<ScheduledItem>().Count(e => e.State == EntityState.Added);
            // No date is sent: the repayment is made from the date the loan was saved with (LoanTerms.PendingNextDue), which
            // is not one the owner has just given, so one that has passed starts at its first date on or after today.
            await LoanRepaymentBill.SyncAsync(db, account, new LoanRepaymentBill.Terms(terms.RepaymentCents, terms.Frequency), terms, nextDue: null, today);
            made += db.ChangeTracker.Entries<ScheduledItem>().Count(e => e.State == EntityState.Added) - before;
        }
        await db.SaveChangesAsync(cancellationToken);
        return made;
    }
}

/// <summary>Runs <see cref="LoanRepaymentBackfill"/> once at start-up, after the database is ready and before requests are served.</summary>
public sealed class LoanRepaymentStartup(IServiceProvider services, ILoggerFactory loggers) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var logger = loggers.CreateLogger(AppEvents.BudgetCategory);
        var made = await LoanRepaymentBackfill.RunAsync(services, logger, cancellationToken);
        if (made > 0) AppEvents.LoanRepaymentsBackfilled(logger, made);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
