using Budgeting.Api.Data;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Accounts;

/// <summary>Cleared + to approve + not cleared = balance (docs/SPEC.md 4.20).</summary>
public readonly record struct AccountTotals(long BalanceCents, long ClearedBalanceCents, long ToApproveCents, bool HasTransactions)
{
    public long NotClearedCents => BalanceCents - ClearedBalanceCents - ToApproveCents;
}

/// <summary>
/// Balances are always summed from transactions; nothing stores one. Only rows with no SplitParentId are
/// summed, so a split counts once, through its parent. Tracking accounts report their latest valuation.
/// </summary>
public static class AccountBalances
{
    public static async Task<Dictionary<Guid, AccountTotals>> ForAccountsAsync(AppDbContext db, IReadOnlyCollection<Account> accounts)
    {
        var sums = await db.Set<Transaction>()
            .Where(t => t.SplitParentId == null)
            .GroupBy(t => t.AccountId)
            .Select(g => new
            {
                AccountId = g.Key,
                Balance = g.Sum(t => t.AmountCents),
                Cleared = g.Sum(t => t.State == TransactionState.Uncleared ? 0 : t.AmountCents),
                ToApprove = g.Sum(t => t.NeedsApproval ? t.AmountCents : 0),
            })
            .ToDictionaryAsync(s => s.AccountId);

        var latestValuations = (await db.Set<Valuation>().ToListAsync())
            .GroupBy(v => v.AccountId)
            .ToDictionary(g => g.Key, g => g.MaxBy(v => v.Date)!.AmountCents);

        var totals = new Dictionary<Guid, AccountTotals>();
        foreach (var account in accounts)
        {
            var sum = sums.GetValueOrDefault(account.Id);
            var hasTransactions = sum is not null;
            if (account.Group == AccountGroup.Tracking)
            {
                var value = latestValuations.GetValueOrDefault(account.Id);
                totals[account.Id] = new AccountTotals(value, value, 0, hasTransactions);
            }
            else
            {
                totals[account.Id] = new AccountTotals(sum?.Balance ?? 0, sum?.Cleared ?? 0, sum?.ToApprove ?? 0, hasTransactions);
            }
        }
        return totals;
    }

    public static async Task<AccountTotals> ForAccountAsync(AppDbContext db, Account account) =>
        (await ForAccountsAsync(db, [account]))[account.Id];
}
