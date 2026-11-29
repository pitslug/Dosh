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

    /// <summary>
    /// The paid-through date as it stood at the end of <paramref name="asAt"/>: the latest occurrence settled by a
    /// transaction dated on or before it, or the day before the item starts if that is later (nothing before
    /// the start is ever owed).
    /// </summary>
    public DateOnly PaidThrough(ScheduledItem item, DateOnly asAt)
    {
        var beforeStart = item.StartDate == DateOnly.MinValue ? item.StartDate : item.StartDate.AddDays(-1);
        var latest = _byItem[item.Id].Where(l => l.Date <= asAt).Select(l => (DateOnly?)l.ScheduledDate).Max();
        return latest is { } date && date > beforeStart ? date : beforeStart;
    }

    /// <summary>The paid-through date counting every link, whatever its transaction date.</summary>
    public DateOnly PaidThrough(ScheduledItem item) => PaidThrough(item, DateOnly.MaxValue);

    /// <summary>
    /// SPEC 2.2 <c>settledEarlier</c>: what transactions dated in the month paid towards occurrences dated before
    /// the month's first day. Bills are money out, so the outflow is counted as a positive amount.
    /// </summary>
    public Money SettledEarlier(Guid itemId, YearMonth month) =>
        Money.FromCents(-_byItem[itemId]
            .Where(l => month.Contains(l.Date) && l.ScheduledDate < month.First)
            .Sum(l => l.AmountCents)).ClampToZero();

    /// <summary>The latest occurrence any transaction settles, or null if none has (a bill never paid).</summary>
    public DateOnly? LatestSettled(Guid itemId) => LatestSettled(itemId, DateOnly.MaxValue);

    /// <summary>The latest occurrence settled by a transaction dated on or before <paramref name="asAt"/>, or null.</summary>
    public DateOnly? LatestSettled(Guid itemId, DateOnly asAt) =>
        _byItem[itemId].Where(l => l.Date <= asAt).Select(l => (DateOnly?)l.ScheduledDate).Max();

    /// <summary>True if some transaction is linked to this occurrence.</summary>
    public bool IsLinked(Guid itemId, DateOnly occurrence) => _byItem[itemId].Any(l => l.ScheduledDate == occurrence);
}
