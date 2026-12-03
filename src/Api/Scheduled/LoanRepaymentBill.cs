using Budgeting.Api.Accounts;
using Budgeting.Api.Categories;
using Budgeting.Api.Data;
using Budgeting.Engine.Scheduling;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Scheduled;

/// <summary>
/// A loan's repayment is a need by a date (a bill in code) on the loan's payment category, made from the loan's terms
/// (brief 5.6) and created top up, so the minimum repayment shows as Needed without the owner setting anything. It is
/// never matched to a repayment (docs/SPEC.md 4.15). The owner may change the bill or replace
/// it with another need; whatever they changed is then left alone when the terms change.
/// Everything here changes the unit of work only; the caller's single SaveChanges stores it.
/// </summary>
public static class LoanRepaymentBill
{
    /// <summary>The terms a loan had before an edit.</summary>
    public readonly record struct Terms(long RepaymentCents, LoanFrequency Frequency, DateOnly NextDue);

    /// <summary>
    /// Brings the loan's bill in step with its terms.
    /// <list type="bullet">
    /// <item>No bill and no other need on the category, and the category never had one (<see cref="LoanTerms.RepaymentNeedMade"/>
    /// false: the loan's first terms, or a loan saved before repayments were made, <see cref="LoanRepaymentBackfill"/>): the
    /// bill is created from the terms. Once the category has had a need, a missing bill is one the owner deleted, and it is
    /// never made again here (owner, 3 December 2026); the need window can add a need back.</item>
    /// <item>The owner gave the category a weekly, fortnightly or monthly need instead: nothing is done.</item>
    /// <item>A bill exists: its schedule follows the terms only while it is still the plain schedule of the old
    /// frequency and the terms really changed (the same frequency with a next-due date that is one of the bill's
    /// own occurrences is the same schedule). Its amount follows only while it still equals the old repayment,
    /// and not when the frequency changed under a schedule that stayed put.</item>
    /// </list>
    /// The stored next-due date is never moved by a repayment. While the loan has an active bill the account reports
    /// the bill's own next due date (its first occurrence on or after today), so what comes back is trusted. With no active bill it
    /// reports the stored date, so a date this edit did not change is stale: a schedule built from it starts at
    /// its first occurrence on or after today, never with a run of repayments that were not owed. A date the
    /// owner has just given is taken as given, past or not.
    /// </summary>
    /// <param name="before">The terms before this edit, or null for a loan being created.</param>
    public static async Task SyncAsync(AppDbContext db, Account account, Terms? before, LoanTerms now, DateOnly today)
    {
        if (account.PaymentCategoryId is not Guid categoryId) return;
        // The owner gave the category a weekly, fortnightly or monthly need: it wins over any need by a date left beside it
        // (OneNeed.ShownByCategory), so nothing is created or followed.
        if (await db.Set<Budgeting.Api.Categories.Need>().AnyAsync(n => n.CategoryId == categoryId))
        {
            now.RepaymentNeedMade = true;
            return;
        }
        var bill = await FindAsync(db, categoryId);
        // A repayment holding a word the app does not know (StoredShapes) is the owner's to set again in the need window;
        // nothing here reads or follows it.
        if (bill is not null && !StoredShapes.IsReadable(bill))
        {
            now.RepaymentNeedMade = true;
            return;
        }
        if (bill is null)
        {
            // Made only while the category never had a need. A loan that had one and has none now had it deleted, or
            // replaced and then removed, by the owner, and that sticks (owner, 3 December 2026): the need window can add one back.
            if (now.RepaymentNeedMade) return;
            now.RepaymentNeedMade = true;
            bill = new ScheduledItem
            {
                Kind = ScheduledKind.Bill,
                // Stored only because the column needs a value: a need by a date is named after its category when read.
                Name = account.Name,
                CategoryId = categoryId,
                AmountCents = now.RepaymentCents,
                IsActive = !account.IsClosed,
                // Off only because the loan is closed, so reopening it switches the repayment on.
                SwitchedOffByClose = account.IsClosed,
            };
            // A date the owner has just given (first terms, or a changed date) is taken as given. A stored date this edit did
            // not change (a loan saved before repayments were made) starts at its first occurrence on or after today, never
            // with a run of repayments that were not owed.
            ApplySchedule(bill, now, rollForward: before is { } given && given.NextDue == now.NextDue, today);
            db.Add(bill);
            return;
        }
        now.RepaymentNeedMade = true;
        if (before is not { } old) return;
        var stale = old.NextDue == now.NextDue && !bill.IsActive;

        // The same frequency and date as before is never a schedule change, whatever the owner did to the bill since.
        var sameSchedule = now.Frequency == old.Frequency && (now.NextDue == old.NextDue || ScheduledRules.IsOccurrence(bill, now.NextDue));
        var scheduleFollows = !sameSchedule && IsPlainScheduleOf(bill, old.Frequency);
        if (AmountFollows(bill, old.RepaymentCents) && (scheduleFollows || now.Frequency == old.Frequency))
            bill.AmountCents = now.RepaymentCents;
        if (!scheduleFollows) return;
        ApplySchedule(bill, now, stale, today);
    }

    /// <summary>
    /// Switches the loan's bill off when the account closes and back on when it reopens. Only an off the close made is
    /// undone: a bill the owner had switched off (before closing, or while closed) stays off. Coming back on never creates
    /// arrears for the time it was off: a closed loan owed nothing, so a start date that has passed moves to the bill's
    /// first occurrence on or after today.
    /// </summary>
    public static async Task SetActiveAsync(AppDbContext db, Account account, bool active, DateOnly today)
    {
        if (account.Group != AccountGroup.Loan || account.PaymentCategoryId is not Guid categoryId) return;
        if (await FindAsync(db, categoryId) is not { } bill || !StoredShapes.IsReadable(bill)) return;
        if (!active)
        {
            if (!bill.IsActive) return;
            bill.IsActive = false;
            bill.SwitchedOffByClose = true;
            return;
        }
        if (!bill.IsActive && !bill.SwitchedOffByClose) return;
        bill.IsActive = true;
        bill.SwitchedOffByClose = false;
        StartNoEarlierThan(bill, today);
    }

    /// <summary>Moves a start date that has passed to the bill's first occurrence on or after today; its pattern stays.</summary>
    private static void StartNoEarlierThan(ScheduledItem bill, DateOnly today)
    {
        if (bill.StartDate >= today) return;
        bill.StartDate = ScheduleMapping.TryToEngine(bill)?.Occurrences(today, DateBounds.Max).Cast<DateOnly?>().FirstOrDefault() ?? bill.StartDate;
    }

    /// <summary>
    /// The loan's bill, tracked, or null if the owner removed it or replaced it with another need. Should several be stored,
    /// the one <see cref="OneNeed.Keep"/> chooses is returned and the rest are removed in the unit of work.
    /// </summary>
    public static Task<ScheduledItem?> FindAsync(AppDbContext db, Guid categoryId) => OneNeed.BillForWriteAsync(db, categoryId);

    /// <summary>
    /// The schedule the terms give: weekly, fortnightly, or monthly on the next-due date's day, starting on that
    /// date. With <paramref name="rollForward"/> the pattern is the same but the start is its first occurrence on
    /// or after today, and the loan's stored next-due date is moved on to match.
    /// </summary>
    private static void ApplySchedule(ScheduledItem bill, LoanTerms terms, bool rollForward, DateOnly today)
    {
        var nextDue = DateBounds.Check(terms.NextDue, "loan.nextDue");
        bill.StartDate = nextDue;
        var dto = terms.Frequency == LoanFrequency.Monthly
            ? new ScheduleDto(SchedulePatternKind.MonthlyOnDay, null, 1, nextDue.Day, null, null, null, 0, WeekendRule.None)
            : new ScheduleDto(SchedulePatternKind.EveryNWeeks, nextDue, terms.Frequency == LoanFrequency.Weekly ? 1 : 2, null, null, null, null, 0, WeekendRule.None);
        ScheduleMapping.Apply(bill, dto);
        if (!rollForward) return;
        StartNoEarlierThan(bill, today);
        terms.NextDue = bill.StartDate;
    }

    /// <summary>
    /// True while the bill still has the plain schedule of the frequency: every one or two weeks, or monthly on
    /// one day, with no offset or weekend rule, and counted so that its own start date is one of its occurrences.
    /// </summary>
    /// <summary>True while the bill's amount is still the loan's repayment, so a new repayment carries it along.</summary>
    internal static bool AmountFollows(ScheduledItem bill, long repaymentCents) => bill.AmountCents == repaymentCents;

    internal static bool IsPlainScheduleOf(ScheduledItem bill, LoanFrequency frequency)
    {
        if (bill.OffsetDays != 0 || bill.WeekendRule != WeekendRule.None || !ScheduledRules.IsOccurrence(bill, bill.StartDate)) return false;
        return frequency == LoanFrequency.Monthly
            ? bill.Pattern == SchedulePatternKind.MonthlyOnDay && (bill.EveryN ?? 1) == 1
            : bill.Pattern == SchedulePatternKind.EveryNWeeks && bill.EveryN == (frequency == LoanFrequency.Weekly ? 1 : 2);
    }
}
