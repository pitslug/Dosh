using Budgeting.Api.Data;
using Budgeting.Api.Transactions;
using Budgeting.Engine;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Scheduled;

/// <summary>A transaction that settles one occurrence of a bill or pay.</summary>
public readonly record struct SettlementLink(Guid ItemId, DateOnly Date, DateOnly ScheduledDate, long AmountCents);

/// <summary>
/// What real transactions have settled, read from their links (<c>ScheduledItemId</c>, <c>ScheduledDate</c>).
/// The engine never infers "paid" from dates or balances (SPEC 2.2); these are the facts the API hands it.
/// </summary>
public sealed class Settlements
{
    private readonly ILookup<Guid, SettlementLink> _byItem;

    private Settlements(IEnumerable<SettlementLink> links) => _byItem = links.ToLookup(l => l.ItemId);

    public static Settlements From(IEnumerable<Transaction> rows) => new(rows
        .Where(t => t.ScheduledItemId is not null && t.ScheduledDate is not null)
        .Select(t => new SettlementLink(t.ScheduledItemId!.Value, t.Date, t.ScheduledDate!.Value, t.AmountCents)));

    public static async Task<Settlements> LoadAsync(AppDbContext db) => From(
        await db.Set<Transaction>().AsNoTracking().Where(t => t.ScheduledItemId != null && t.ScheduledDate != null).ToListAsync());

    // Two paid-through dates are used, and every caller names which (SPEC 2.2):
    // - PaidThroughAtStartOf: for a month's own figure (Needed for the month, Underfunded). Only transactions dated
    //   before the month began count, so nothing done during the month moves that month's figure.
    // - PaidThroughAsAt / PaidThroughNow: for what is still to come (Week, Fortnight and Year Now figures, next due,
    //   expected rows, runway, funded ahead).

    /// <summary>
    /// The paid-through date a month's own bill figure uses: the latest occurrence settled by a transaction dated
    /// before the month's first day, or the day before the item starts if that is later.
    /// </summary>
    public DateOnly PaidThroughAtStartOf(ScheduledItem item, YearMonth month) =>
        PaidThroughAsAt(item, month.First.AddDays(-1));

    /// <summary>
    /// The paid-through date as it stood at the end of <paramref name="asAt"/>: the latest occurrence settled by a
    /// transaction dated on or before it, or the day before the item starts if that is later (nothing before
    /// the start is ever owed).
    /// </summary>
    public DateOnly PaidThroughAsAt(ScheduledItem item, DateOnly asAt)
    {
        var beforeStart = item.StartDate == DateOnly.MinValue ? item.StartDate : item.StartDate.AddDays(-1);
        var latest = _byItem[item.Id].Where(l => l.Date <= asAt).Select(l => (DateOnly?)l.ScheduledDate).Max();
        return latest is { } date && date > beforeStart ? date : beforeStart;
    }

    /// <summary>The paid-through date as it stands now, counting every link whatever its transaction date.</summary>
    public DateOnly PaidThroughNow(ScheduledItem item) => PaidThroughAsAt(item, DateOnly.MaxValue);

    /// <summary>The latest occurrence any transaction settles, or null if none has (a bill never paid).</summary>
    public DateOnly? LatestSettled(Guid itemId) => LatestSettled(itemId, DateOnly.MaxValue);

    /// <summary>The latest occurrence settled by a transaction dated on or before <paramref name="asAt"/>, or null.</summary>
    public DateOnly? LatestSettled(Guid itemId, DateOnly asAt) =>
        _byItem[itemId].Where(l => l.Date <= asAt).Select(l => (DateOnly?)l.ScheduledDate).Max();

    /// <summary>True if some transaction is linked to this occurrence.</summary>
    public bool IsLinked(Guid itemId, DateOnly occurrence) => _byItem[itemId].Any(l => l.ScheduledDate == occurrence);
}
