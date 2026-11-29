using Budgeting.Api.Accounts;
using Budgeting.Api.Data;
using Budgeting.Api.Payees;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Scheduled;

/// <summary>
/// Links a real transaction to the bill or pay occurrence it settles, by setting <c>ScheduledItemId</c> and
/// <c>ScheduledDate</c>. Changes the row in the unit of work only; the caller's single SaveChanges stores it.
/// <list type="bullet">
/// <item>A bill matches money out of the bill's category.</item>
/// <item>A pay matches money in that is income or uncategorised, on the pay's account if it has one, whose payee
/// or memo contains the pay's name (ignoring case and spacing).</item>
/// <item>The occurrence chosen is the earliest one not already settled whose due date is from
/// <see cref="DaysAfterDue"/> days before the transaction to <see cref="DaysBeforeDue"/> days after it, and never
/// before the item's start date. Earliest first means a late payment settles the overdue occurrence, not the
/// next one.</item>
/// </list>
/// Splits and transfers are never matched.
/// </summary>
public sealed class OccurrenceMatcher(AppDbContext db)
{
    /// <summary>A payment up to this many days before the due date can settle it.</summary>
    public const int DaysBeforeDue = 10;

    /// <summary>A payment up to this many days after the due date can settle it.</summary>
    public const int DaysAfterDue = 25;

    private List<ScheduledItem>? _items;

    /// <summary>
    /// Keeps the row's link if it still fits its item; otherwise links it to the earliest unsettled occurrence in
    /// the window of any active item it fits, or clears the link.
    /// </summary>
    public async Task MatchAsync(Transaction row, bool isSplit = false)
    {
        var items = await ItemsAsync();
        if (row.ScheduledItemId is Guid currentId
            && items.FirstOrDefault(i => i.Id == currentId) is { } current
            && await FitsAsync(row, current, isSplit))
            return;

        row.ScheduledItemId = null;
        row.ScheduledDate = null;

        (ScheduledItem Item, DateOnly Date)? best = null;
        foreach (var item in items.Where(i => i.IsActive))
        {
            if (!await FitsAsync(row, item, isSplit)) continue;
            if (await EarliestUnsettledAsync(row, item) is not { } date) continue;
            if (best is null || date < best.Value.Date) best = (item, date);
        }
        if (best is { } chosen)
        {
            row.ScheduledItemId = chosen.Item.Id;
            row.ScheduledDate = chosen.Date;
        }
    }

    /// <summary>Links the row to an occurrence the user chose. The date must be an occurrence on or after the item's start.</summary>
    public async Task LinkAsync(Transaction row, Guid itemId, DateOnly date, bool isSplit)
    {
        var item = (await ItemsAsync()).FirstOrDefault(i => i.Id == itemId)
            ?? throw ApiProblem.BadInput($"There is no scheduled item with id {itemId}.");
        if (row.IsTransfer || isSplit || row.IsStartingBalance)
            throw ApiProblem.BadInput("A transfer, a split or a starting balance cannot settle a bill or pay.");
        if (date < item.StartDate || !ScheduleMapping.ToEngine(item).Occurrences(date, date).Any())
            throw ApiProblem.BadInput($"{item.Name} is not due on {date:yyyy-MM-dd}. Choose one of its occurrences on or after {item.StartDate:yyyy-MM-dd}.");
        row.ScheduledItemId = itemId;
        row.ScheduledDate = date;
    }

    private async Task<bool> FitsAsync(Transaction row, ScheduledItem item, bool isSplit)
    {
        if (row.IsTransfer || isSplit || row.IsStartingBalance || row.SplitParentId is not null) return false;
        if (item.Kind == ScheduledKind.Bill) return row.AmountCents < 0 && row.CategoryId is not null && row.CategoryId == item.CategoryId;

        if (row.AmountCents <= 0 || !(row.IsIncome || row.CategoryId is null)) return false;
        if (item.AccountId is Guid accountId && accountId != row.AccountId) return false;
        var name = Payee.Normalise(item.Name);
        if (name.Length == 0) return false;
        var payee = row.PayeeId is Guid payeeId ? (await db.Set<Payee>().FindAsync(payeeId))?.Name : null;
        return (payee is not null && Payee.Normalise(payee).Contains(name, StringComparison.Ordinal))
            || Payee.Normalise(row.Memo).Contains(name, StringComparison.Ordinal);
    }

    private async Task<DateOnly?> EarliestUnsettledAsync(Transaction row, ScheduledItem item)
    {
        var from = ScheduledRules.ClipToStart(item, row.Date.AddDays(-DaysAfterDue));
        var to = row.Date.AddDays(DaysBeforeDue);
        if (to < from) return null;
        var linked = await LinkedDatesAsync(item.Id, row);
        foreach (var date in ScheduleMapping.ToEngine(item).Occurrences(from, to))
            if (!linked.Contains(date)) return date;
        return null;
    }

    /// <summary>
    /// Occurrences other transactions already settle, including links made earlier in this unit of work (an
    /// import batch), so two rows never settle the same occurrence automatically.
    /// </summary>
    private async Task<HashSet<DateOnly>> LinkedDatesAsync(Guid itemId, Transaction except)
    {
        // A tracking query returns rows already in the unit of work as they stand now, not as stored.
        var stored = await db.Set<Transaction>().Where(t => t.ScheduledItemId == itemId).ToListAsync();
        return stored.Concat(db.Set<Transaction>().Local)
            .Where(t => !ReferenceEquals(t, except) && t.ScheduledItemId == itemId && t.ScheduledDate is not null)
            .Where(t => db.Entry(t).State != EntityState.Deleted)
            .Select(t => t.ScheduledDate!.Value)
            .ToHashSet();
    }

    private async Task<List<ScheduledItem>> ItemsAsync() =>
        _items ??= await db.Set<ScheduledItem>().AsNoTracking().ToListAsync();
}
