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
/// One rule gives every form (docs/SPEC.md 4.28, "Account balances at a date"): the side panel asks with no date
/// (<see cref="ForAccountsAsync"/>: every row and the latest valuation, one grouped sum in SQL, so a future-dated row stays in
/// <c>balanceCents</c>); the reports pass a date (<see cref="AsAt"/>); and a loan's amount owing today, for the accounts read
/// and the loan simulator's start, is one grouped sum in SQL of its rows dated today or earlier (<see cref="OwingTodayAsync"/>,
/// the same figure <see cref="AsAt"/> gives for a loan at today).
/// </summary>
public static class AccountBalances
{
    /// <summary>
    /// The valuation that is a tracking account's value: the latest dated on or before <paramref name="onOrBefore"/> (any date
    /// when null), of several on one date the one with the greatest id, compared in memory; null when there is none.
    /// </summary>
    public static Valuation? Latest(IEnumerable<Valuation> valuations, DateOnly? onOrBefore = null) =>
        valuations.Where(v => onOrBefore is not DateOnly date || v.Date <= date)
            .OrderByDescending(v => v.Date).ThenByDescending(v => v.Id).FirstOrDefault();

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
            .ToDictionary(g => g.Key, g => Latest(g)!.AmountCents);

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

    /// <summary>
    /// What each given loan owes at the end of <paramref name="today"/>: minus the sum of its top-level rows dated today or
    /// earlier, so a future-dated row is left out; one grouped sum in SQL, one value per loan, however long its history. The loan
    /// simulator's start fills its balance with it and the accounts read gives it as <c>owingTodayCents</c> for the start's
    /// picker (docs/SPEC.md 4.27), so the two never differ. Any account that is not a loan is left out.
    /// </summary>
    public static async Task<Dictionary<Guid, long>> OwingTodayAsync(AppDbContext db, IReadOnlyCollection<Account> accounts, DateOnly today)
    {
        var loans = accounts.Where(a => a.Group == AccountGroup.Loan).Select(a => a.Id).ToList();
        if (loans.Count == 0) return [];
        var sums = (await db.Set<Transaction>().AsNoTracking()
                .Where(t => t.SplitParentId == null && t.Date <= today && loans.Contains(t.AccountId))
                .GroupBy(t => t.AccountId)
                .Select(g => new { g.Key, Cents = g.Sum(t => t.AmountCents) })
                .ToListAsync())
            .ToDictionary(s => s.Key, s => s.Cents);
        return loans.ToDictionary(id => id, id => checked(0 - sums.GetValueOrDefault(id)));
    }

    /// <summary>
    /// Balances at a date, for the reports (docs/SPEC.md 4.28): a Cash, Credit or Loan account's is the sum of its top-level rows
    /// dated on or before it, every state counted; a tracking account's is its latest valuation dated on or before it (ties: the
    /// greatest id), zero before its first, and its rows are never summed. It reads only account, date and amount of the given
    /// accounts' rows (summed per day in SQL) and the valuations, once; nothing per row, per day asked or per month.
    /// </summary>
    public sealed class AsAt
    {
        private readonly Dictionary<Guid, (DateOnly[] Days, long[] Values)> _series;

        private AsAt(Dictionary<Guid, (DateOnly[] Days, long[] Values)> series) => _series = series;

        public static async Task<AsAt> LoadAsync(AppDbContext db, IReadOnlyCollection<Account> accounts)
        {
            var summed = accounts.Where(a => a.Group != AccountGroup.Tracking).Select(a => a.Id).ToList();
            var tracking = accounts.Any(a => a.Group == AccountGroup.Tracking);
            var days = summed.Count == 0 ? [] : (await db.Set<Transaction>().AsNoTracking()
                    .Where(t => t.SplitParentId == null && summed.Contains(t.AccountId))
                    .GroupBy(t => new { t.AccountId, t.Date })
                    .Select(g => new { g.Key.AccountId, g.Key.Date, Cents = g.Sum(t => t.AmountCents) })
                    .ToListAsync())
                .Select(d => (d.AccountId, d.Date, d.Cents)).ToList();
            var valuations = tracking ? await db.Set<Valuation>().AsNoTracking().ToListAsync() : [];
            return Build(accounts, days, valuations);
        }

        /// <summary>
        /// The same balances from rows already loaded (the budget read's, for Days of cash, docs/SPEC.md 4.30): split lines are
        /// skipped here, so a split counts once, through its parent. Reads nothing.
        /// </summary>
        public static AsAt From(IReadOnlyCollection<Account> accounts, IEnumerable<Transaction> rows, IEnumerable<Valuation> valuations) =>
            Build(accounts, rows.Where(t => t.SplitParentId == null).Select(t => (t.AccountId, t.Date, t.AmountCents)), valuations);

        private static AsAt Build(IReadOnlyCollection<Account> accounts, IEnumerable<(Guid AccountId, DateOnly Date, long Cents)> rows, IEnumerable<Valuation> valuations)
        {
            var summed = accounts.Where(a => a.Group != AccountGroup.Tracking).Select(a => a.Id).ToHashSet();
            var tracking = accounts.Where(a => a.Group == AccountGroup.Tracking).Select(a => a.Id).ToHashSet();
            var series = new Dictionary<Guid, (DateOnly[], long[])>();

            foreach (var account in rows.Where(r => summed.Contains(r.AccountId)).GroupBy(r => r.AccountId))
            {
                var ordered = account.GroupBy(r => r.Date).OrderBy(g => g.Key)
                    .Select(g => (Date: g.Key, Cents: g.Aggregate(0L, (sum, r) => checked(sum + r.Cents)))).ToList();
                var values = new long[ordered.Count];
                var running = 0L;
                for (var i = 0; i < ordered.Count; i++) values[i] = running = checked(running + ordered[i].Cents);
                series[account.Key] = (ordered.Select(d => d.Date).ToArray(), values);
            }

            foreach (var account in valuations.Where(v => tracking.Contains(v.AccountId)).GroupBy(v => v.AccountId))
            {
                var byDay = account.GroupBy(v => v.Date).OrderBy(g => g.Key).Select(g => Latest(g)!).ToList();
                series[account.Key] = (byDay.Select(v => v.Date).ToArray(), byDay.Select(v => v.AmountCents).ToArray());
            }

            foreach (var account in accounts) series.TryAdd(account.Id, ([], []));
            return new AsAt(series);
        }

        /// <summary>The account's balance at the end of <paramref name="date"/>.</summary>
        public long Cents(Guid accountId, DateOnly date)
        {
            var (days, values) = _series[accountId];
            var at = Array.BinarySearch(days, date);
            if (at < 0) at = ~at - 1;
            return at < 0 ? 0 : values[at];
        }

        /// <summary>The days from <paramref name="from"/> to <paramref name="to"/> on which a row or a valuation of the account sits, ascending.</summary>
        public IEnumerable<DateOnly> DaysWithEntries(Guid accountId, DateOnly from, DateOnly to) =>
            _series[accountId].Days.Where(d => d >= from && d <= to);
    }
}
