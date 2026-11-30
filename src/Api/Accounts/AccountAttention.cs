using Budgeting.Api.Data;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Accounts;

/// <summary>
/// Each account's <c>attentionCount</c> (SPEC 4.2): its top-level rows that <see cref="TransactionRules.NeedsAttention"/>
/// says wait for the person. One query for every account, not one per account. Split lines are never read as rows
/// of their own, so a split counts once, through its parent.
/// </summary>
public static class AccountAttention
{
    public static async Task<Dictionary<Guid, int>> ForAccountsAsync(AppDbContext db)
    {
        var transactions = db.Set<Transaction>();
        var accounts = db.Set<Account>();
        // The WHERE only narrows the read to rows that could count (a row with its own category or income flag that
        // is not waiting has a category); the rule itself is TransactionRules.NeedsAttention, applied below.
        var candidates = await transactions
            .Where(t => t.SplitParentId == null && (t.NeedsApproval || (t.CategoryId == null && !t.IsIncome)))
            .Select(t => new
            {
                t.AccountId,
                t.NeedsApproval,
                t.CategoryId,
                t.IsIncome,
                t.IsStartingBalance,
                t.IsBalancing,
                IsSplit = transactions.Any(c => c.SplitParentId == t.Id),
                Group = accounts.Where(a => a.Id == t.AccountId).Select(a => a.Group).First(),
                OtherGroup = accounts.Where(a => a.Id == t.TransferAccountId).Select(a => (AccountGroup?)a.Group).FirstOrDefault(),
                // Two scalar subqueries rather than one row: a row-valued one needs APPLY, which sqlite lacks.
                OtherLegCategoryId = transactions.Where(p => t.TransferPairId != null && p.TransferPairId == t.TransferPairId && p.Id != t.Id)
                    .Select(p => p.CategoryId).FirstOrDefault(),
                OtherLegIsIncome = transactions.Any(p => t.TransferPairId != null && p.TransferPairId == t.TransferPairId && p.Id != t.Id && p.IsIncome),
            })
            .ToListAsync();

        return candidates
            .Where(c => TransactionRules.NeedsAttention(c.NeedsApproval, new StoredCategoryFacts(
                c.CategoryId, c.IsIncome, c.IsSplit, TransactionRules.MayBeUncategorised(c.IsStartingBalance, c.IsBalancing), c.Group, c.OtherGroup,
                c.OtherLegCategoryId, c.OtherLegIsIncome)))
            .GroupBy(c => c.AccountId)
            .ToDictionary(g => g.Key, g => g.Count());
    }
}
