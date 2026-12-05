using Budgeting.Api.Data;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Accounts;

/// <summary>What the attention count needs to know of every account: its group and whether it is closed.</summary>
internal readonly record struct AttentionAccount(AccountGroup Group, bool IsClosed);

/// <summary>
/// Each account's <c>attentionCount</c> (SPEC 4.2): its top-level rows that <see cref="TransactionRules.CountsForAttention"/>
/// counts as waiting for the person, so an uncategorised transfer between cash and a loan counts once, on its cash leg. One query for all the accounts asked about, not one per account. Split lines are never
/// read as rows of their own, so a split counts once, through its parent.
/// </summary>
public static class AccountAttention
{
    public static async Task<Dictionary<Guid, int>> ForAccountsAsync(AppDbContext db, IReadOnlyCollection<Account> accounts)
    {
        var all = await db.Set<Account>().ToDictionaryAsync(a => a.Id, a => new AttentionAccount(a.Group, a.IsClosed));
        return await CountAsync(db, Candidates(db, all, accounts.Select(a => a.Id).ToList()), all);
    }

    /// <summary>
    /// The top-level rows of these accounts that could count. Only narrows the read: <see cref="CountAsync"/> applies
    /// the rule, and every row this leaves out is one <see cref="TransactionRules.StoredRowHasCategory"/> says has a
    /// category or takes none (<see cref="TransactionRules.TakesNoCategory"/>: anything on a tracking account, which
    /// never counts, and a plain row <see cref="TransactionRules.PlainRowTakesNoCategory"/> exempts), or the loan leg of a transfer with an open cash account, which is counted
    /// on its cash leg (<see cref="TransactionRules.CountedOnItsCashLeg"/>). A row waiting for approval is always read, and so is
    /// a transfer leg that may be lone (<see cref="TransferLegs.IsLone"/>), judged as the plain row it is.
    /// </summary>
    internal static IQueryable<Transaction> Candidates(AppDbContext db, IReadOnlyDictionary<Guid, AttentionAccount> accounts, IReadOnlyCollection<Guid> accountIds)
    {
        List<Guid> Of(Func<AttentionAccount, bool> wanted) => accounts.Where(a => wanted(a.Value)).Select(a => a.Key).ToList();
        var ids = accountIds.Where(id => accounts.TryGetValue(id, out var account) && account.Group != AccountGroup.Tracking).ToList();
        var cash = Of(a => a.Group == AccountGroup.Cash);
        var closedCash = Of(a => a.Group == AccountGroup.Cash && a.IsClosed);
        var loans = Of(a => a.Group == AccountGroup.Loan);
        var plainRowsTakeNone = Of(a => TransactionRules.PlainRowTakesNoCategory(a.Group));
        var loansAndTracking = Of(a => a.Group is AccountGroup.Loan or AccountGroup.Tracking);
        var transactions = db.Set<Transaction>();
        return transactions
            .Where(t => t.SplitParentId == null && ids.Contains(t.AccountId))
            .Where(t => t.NeedsApproval
                || (t.CategoryId == null && !t.IsIncome
                    // MayBeUncategorised: starting balances and balancing rows.
                    && !t.IsStartingBalance && !t.IsBalancing
                    // A split has a category: its lines each carry one.
                    && !transactions.Any(c => c.SplitParentId == t.Id)
                    // A transfer needs one only between cash and a loan or tracking account (LegCarriesBudgetEffect either
                    // way round); a tracking leg was left out above. It is counted on its cash leg, and on its loan leg only
                    // while the cash account is closed (CountedOnItsCashLeg). A plain row takes none where PlainRowTakesNoCategory says.
                    && (t.TransferAccountId == null
                        ? !plainRowsTakeNone.Contains(t.AccountId)
                        : (cash.Contains(t.AccountId) && loansAndTracking.Contains(t.TransferAccountId.Value))
                            || (loans.Contains(t.AccountId) && closedCash.Contains(t.TransferAccountId.Value))
                            // A lone leg (TransferLegs.IsLone) is judged as the plain row it is: read, on an account whose plain
                            // rows need a category, when it has no pair id, when no row sharing its pair id mirrors it, or when two
                            // or more rows share it (a mirroring partner and a third); CountAsync makes the exact judgement.
                            || (!plainRowsTakeNone.Contains(t.AccountId)
                                && (t.TransferPairId == null
                                    || !transactions.Any(p => p.TransferPairId == t.TransferPairId && p.Id != t.Id && p.AccountId == t.TransferAccountId
                                        && p.TransferAccountId == t.AccountId && p.Date == t.Date && p.AmountCents == -t.AmountCents)
                                    || transactions.Any(p => p.TransferPairId == t.TransferPairId && p.Id != t.Id && p.SplitParentId == null
                                        && transactions.Any(q => q.TransferPairId == t.TransferPairId && q.Id != t.Id && q.Id != p.Id && q.SplitParentId == null)))))));
    }

    /// <summary>Applies <see cref="TransactionRules.CountsForAttention"/> to the given top-level rows and counts per account.</summary>
    internal static async Task<Dictionary<Guid, int>> CountAsync(AppDbContext db, IQueryable<Transaction> rows, IReadOnlyDictionary<Guid, AttentionAccount> accounts)
    {
        var transactions = db.Set<Transaction>();
        var loaded = await rows
            .Select(t => new
            {
                Row = new Transaction
                {
                    Id = t.Id, AccountId = t.AccountId, Date = t.Date, AmountCents = t.AmountCents, TransferAccountId = t.TransferAccountId,
                    TransferPairId = t.TransferPairId, CategoryId = t.CategoryId, IsIncome = t.IsIncome, IsStartingBalance = t.IsStartingBalance,
                },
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

        // Every top-level row sharing a read transfer leg's pair id, for the one rule on lone legs (TransferLegs.IsLone).
        var pairIds = loaded.Where(c => c.Row.TransferPairId is not null).Select(c => c.Row.TransferPairId!.Value).Distinct().ToList();
        var sharing = pairIds.Count == 0 ? Enumerable.Empty<Transaction>().ToLookup(t => Guid.Empty)
            : (await transactions.AsNoTracking().Where(t => t.SplitParentId == null && t.TransferPairId != null && pairIds.Contains(t.TransferPairId.Value)).ToListAsync())
                .ToLookup(t => t.TransferPairId!.Value);

        return loaded
            .Where(c =>
            {
                var other = c.TransferAccountId is Guid otherId && accounts.TryGetValue(otherId, out var found) ? found : (AttentionAccount?)null;
                var lone = TransferLegs.IsLone(c.Row, c.Row.TransferPairId is Guid pair ? sharing[pair] : []);
                return TransactionRules.CountsForAttention(c.NeedsApproval, new StoredCategoryFacts(
                    c.CategoryId, c.IsIncome, c.IsSplit, TransactionRules.MayBeUncategorised(c.IsStartingBalance, c.IsBalancing), accounts[c.AccountId].Group,
                    other?.Group, c.OtherLegCategoryId, c.OtherLegIsIncome, other?.IsClosed ?? false, lone));
            })
            .GroupBy(c => c.AccountId)
            .ToDictionary(g => g.Key, g => g.Count());
    }
}
