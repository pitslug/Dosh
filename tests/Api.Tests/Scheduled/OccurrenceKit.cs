using System.Text.Json;
using Budgeting.Api.Scheduled;
using Budgeting.Api.Tests.Budget;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Scheduled;

/// <summary>Small helpers for the per-occurrence tests (SPEC 4.15).</summary>
internal static class OccurrenceKit
{
    /// <summary>The occurrence a row settles, or null.</summary>
    public static async Task<string?> LinkOf(this FixedDateApp app, Guid accountId, Guid rowId)
    {
        var row = await app.Api.Transaction(accountId, rowId);
        return row.GetProperty("scheduledDate").ValueKind == JsonValueKind.Null ? null : row.Str("scheduledDate");
    }

    /// <summary>Money out of a category, as a hand-entered payment.</summary>
    public static async Task<Guid> Payment(this FixedDateApp app, Guid accountId, Guid categoryId, string date, long cents, string? memo = null) =>
        (await app.Api.CreateTransaction(new { accountId, date, amountCents = -cents, categoryId, memo })).Id();

    /// <summary>Income into an account, as a hand-entered deposit.</summary>
    public static async Task<Guid> Deposit(this FixedDateApp app, Guid accountId, string date, long cents, string? payeeName = null, string? memo = null) =>
        (await app.Api.CreateTransaction(new { accountId, date, amountCents = cents, payeeName, memo, isIncome = true })).Id();

    /// <summary>A pay on a schedule; with no account it may arrive in any cash account.</summary>
    public static async Task<Guid> Pay(this FixedDateApp app, string name, long cents, string startDate, object schedule, Guid? accountId = null) =>
        (await app.CreateScheduled(new { kind = "pay", name, amountCents = cents, accountId, startDate, schedule })).Id();

    public static object MonthlyOn(int day) => new { pattern = "monthlyOnDay", dayOfMonth = day };

    public static object EveryWeeks(string anchor, int n) => new { pattern = "everyNWeeks", anchor, everyN = n };

    /// <summary>Sets a link straight in the database, as a link made before 1 December 2026 or by an older rule stands.</summary>
    public static Task StoreLink(this FixedDateApp app, Guid rowId, Guid? itemId, string? date) => app.WithDbAsync(async db =>
    {
        var row = await db.Set<Transaction>().SingleAsync(t => t.Id == rowId);
        row.ScheduledItemId = itemId;
        row.ScheduledDate = date is null ? null : DateOnly.Parse(date, System.Globalization.CultureInfo.InvariantCulture);
        await db.SaveChangesAsync();
    });

    /// <summary>How many of the item's occurrences on or after its start date are settled: distinct linked dates that are occurrences.</summary>
    public static async Task<int> SettledCount(this FixedDateApp app, Guid itemId)
    {
        var count = 0;
        await app.WithDbAsync(async db =>
        {
            var item = await db.Set<ScheduledItem>().AsNoTracking().SingleAsync(i => i.Id == itemId);
            var dates = await db.Set<Transaction>().AsNoTracking().Where(t => t.ScheduledItemId == itemId && t.ScheduledDate != null)
                .Select(t => t.ScheduledDate!.Value).ToListAsync();
            count = dates.Distinct().Count(d => ScheduledRules.IsOccurrence(item, d));
        });
        return count;
    }

    /// <summary>The scheduled item as listed.</summary>
    public static async Task<JsonElement> Item(this FixedDateApp app, Guid id) =>
        (await app.Api.Get("/api/scheduled-items")).EnumerateArray().Single(i => i.Id() == id);

    /// <summary>The coming-up entries for one item.</summary>
    public static async Task<List<JsonElement>> ComingUpFor(this FixedDateApp app, string month, Guid itemId) =>
        (await app.Month(month)).GetProperty("comingUp").EnumerateArray()
            .Where(e => e.GetProperty("scheduledItemId").GetGuid() == itemId).ToList();
}
