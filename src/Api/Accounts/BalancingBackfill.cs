using Budgeting.Api.Data;
using Budgeting.Api.Logging;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;
using BudgetRow = Budgeting.Api.Budgets.Budget;

namespace Budgeting.Api.Accounts;

/// <summary>
/// The one-off start-up step for the balancing rows a reconcile added on a card or loan before <see cref="Transaction.IsBalancing"/>
/// existed: they are marked, so they are system rows that may stay uncategorised (<see cref="TransactionRules.MayBeUncategorised(Transaction)"/>)
/// and no longer ask for a category. A row is marked only when it has exactly the shape that reconcile gave it and nothing
/// since has changed that: the memo <see cref="Reconciler.BalancingMemo"/>, on a card or loan, top level, reconciled (or
/// cleared, as an unlock leaves it: the shape and the record still prove where it came from), no
/// category, income, payee, transfer, split lines, import id or approval, not a starting balance, and a reconcile record on its
/// account made within a minute after the row (the reconcile wrote both in one request). Idempotent: a marked row is never
/// read again. Each budget is worked in its own scope, under its own current budget, with one <c>SaveChanges</c>; a budget
/// that fails is logged by its id and the exception's type and left for the next start, and the others carry on. Logged by
/// count only.
/// </summary>
public static class BalancingBackfill
{
    /// <summary>How long after the row its reconcile's record may be: both were written by one request.</summary>
    private static readonly TimeSpan SameReconcile = TimeSpan.FromMinutes(1);

    /// <summary>Runs over every budget and answers how many rows it marked.</summary>
    public static async Task<int> RunAsync(IServiceProvider services, ILogger logger, CancellationToken cancellationToken = default)
    {
        List<Guid> budgets;
        await using (var scope = services.CreateAsyncScope())
            budgets = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Set<BudgetRow>().Select(b => b.Id).ToListAsync(cancellationToken);

        var marked = 0;
        foreach (var budgetId in budgets)
        {
            try
            {
                marked += await RunBudgetAsync(services, budgetId, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                AppEvents.BalancingBackfillFailed(logger, budgetId, ex.GetType().Name);
            }
        }
        return marked;
    }

    private static async Task<int> RunBudgetAsync(IServiceProvider services, Guid budgetId, CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<CurrentBudget>().Set(budgetId);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var transactions = db.Set<Transaction>();
        var debtAccounts = await db.Set<Account>().Where(a => a.Group == AccountGroup.Credit || a.Group == AccountGroup.Loan)
            .Select(a => a.Id).ToListAsync(cancellationToken);
        if (debtAccounts.Count == 0) return 0;

        var candidates = await transactions
            .Where(t => debtAccounts.Contains(t.AccountId) && t.SplitParentId == null && !t.IsBalancing && t.Memo == Reconciler.BalancingMemo
                && t.State != TransactionState.Uncleared && t.CategoryId == null && !t.IsIncome && t.PayeeId == null
                && t.TransferAccountId == null && t.TransferPairId == null && !t.IsStartingBalance && t.ImportId == null && !t.NeedsApproval
                && !transactions.Any(c => c.SplitParentId == t.Id))
            .ToListAsync(cancellationToken);
        if (candidates.Count == 0) return 0;

        var accountIds = candidates.Select(t => t.AccountId).Distinct().ToList();
        // Compared in memory: sqlite cannot compare DateTimeOffset in SQL.
        var records = (await db.Set<Reconciliation>().Where(r => accountIds.Contains(r.AccountId)).Select(r => new { r.AccountId, r.At })
            .ToListAsync(cancellationToken)).ToLookup(r => r.AccountId, r => r.At);
        var marked = 0;
        foreach (var row in candidates)
        {
            if (!records[row.AccountId].Any(at => at >= row.CreatedAt && at - row.CreatedAt <= SameReconcile)) continue;
            row.IsBalancing = true;
            marked++;
        }
        if (marked > 0) await db.SaveChangesAsync(cancellationToken);
        return marked;
    }
}

/// <summary>Runs <see cref="BalancingBackfill"/> once at start-up, after the database is ready and before requests are served.</summary>
public sealed class BalancingStartup(IServiceProvider services, ILoggerFactory loggers) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var logger = loggers.CreateLogger(AppEvents.BudgetCategory);
        var marked = await BalancingBackfill.RunAsync(services, logger, cancellationToken);
        if (marked > 0) AppEvents.BalancingRowsBackfilled(logger, marked);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
