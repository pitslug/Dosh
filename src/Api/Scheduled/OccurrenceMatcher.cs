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
/// <item>A bill matches money out of the bill's category. That includes the cash side of a transfer that carries
/// the category, which is how a loan repayment is recorded.</item>
/// <item>A pay matches money in that is income or uncategorised, on the pay's account if it has one, whose payee
/// or memo contains the pay's name (ignoring case and spacing).</item>
/// <item>The occurrence chosen is the earliest one not already settled whose due date is from
/// <see cref="DaysAfterDue"/> days before the transaction to <see cref="DaysBeforeDue"/> days after it, and never
/// before the item's start date. Earliest first means a late payment settles the overdue occurrence, not the
/// next one.</item>
/// </list>
/// Splits are never matched, and neither is a transfer that carries no category.
/// </summary>
public sealed class OccurrenceMatcher(AppDbContext db)
{
    /// <summary>Payees whose stored names this unit of work has already loaded; later changes are seen through the tracker.</summary>
    private readonly HashSet<Guid> _namesLoaded = [];

    /// <summary>A payment up to this many days before the due date can settle it.</summary>
    public const int DaysBeforeDue = 10;

    /// <summary>A payment up to this many days after the due date can settle it.</summary>
    public const int DaysAfterDue = 25;

    private List<ScheduledItem>? _items;

    /// <summary>
    /// Keeps the row's link while the row still fits its item and, if the row's date changed, the linked
    /// occurrence is still inside the window for the new date. Otherwise links it to the earliest unsettled
    /// occurrence in the window of any active item it fits, or clears the link.
    /// </summary>
    /// <param name="row">The row, as it now stands in the unit of work.</param>
    /// <param name="isSplit">True when the row is split into lines; splits never settle anything.</param>
    /// <param name="dateChanged">False when the edit kept the row's date, so a link the user chose outside the window survives.</param>
    public async Task MatchAsync(Transaction row, bool isSplit = false, bool dateChanged = true)
    {
        var items = await ItemsAsync();
        if (row.ScheduledItemId is Guid currentId
            && row.ScheduledDate is { } currentDate
            && items.FirstOrDefault(i => i.Id == currentId) is { } current
            && Fits(row, current, isSplit)
            && (!dateChanged || InWindow(row.Date, currentDate)))
            return;

        row.ScheduledItemId = null;
        row.ScheduledDate = null;

        (ScheduledItem Item, DateOnly Date)? best = null;
        foreach (var item in items.Where(i => i.IsActive))
        {
            if (!Fits(row, item, isSplit) || !await NameMatchesAsync(row, item)) continue;
            if (await EarliestUnsettledAsync(row, item) is not { } date) continue;
            if (best is null || date < best.Value.Date) best = (item, date);
        }
        if (best is { } chosen)
        {
            row.ScheduledItemId = chosen.Item.Id;
            row.ScheduledDate = chosen.Date;
        }
    }

    /// <summary>
    /// Links the row to an occurrence the user chose. The row must fit the item as an automatic match would (the
    /// pay-name test aside), the date must be an occurrence on or after the item's start, and no other
    /// transaction may already settle that occurrence.
    /// </summary>
    public async Task LinkAsync(Transaction row, Guid itemId, DateOnly date, bool isSplit)
    {
        var item = (await ItemsAsync()).FirstOrDefault(i => i.Id == itemId)
            ?? throw ApiProblem.BadInput($"There is no scheduled item with id {itemId}.");
        if (isSplit || row.IsStartingBalance || (row.IsTransfer && (item.Kind == ScheduledKind.Pay || row.CategoryId is null)))
            throw ApiProblem.BadInput("A split, a starting balance or a transfer with no category cannot settle a bill or pay.");
        switch (await CheckLinkAsync(row, item, date, isSplit, keepsEarlier: false))
        {
            case LinkProblem.DoesNotFit:
                throw ApiProblem.BadInput(item.Kind == ScheduledKind.Bill
                    ? $"Only money out of {item.Name}'s category can settle it."
                    : $"Only income or uncategorised money in{(item.AccountId is null ? "" : " on its account")} can settle {item.Name}.");
            case LinkProblem.NotAnOccurrence:
                throw ApiProblem.BadInput($"{item.Name} is not due on {date:yyyy-MM-dd}. Choose one of its occurrences on or after {item.StartDate:yyyy-MM-dd}.");
            case LinkProblem.Taken:
                throw ApiProblem.Conflict($"Another transaction already settles {item.Name} due {date:yyyy-MM-dd}. Unlink it first.");
        }
        row.ScheduledItemId = itemId;
        row.ScheduledDate = date;
    }

    /// <summary>
    /// Sets the link an undo or redo puts back (docs/SPEC.md 4.14); the only code undo uses to set a link. A row whose target
    /// has no link ends with none and is not matched (the person may have unlinked it on purpose). A target link is kept
    /// only if the one check made before any link passes (<see cref="CheckLinkAsync"/>, keeping a link to an occurrence
    /// before the start date as 4.9 keeps one); otherwise the row is matched as an edited row is. The caller clears the
    /// links of every row it restores first, so a row it restores later never finds an occurrence held by one it moved.
    /// </summary>
    public async Task RestoreAsync(Transaction row, Guid? itemId, DateOnly? date, bool isSplit)
    {
        row.ScheduledItemId = null;
        row.ScheduledDate = null;
        if (itemId is not Guid id || date is not DateOnly on) return;
        if ((await ItemsAsync()).FirstOrDefault(i => i.Id == id) is { } item
            && await CheckLinkAsync(row, item, on, isSplit, keepsEarlier: true) == LinkProblem.None)
        {
            row.ScheduledItemId = id;
            row.ScheduledDate = on;
            return;
        }
        await MatchAsync(row, isSplit, dateChanged: true);
    }

    private enum LinkProblem { None, DoesNotFit, NotAnOccurrence, Taken }

    /// <summary>
    /// The one check made before a row is linked to an occurrence, by hand or by a restore: the row fits the item, the date
    /// is one of its occurrences on or after its start date (or, when <paramref name="keepsEarlier"/>, a date before the start
    /// date, as a kept link may be), and no other row, stored or in this unit of work, settles that occurrence.
    /// </summary>
    private async Task<LinkProblem> CheckLinkAsync(Transaction row, ScheduledItem item, DateOnly date, bool isSplit, bool keepsEarlier)
    {
        if (!Fits(row, item, isSplit)) return LinkProblem.DoesNotFit;
        if (!ScheduledRules.IsLinkableDate(item, date, keepsEarlier)) return LinkProblem.NotAnOccurrence;
        if ((await LinkedDatesAsync(item.Id, row)).Contains(date)) return LinkProblem.Taken;
        return LinkProblem.None;
    }

    /// <summary>
    /// Whether the row has the shape that can settle the item: a bill takes money out of its category; a pay takes
    /// money in that is income or uncategorised, on the pay's account if it has one. Splits, split lines and
    /// starting balances never settle anything. A transfer settles a bill only through the leg that carries the
    /// bill's category (only the cash side of a transfer with a loan or tracking account carries one, so a loan
    /// repayment settles the loan's bill); a transfer never settles a pay.
    /// </summary>
    public static bool Fits(Transaction row, ScheduledItem item, bool isSplit = false)
    {
        if (isSplit || row.IsStartingBalance || row.SplitParentId is not null) return false;
        if (item.Kind == ScheduledKind.Bill) return row.AmountCents < 0 && row.CategoryId is not null && row.CategoryId == item.CategoryId;
        if (row.IsTransfer || row.AmountCents <= 0 || !(row.IsIncome || row.CategoryId is null)) return false;
        return item.AccountId is not Guid accountId || accountId == row.AccountId;
    }

    /// <summary>True if the transaction date is in the due date's window: <see cref="DaysBeforeDue"/> days before to <see cref="DaysAfterDue"/> days after.</summary>
    public static bool InWindow(DateOnly transactionDate, DateOnly dueDate) =>
        transactionDate >= dueDate.AddDays(-DaysBeforeDue) && transactionDate <= dueDate.AddDays(DaysAfterDue);

    /// <summary>
    /// Automatic matching of a pay also needs the pay's name in the memo or in one of the payee's names: the name shown or
    /// any other name it answers to (SPEC 4.12), so a merged-away name still matches. A bill needs nothing more.
    /// </summary>
    private async Task<bool> NameMatchesAsync(Transaction row, ScheduledItem item)
    {
        if (item.Kind == ScheduledKind.Bill) return true;
        var name = Payee.Normalise(item.Name);
        if (name.Length == 0) return false;
        if (Payee.Normalise(row.Memo).Contains(name, StringComparison.Ordinal)) return true;
        if (row.PayeeId is not Guid payeeId) return false;
        return (await PayeeNamesAsync(payeeId)).Any(n => n.Contains(name, StringComparison.Ordinal));
    }

    /// <summary>Every normalised name of a payee as the unit of work now stands: stored, added or moved here, not removed.</summary>
    private async Task<HashSet<string>> PayeeNamesAsync(Guid payeeId)
    {
        // Loaded once per payee: the names are tracked from then on, so rows added or moved here are seen without asking again.
        if (_namesLoaded.Add(payeeId)) await db.Set<PayeeName>().Where(n => n.PayeeId == payeeId).LoadAsync();
        var names = db.Set<PayeeName>().Local
            .Where(n => n.PayeeId == payeeId && db.Entry(n).State != EntityState.Deleted)
            .Select(n => n.NormalisedName)
            .ToHashSet(StringComparer.Ordinal);
        if (await db.Set<Payee>().FindAsync(payeeId) is { } payee) names.Add(Payee.Normalise(payee.Name));
        return names;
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
