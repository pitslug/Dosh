using System.Data.Common;
using Budgeting.Api.Accounts;
using Budgeting.Api.Assistant;
using Budgeting.Api.BankFeed;
using Budgeting.Api.Categories;
using Budgeting.Api.Data;
using Budgeting.Api.FileImport;
using Budgeting.Api.LoanSimulator;
using Budgeting.Api.Payees;
using Budgeting.Api.Scheduled;
using Budgeting.Api.Transactions;
using Budgeting.Api.Undo;
using Microsoft.EntityFrameworkCore;
using AllocationChange = Budgeting.Api.Budget.AllocationChange;

namespace Budgeting.Api.Budgets;

/// <summary>
/// Deletes a whole budget (docs/SPEC.md 4.10): the one operation that removes reconciled transactions without an
/// unlock, imported transactions without tombstones, and accounts with history. It is also the only user of
/// <c>ExecuteDelete</c> on budget data besides <c>UndoJournal</c>'s pruning of old undo steps. It sets <see cref="CurrentBudget"/> to the budget being deleted, so the ordinary
/// query filter confines every statement to that budget.
/// </summary>
public sealed class BudgetRemoval(AppDbContext db, CurrentBudget current, ILogger<BudgetRemoval> logger)
{
    /// <summary>
    /// Every entity <see cref="DeleteAsync"/> deletes, in its order. A test checks this is exactly the set of
    /// <see cref="IBudgetOwned"/> entities in the model, so a new one cannot be missed here (a missed one would make
    /// every deletion fail on its foreign key to the budget).
    /// </summary>
    public static readonly IReadOnlyList<Type> Deletes =
    [
        typeof(BankMatch), typeof(AssistantMark), typeof(Transaction), typeof(ImportTombstone), typeof(Reconciliation), typeof(Valuation), typeof(BankLink), typeof(BankConnection), typeof(FileImportColumns),
        typeof(BankFeedStart), typeof(LoanRate), typeof(LoanScenario),
        typeof(LoanTerms), typeof(ScheduledItem), typeof(Allocation), typeof(AllocationChange), typeof(Need), typeof(PayeeRule), typeof(PayeeName), typeof(Payee), typeof(Account),
        typeof(CategoryAlias), typeof(NeedSnooze), typeof(Category), typeof(CategoryGroup), typeof(UndoStep),
    ];

    /// <summary>
    /// One database transaction, children before parents. False, with nothing removed, if any step fails (for example
    /// a row saved meanwhile that still points at this budget's data).
    /// </summary>
    public async Task<bool> DeleteAsync(Guid budgetId, CancellationToken ct)
    {
        current.Set(budgetId);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        try
        {
            // Transactions go first: they hold the links (scheduled item, transfer account, payee, category) that would
            // otherwise block the order. Split lines before the rows they belong to.
            // A bank match (docs/SPEC.md 4.19) before the row it belongs to.
            await db.Set<BankMatch>().ExecuteDeleteAsync(ct);
            // The assistant's marks (docs/SPEC.md 4.42) before the rows they mark.
            await db.Set<AssistantMark>().ExecuteDeleteAsync(ct);
            await db.Set<Transaction>().Where(t => t.SplitParentId != null).ExecuteDeleteAsync(ct);
            await db.Set<Transaction>().ExecuteDeleteAsync(ct);
            await db.Set<ImportTombstone>().ExecuteDeleteAsync(ct);
            await db.Set<Reconciliation>().ExecuteDeleteAsync(ct);
            await db.Set<Valuation>().ExecuteDeleteAsync(ct);
            // Bank feed (docs/SPEC.md 4.18): links before their connections and the accounts they feed.
            await db.Set<BankLink>().ExecuteDeleteAsync(ct);
            await db.Set<BankConnection>().ExecuteDeleteAsync(ct);
            await db.Set<BankFeedStart>().ExecuteDeleteAsync(ct);
            // A bank file import's saved columns (docs/SPEC.md 4.31) before the accounts they belong to.
            await db.Set<FileImportColumns>().ExecuteDeleteAsync(ct);
            await db.Set<LoanRate>().ExecuteDeleteAsync(ct);
            // Loan simulator scenarios (docs/SPEC.md 4.27) before the loans they name.
            await db.Set<LoanScenario>().ExecuteDeleteAsync(ct);
            await db.Set<LoanTerms>().ExecuteDeleteAsync(ct);
            await db.Set<ScheduledItem>().ExecuteDeleteAsync(ct);
            await db.Set<Allocation>().ExecuteDeleteAsync(ct);
            await db.Set<AllocationChange>().ExecuteDeleteAsync(ct);
            await db.Set<Need>().ExecuteDeleteAsync(ct);
            await db.Set<PayeeRule>().ExecuteDeleteAsync(ct);
            await db.Set<PayeeName>().ExecuteDeleteAsync(ct);
            await db.Set<Payee>().ExecuteDeleteAsync(ct);
            await db.Set<Account>().ExecuteDeleteAsync(ct);
            await db.Set<CategoryAlias>().ExecuteDeleteAsync(ct);
            await db.Set<NeedSnooze>().ExecuteDeleteAsync(ct);
            await db.Set<Category>().Where(c => c.ParentId != null).ExecuteDeleteAsync(ct);
            await db.Set<Category>().ExecuteDeleteAsync(ct);
            await db.Set<CategoryGroup>().ExecuteDeleteAsync(ct);
            await db.Set<UndoStep>().ExecuteDeleteAsync(ct);
            // The budget row last; its access and invite rows go with it by cascade.
            await db.Set<Budget>().Where(b => b.Id == budgetId).ExecuteDeleteAsync(ct);
            await transaction.CommitAsync(ct);
            return true;
        }
        catch (Exception ex) when (ex is DbException or DbUpdateException)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            logger.LogWarning("Deleting budget {BudgetId} failed ({FailureType}); nothing was removed.", budgetId, ex.GetType().Name);
            return false;
        }
    }
}
