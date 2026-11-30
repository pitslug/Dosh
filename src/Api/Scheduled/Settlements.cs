using Budgeting.Api.Data;
using Budgeting.Api.Transactions;
using Budgeting.Engine;
using Microsoft.EntityFrameworkCore;
using BillNeed = Budgeting.Engine.Needs.BillNeed;

namespace Budgeting.Api.Scheduled;

/// <summary>A transaction that settles one occurrence of a bill or pay.</summary>
public readonly record struct SettlementLink(Guid ItemId, DateOnly Date, DateOnly ScheduledDate, long AmountCents);

/// <summary>
/// What real transactions have settled, read from their links (<c>ScheduledItemId</c>, <c>ScheduledDate</c>).
/// The engine never infers "paid" from dates or balances (SPEC 2.2); these are the facts the API hands it. Each
/// occurrence is settled or not on its own (SPEC 4.15 R1): a later one being paid never pays an earlier one.
/// </summary>
/// <remarks>
/// Which set a figure uses, and every caller names it (SPEC 4.15): a month's own figure takes
/// <see cref="SettledAtStartOf"/>; a figure compared with a balance takes <see cref="SettledAsAt"/> the last day of the
/// month the balance is for; a list of what is still to be paid takes <see cref="SettledNow"/> or <see cref="Unsettled"/>.
/// </remarks>
public sealed class Settlements
{
    private readonly ILookup<Guid, SettlementLink> _byItem;
    private readonly Dictionary<Guid, HashSet<DateOnly>> _linkedDates = [];

    private Settlements(IEnumerable<SettlementLink> links) => _byItem = links.ToLookup(l => l.ItemId);

    public static Settlements From(IEnumerable<Transaction> rows) => new(rows
        .Where(t => t.ScheduledItemId is not null && t.ScheduledDate is not null)
        .Select(t => new SettlementLink(t.ScheduledItemId!.Value, t.Date, t.ScheduledDate!.Value, t.AmountCents)));

    public static async Task<Settlements> LoadAsync(AppDbContext db) => From(
        await db.Set<Transaction>().AsNoTracking().Where(t => t.ScheduledItemId != null && t.ScheduledDate != null).ToListAsync());

    /// <summary>
    /// The dates linked by transactions dated before the month's first day: for the month's own figure, so nothing
    /// done during the month moves it (SPEC 2.2).
    /// </summary>
    public IReadOnlySet<DateOnly> SettledAtStartOf(ScheduledItem item, YearMonth month) =>
        month.First == DateOnly.MinValue ? new HashSet<DateOnly>() : SettledAsAt(item, month.First.AddDays(-1));

    /// <summary>The dates linked by transactions dated on or before <paramref name="asAt"/>.</summary>
    public IReadOnlySet<DateOnly> SettledAsAt(ScheduledItem item, DateOnly asAt) =>
        _byItem[item.Id].Where(l => l.Date <= asAt).Select(l => l.ScheduledDate).ToHashSet();

    /// <summary>Every linked date, whatever the transaction's date.</summary>
    public IReadOnlySet<DateOnly> SettledNow(ScheduledItem item) => SettledAsAt(item, DateOnly.MaxValue);

    /// <summary>True if some transaction, whatever its date, is linked to the occurrence.</summary>
    public bool IsSettled(Guid itemId, DateOnly occurrence)
    {
        if (!_linkedDates.TryGetValue(itemId, out var dates))
            _linkedDates[itemId] = dates = _byItem[itemId].Select(l => l.ScheduledDate).ToHashSet();
        return dates.Contains(occurrence);
    }

    /// <summary>
    /// The item's occurrences from the later of <paramref name="from"/> and its start date to <paramref name="to"/>
    /// that are not <see cref="IsSettled"/>, ascending; empty when that window is reversed. The one still-to-come
    /// rule: a caller asking about a pay passes a <paramref name="from"/> no earlier than today (R6); a bill's overdue
    /// entries pass its start date.
    /// </summary>
    public IReadOnlyList<DateOnly> Unsettled(ScheduledItem item, DateOnly from, DateOnly to)
    {
        var low = ScheduledRules.ClipToStart(item, from);
        if (low > to) return [];
        return ScheduleMapping.ToEngine(item).Occurrences(low, to).Where(d => !IsSettled(item.Id, d)).ToList();
    }

    /// <summary>
    /// With the set <see cref="SettledAsAt"/>, the occurrence just before the first unpaid occurrence on or after the
    /// start date; null when that first unpaid one is the first occurrence on or after the start date. A display
    /// figure only (<c>bill.paidThrough</c>): nothing is worked out from it, and later occurrences may be paid too.
    /// </summary>
    public DateOnly? PaidUpTo(ScheduledItem item, DateOnly asAt)
    {
        var settled = SettledAsAt(item, asAt);
        var schedule = ScheduleMapping.ToEngine(item);
        var firstUnpaid = new BillNeed(Money.FromCents(item.AmountCents), schedule, item.StartDate, settled).NextUnpaid();
        // Every occurrence from the start date up to the first unpaid one is settled, so the latest settled
        // occurrence before it is the one just before it.
        return settled
            .Where(d => d >= item.StartDate && (firstUnpaid is not { } f || d < f) && ScheduledRules.IsOccurrence(item, d))
            .Select(d => (DateOnly?)d)
            .Max();
    }
}
