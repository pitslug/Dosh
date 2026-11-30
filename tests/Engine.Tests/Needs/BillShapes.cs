using Budgeting.Engine.Needs;
using Budgeting.Engine.Scheduling;

namespace Budgeting.Engine.Tests.Needs;

/// <summary>
/// A bill used to take one paid-through date. Each occurrence is now settled on its own (SPEC 4.15), and when the
/// settled set is an unbroken run every figure must equal what the paid-through form gave. A paid-through date
/// stands for two settled sets, and tests written against it run through both.
/// </summary>
internal static class BillShapes
{
    /// <summary>
    /// Owed from the day after <paramref name="paidThrough"/> with nothing settled; and owed from the earlier
    /// <paramref name="start"/> with every occurrence from it to <paramref name="paidThrough"/> settled.
    /// </summary>
    public static BillNeed[] PaidThrough(Money amount, Schedule schedule, DateOnly paidThrough, DateOnly start)
    {
        Assert.True(start <= paidThrough.AddDays(1), "The earlier start must be on or before the day after paid-through.");
        var run = start <= paidThrough ? schedule.Occurrences(start, paidThrough).ToList() : [];
        return [new BillNeed(amount, schedule, paidThrough.AddDays(1), []), new BillNeed(amount, schedule, start, run)];
    }
}
