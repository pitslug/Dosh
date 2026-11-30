using System.Globalization;
using Budgeting.Api.Accounts;
using Budgeting.Api.Categories;
using Budgeting.Api.Data;
using Budgeting.Api.Payees;
using Budgeting.Api.Scheduled;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Transactions;

/// <summary>Reads an account's register.</summary>
public sealed class TransactionQueries(AppDbContext db, ExpectedOccurrences expected)
{
    public async Task<TransactionList> ListAsync(Guid accountId, string? from, string? to, bool? includeReconciled)
    {
        if (!await db.Set<Account>().AnyAsync(a => a.Id == accountId))
            throw ApiProblem.NotFound($"There is no account with id {accountId}.");
        var fromDate = ParseDate(from, "from");
        var toDate = ParseDate(to, "to");

        var shown = (await RegisterAsync(accountId))
            .Where(v => fromDate is null || v.Date >= fromDate)
            .Where(v => toDate is null || v.Date <= toDate)
            .Where(v => includeReconciled != false || v.State != TransactionState.Reconciled)
            .ToList();
        return new TransactionList(shown, await expected.ForAccountAsync(accountId));
    }

    public async Task<TransactionView> GetAsync(Guid id)
    {
        var row = await db.Set<Transaction>().FindAsync(id) ?? throw ApiProblem.NotFound($"There is no transaction with id {id}.");
        return (await RegisterAsync(row.AccountId)).First(v => v.Id == id);
    }

    /// <summary>
    /// Every row on the account, split lines folded into their parent, in register order with its running
    /// balance. The running balance is worked out over every row before any filter, so it is always the true
    /// account balance whatever the filter hides.
    /// </summary>
    private async Task<List<TransactionView>> RegisterAsync(Guid accountId)
    {
        var rows = await db.Set<Transaction>().Where(t => t.AccountId == accountId).ToListAsync();
        var linesByParent = rows.Where(t => t.SplitParentId is not null).ToLookup(t => t.SplitParentId!.Value);
        var ordered = RegisterOrder.Sort(rows.Where(t => t.SplitParentId is null));
        var running = RegisterOrder.RunningBalances(ordered);

        // What the category rule needs, read once for the whole register: every account's group, and the other leg
        // of each transfer on this account (its category or income counts for a leg with a budget effect).
        var groups = await db.Set<Account>().ToDictionaryAsync(a => a.Id, a => a.Group);
        var pairIds = ordered.Where(t => t.TransferPairId is not null).Select(t => t.TransferPairId!.Value).Distinct().ToList();
        var otherLegs = pairIds.Count == 0
            ? new Dictionary<Guid, Transaction>()
            : (await db.Set<Transaction>().AsNoTracking().Where(t => t.AccountId != accountId && t.TransferPairId != null && pairIds.Contains(t.TransferPairId.Value)).ToListAsync())
                .GroupBy(t => t.TransferPairId!.Value).ToDictionary(g => g.Key, g => g.First());
        StoredCategoryFacts Facts(Transaction t)
        {
            var other = t.TransferPairId is Guid pairId ? otherLegs.GetValueOrDefault(pairId) : null;
            return new StoredCategoryFacts(
                t.CategoryId, t.IsIncome, linesByParent[t.Id].Any(), TransactionRules.MayBeUncategorised(t), groups[t.AccountId],
                t.TransferAccountId is Guid otherId && groups.TryGetValue(otherId, out var otherGroup) ? otherGroup : null, other?.CategoryId, other?.IsIncome ?? false);
        }

        // Household-sized lists: loading every name is simpler and cheaper than one query per row.
        var payeeNames = await db.Set<Payee>().ToDictionaryAsync(p => p.Id, p => p.Name);
        var categoryNames = await db.Set<Category>().ToDictionaryAsync(c => c.Id, c => c.Name);
        string? PayeeName(Guid? id) => id is Guid key ? payeeNames.GetValueOrDefault(key) : null;
        string? CategoryName(Guid? id) => id is Guid key ? categoryNames.GetValueOrDefault(key) : null;
        var scheduledAmounts = await db.Set<ScheduledItem>().ToDictionaryAsync(s => s.Id, s => s.AmountCents);
        long? ExpectedAmount(Transaction t) => t.ScheduledItemId is Guid key && scheduledAmounts.TryGetValue(key, out var amount)
            ? (t.AmountCents < 0 ? -amount : amount)
            : null;

        return ordered.Select((t, i) => new TransactionView(
            t.Id, t.BudgetId, t.AccountId, t.Date, t.AmountCents, t.PayeeId, PayeeName(t.PayeeId), t.CategoryId, CategoryName(t.CategoryId),
            t.Memo, t.State, t.NeedsApproval, TransactionRules.NeedsAttention(t.NeedsApproval, Facts(t)), TransactionRules.NeedsCategory(Facts(t)), t.IsIncome, t.IsStartingBalance, t.TransferAccountId,
            linesByParent[t.Id].OrderBy(l => l.CreatedAt).ThenBy(l => l.Id).Select(l => new SplitView(l.Id, l.CategoryId, CategoryName(l.CategoryId), l.AmountCents, l.Memo)).ToList(),
            running[i], t.ScheduledItemId, t.ScheduledDate, ExpectedAmount(t))).ToList();
    }

    private static DateOnly? ParseDate(string? text, string name)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        return DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date
            : throw ApiProblem.BadInput($"{name} must be a date written yyyy-MM-dd.");
    }
}
