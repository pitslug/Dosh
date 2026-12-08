using Budgeting.Api.BankFeed;
using Budgeting.Api.Data;
using Budgeting.Api.Logging;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;
using BudgetRow = Budgeting.Api.Budgets.Budget;

namespace Budgeting.Api.Payees;

/// <summary>
/// The one-off start-up step for the payees the bank feed made before <see cref="Payee.IsProvisional"/> existed (docs/SPEC.md
/// 4.12, "Provisional payees"): a payee with at least one row, every one of them (top-level or split line) a bank feed row
/// (<see cref="FeedRows.ImportIdPrefix"/>) still waiting for approval, is marked provisional; a payee with no rows is left as
/// it is. A split line carries no import id, so a payee one names is never marked.
/// <para>
/// It runs once per instance, not on every start: afterwards a payee can meet the rule again after a person confirmed it (a
/// typed row deleted, fed rows arriving under its name), and marking it then would undo the person's choice. Each budget is
/// worked in its own scope, under its own current budget, and its marks are saved in one <c>SaveChanges</c> with a
/// <see cref="Setting"/> naming the budget; a budget that fails is logged by its id and the exception's type and left for the
/// next start, and the others carry on. Once every budget has run, one save records <see cref="DoneKey"/> and removes the
/// per-budget rows, and later starts read only that row. Logged by count only.
/// </para>
/// </summary>
public static class ProvisionalPayeesBackfill
{
    /// <summary>The instance's record that the step has run; a budget's own record is this key, a colon and its id.</summary>
    public const string DoneKey = "provisional_payees_marked";

    private static string BudgetKey(Guid budgetId) => $"{DoneKey}:{budgetId}";

    /// <summary>Runs over every budget not yet worked, unless the step has already run, and answers how many payees it marked.</summary>
    public static async Task<int> RunAsync(IServiceProvider services, ILogger logger, CancellationToken cancellationToken = default)
    {
        List<Guid> budgets;
        HashSet<string> done;
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            done = (await db.Set<Setting>().Where(s => s.Key.StartsWith(DoneKey)).Select(s => s.Key).ToListAsync(cancellationToken))
                .ToHashSet(StringComparer.Ordinal);
            if (done.Contains(DoneKey)) return 0;
            budgets = await db.Set<BudgetRow>().Select(b => b.Id).ToListAsync(cancellationToken);
        }

        var marked = 0;
        var failed = false;
        foreach (var budgetId in budgets.Where(b => !done.Contains(BudgetKey(b))))
        {
            try
            {
                marked += await RunBudgetAsync(services, budgetId, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed = true;
                AppEvents.ProvisionalPayeesBackfillFailed(logger, budgetId, ex.GetType().Name);
            }
        }
        if (!failed) await RecordDoneAsync(services, logger, cancellationToken);
        return marked;
    }

    private static async Task<int> RunBudgetAsync(IServiceProvider services, Guid budgetId, CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<CurrentBudget>().Set(budgetId);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var transactions = db.Set<Transaction>();
        // One read of three columns for the budget, judged in memory by the ordinal prefix the feed writes (FeedRows).
        var named = await transactions.Where(t => t.PayeeId != null)
            .Select(t => new { PayeeId = t.PayeeId!.Value, t.ImportId, t.NeedsApproval })
            .ToListAsync(cancellationToken);
        var payeeIds = named
            .GroupBy(t => t.PayeeId)
            .Where(g => g.All(t => t.NeedsApproval && t.ImportId is not null && t.ImportId.StartsWith(FeedRows.ImportIdPrefix, StringComparison.Ordinal)))
            .Select(g => g.Key)
            .ToList();

        var marked = 0;
        if (payeeIds.Count > 0)
        {
            foreach (var payee in await db.Set<Payee>().Where(p => !p.IsProvisional && payeeIds.Contains(p.Id)).ToListAsync(cancellationToken))
            {
                payee.IsProvisional = true;
                marked++;
            }
        }
        db.Add(new Setting { Key = BudgetKey(budgetId), Value = "done" });
        await db.SaveChangesAsync(cancellationToken);
        return marked;
    }

    private static async Task RecordDoneAsync(IServiceProvider services, ILogger logger, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.RemoveRange(await db.Set<Setting>().Where(s => s.Key.StartsWith(DoneKey + ":")).ToListAsync(cancellationToken));
            db.Add(new Setting { Key = DoneKey, Value = "done" });
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AppEvents.ProvisionalPayeesNotRecorded(logger, ex.GetType().Name);
            throw;
        }
    }
}

/// <summary>Runs <see cref="ProvisionalPayeesBackfill"/> at start-up, after the database is ready and before requests are served.</summary>
public sealed class ProvisionalPayeesStartup(IServiceProvider services, ILoggerFactory loggers) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var logger = loggers.CreateLogger(AppEvents.BudgetCategory);
        var marked = await ProvisionalPayeesBackfill.RunAsync(services, logger, cancellationToken);
        if (marked > 0) AppEvents.ProvisionalPayeesBackfilled(logger, marked);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
