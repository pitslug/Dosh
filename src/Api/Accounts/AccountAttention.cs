using Budgeting.Api.Data;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Accounts;

/// <summary>
/// Each account's <c>attentionCount</c> (SPEC 4.2): its top-level rows that <see cref="TransactionRules.CountsForAttention"/>
/// says wait for the person. A transfer between cash and a loan counts on its cash account, which holds its category,
/// never on the loan, whether or not the cash account is closed. One query for all the accounts asked about, not one per account. Split lines are never
/// read as rows of their own, so a split counts once, through its parent.
/// </summary>
public static class AccountAttention
{
    public static async Task<Dictionary<Guid, int>> ForAccountsAsync(AppDbContext db, IReadOnlyCollection<Account> accounts)
    {
        var groups = await db.Set<Account>().ToDictionaryAsync(a => a.Id, a => a.Group);
        return await CountAsync(db, Candidates(db, groups, accounts.Select(a => a.Id).ToList()), groups);
    }

    /// <summary>
    /// The top-level rows of these accounts that could count. Only narrows the read: <see cref="CountAsync"/> applies
    /// the rule, and every row this leaves out is one <see cref="TransactionRules.StoredRowHasCategory"/> says has a
    /// category or takes none (<see cref="TransactionRules.TakesNoCategory"/>: anything on a tracking account, which
    /// never counts, and a plain row on a loan), or a loan leg of a transfer with cash, counted on its cash leg
    /// (<see cref="TransactionRules.CountsToCategorise"/>). A row waiting for approval is always read.
    /// </summary>
    internal static IQueryable<Transaction> Candidates(AppDbContext db, IReadOnlyDictionary<Guid, AccountGroup> groups, IReadOnlyCollection<Guid> accountIds)
    {
        List<Guid> Of(params AccountGroup[] wanted) => groups.Where(g => wanted.Contains(g.Value)).Select(g => g.Key).ToList();
        var ids = accountIds.Where(id => groups.TryGetValue(id, out var group) && group != AccountGroup.Tracking).ToList();
        var cash = Of(AccountGroup.Cash);
        var loans = Of(AccountGroup.Loan);
        var loansAndTracking = Of(AccountGroup.Loan, AccountGroup.Tracking);
        var transactions = db.Set<Transaction>();
        return transactions
            .Where(t => t.SplitParentId == null && ids.Contains(t.AccountId))
            .Where(t => t.NeedsApproval
                || (t.CategoryId == null && !t.IsIncome
                    // MayBeUncategorised: starting balances and balancing rows.
                    && !t.IsStartingBalance && !t.IsBalancing
                    // A split has a category: its lines each carry one.
                    && !transactions.Any(c => c.SplitParentId == t.Id)
                    // A transfer counts only on the cash leg of one with a loan or tracking account (LegCarriesBudgetEffect;
                    // the loan leg is counted on its cash leg, CountsToCategorise); a tracking leg was left out above. A
                    // plain row on a loan takes none (TakesNoCategory).
                    && (t.TransferAccountId == null
                        ? !loans.Contains(t.AccountId)
                        : cash.Contains(t.AccountId) && loansAndTracking.Contains(t.TransferAccountId.Value))));
    }

    /// <summary>Applies <see cref="TransactionRules.CountsForAttention"/> to the given top-level rows and counts per account.</summary>
    internal static async Task<Dictionary<Guid, int>> CountAsync(AppDbContext db, IQueryable<Transaction> rows, IReadOnlyDictionary<Guid, AccountGroup> groups)
    {
        var transactions = db.Set<Transaction>();
        var loaded = await rows
            .Select(t => new
            {
                t.AccountId,
                t.TransferAccountId,
                t.NeedsApproval,
                t.CategoryId,
                t.IsIncome,
                t.IsStartingBalance,
                t.IsBalancing,
                IsSplit = transactions.Any(c => c.SplitParentId == t.Id),
                // Two scalar subqueries rather than one row: a row-valued one needs APPLY, which sqlite lacks.
                OtherLegCategoryId = transactions.Where(p => t.TransferPairId != null && p.TransferPairId == t.TransferPairId && p.Id != t.Id)
                    .Select(p => p.CategoryId).FirstOrDefault(),
                OtherLegIsIncome = transactions.Any(p => t.TransferPairId != null && p.TransferPairId == t.TransferPairId && p.Id != t.Id && p.IsIncome),
            })
            .ToListAsync();

        return loaded
            .Where(c => TransactionRules.CountsForAttention(c.NeedsApproval, new StoredCategoryFacts(
                c.CategoryId, c.IsIncome, c.IsSplit, TransactionRules.MayBeUncategorised(c.IsStartingBalance, c.IsBalancing), groups[c.AccountId],
                c.TransferAccountId is Guid otherId && groups.TryGetValue(otherId, out var otherGroup) ? otherGroup : null,
                c.OtherLegCategoryId, c.OtherLegIsIncome), cashLegCounted: true))
            .GroupBy(c => c.AccountId)
            .ToDictionary(g => g.Key, g => g.Count());
    }
}
