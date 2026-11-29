using Budgeting.Api.Data;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Scheduled;

/// <summary>
/// The expected rows of an account's register (SPEC 4.4): occurrences of its active bills and pays from today to
/// <see cref="DaysAhead"/> days ahead that no real transaction has settled. Bills are negative, pays positive.
/// </summary>
public sealed class ExpectedOccurrences(AppDbContext db, TimeProvider clock)
{
    public const int DaysAhead = 31;

    public async Task<List<ExpectedView>> ForAccountAsync(Guid accountId)
    {
        var items = await db.Set<ScheduledItem>().AsNoTracking().Where(i => i.AccountId == accountId && i.IsActive).ToListAsync();
        if (items.Count == 0) return [];
        var itemIds = items.Select(i => i.Id).ToList();
        var settlements = Settlements.From(await db.Set<Transaction>().AsNoTracking()
            .Where(t => t.ScheduledItemId != null && itemIds.Contains(t.ScheduledItemId.Value)).ToListAsync());

        var today = clock.Today();
        var end = today.AddDays(DaysAhead);
        var rows = new List<ExpectedView>();
        foreach (var item in items)
        {
            var from = ScheduledRules.ClipToStart(item, today);
            if (from > end) continue;
            var paidThrough = settlements.PaidThroughNow(item);
            var signed = item.Kind == ScheduledKind.Bill ? -item.AmountCents : item.AmountCents;
            rows.AddRange(ScheduleMapping.ToEngine(item).Occurrences(from, end)
                .Where(d => d > paidThrough && !settlements.IsLinked(item.Id, d))
                .Select(d => new ExpectedView(item.Id, d, item.Name, signed, item.CategoryId, item.Kind == ScheduledKind.Bill ? "bill" : "pay")));
        }
        return rows.OrderBy(r => r.Date).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }
}
