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
    /// <summary>The terms a loan had before an edit (the repayment and frequency; the date has its own holder).</summary>
    public readonly record struct Terms(long RepaymentCents, LoanFrequency Frequency);

    /// <summary>
    /// Brings the loan's bill in step with its terms. A loan's next repayment has one holder at a time (owner, 5 December
    /// 2026; <see cref="OneNeed.KeepOneLoanDate"/>): the need by a date its payment category shows, or with none shown, the
    /// terms (<see cref="LoanTerms.OwnNextDue"/>). <paramref name="nextDue"/> is a date sent with this write: with a loan's
    /// first terms, or because the owner moved the next repayment. Left out, the date stays where it is.
    /// <list type="bullet">
    /// <item>No bill and no other need on the category, and the category never had one (<see cref="LoanTerms.RepaymentNeedMade"/>
    /// false: the loan's first terms, or a loan saved before repayments were made, <see cref="LoanRepaymentBackfill"/>): the
    /// bill is created from the terms and the date sent, or for a loan from before, the date its terms hold, started at its
    /// first occurrence on or after today so no repayment that was not owed is asked for; the terms then hold no date. Once
    /// the category has had a need, a missing bill is one the owner deleted, and it is never made again here (owner,
    /// 3 December 2026); the need window can add a need back.</item>
    /// <item>No need by a date shown (the owner gave the category a weekly, fortnightly or monthly need, deleted the bill,
    /// or it holds a word the app does not know): the terms hold the date, so a date sent is stored on them as given.</item>
    /// <item>A bill shown: its schedule follows the terms only while it is still the plain schedule of the old frequency
    /// and the terms really changed: a new frequency, or a date sent that is not one of the bill's own occurrences (a date
    /// that is one, such as the date the account reported, sent back, is the same schedule). A new frequency with no date
    /// repeats from the date the account reports (<see cref="NextDueOf"/>), or with none left, from the bill's start rolled
    /// forward to today. Its amount follows only while it still equals the old repayment, and not when the frequency
    /// changed under a schedule that stayed put.</item>
    /// </list>
    /// A date the owner gives is taken as given, past or not. Nothing here is moved by a repayment.
    /// </summary>
    /// <param name="before">The terms before this edit, or null for a loan's first terms.</param>
    public static async Task SyncAsync(AppDbContext db, Account account, Terms? before, LoanTerms now, DateOnly? nextDue, DateOnly today)
    {
        if (account.PaymentCategoryId is not Guid categoryId)
        {
            HoldOnTerms(now, nextDue);
            return;
        }
        // The owner gave the category a weekly, fortnightly or monthly need: it wins over any need by a date left beside it
        // (OneNeed.ShownByCategory), so nothing is created or followed, and the terms hold the date. A Need row the app cannot
        // read is as if absent there, so it is here too.
        if (await OneNeed.HasReadableNeedRowAsync(db, categoryId))
        {
            now.RepaymentNeedMade = true;
            HoldOnTerms(now, nextDue);
            return;
        }
        var bill = await FindAsync(db, categoryId);
        // A repayment holding a word the app does not know (StoredShapes) is the owner's to set again in the need window;
        // nothing here reads or follows it, and it is not shown, so the terms hold the date.
        if (bill is not null && !StoredShapes.IsReadable(bill))
        {
            now.RepaymentNeedMade = true;
            HoldOnTerms(now, nextDue);
            return;
        }
        if (bill is null)
        {
            // Made only while the category never had a need. A loan that had one and has none now had it deleted, or
            // replaced and then removed, by the owner, and that sticks (owner, 3 December 2026): the need window can add one back.
            if (now.RepaymentNeedMade)
            {
                HoldOnTerms(now, nextDue);
                return;
            }
            now.RepaymentNeedMade = true;
            var from = nextDue ?? now.OwnNextDue;
            if (from is not DateOnly start) return;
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
            // A date sent with this write is taken as given. The date a loan from before kept on its terms starts at its
            // first occurrence on or after today, never with a run of repayments that were not owed.
            ApplySchedule(bill, now.Frequency, start, rollForward: nextDue is null, today);
            db.Add(bill);
            OneNeed.KeepOneLoanDate(now, billShownAfter: true, shownBefore: null, today);
            return;
        }
        now.RepaymentNeedMade = true;
        OneNeed.KeepOneLoanDate(now, billShownAfter: true, shownBefore: null, today);
        if (before is not { } old) return;

        // The same frequency with no date, or with one of the bill's own dates, is never a schedule change, whatever the
        // owner did to the bill since.
        var sameSchedule = now.Frequency == old.Frequency && (nextDue is not DateOnly given || ScheduledRules.IsOccurrence(bill, given));
        var scheduleFollows = !sameSchedule && IsPlainScheduleOf(bill, old.Frequency);
        if (AmountFollows(bill, old.RepaymentCents) && (scheduleFollows || now.Frequency == old.Frequency))
            bill.AmountCents = now.RepaymentCents;
        if (!scheduleFollows) return;
        var repeatFrom = nextDue ?? NextDueOf(bill, today);
        ApplySchedule(bill, now.Frequency, repeatFrom ?? bill.StartDate, rollForward: repeatFrom is null, today);
    }

    /// <summary>
    /// The loan's next repayment as the account reports it while the bill holds it (<c>loan.nextDue</c>, docs/SPEC.md 4.2):
    /// the bill's first occurrence on or after the later of today and its start date, whether the bill is on or off; null
    /// when it has none left on or before the last date the app holds. The bill must be readable (<see cref="StoredShapes.IsReadable"/>).
    /// </summary>
    public static DateOnly? NextDueOf(ScheduledItem bill, DateOnly today)
    {
        // Bounded as the need read's own next date is (CategoryNeedService), so the account and the need window agree.
        var from = ScheduledRules.ClipToStart(bill, today);
        return from > DateBounds.Max ? null : ScheduleMapping.TryToEngine(bill)?.Occurrences(from, DateBounds.Max).Cast<DateOnly?>().FirstOrDefault();
    }

    /// <summary>No need by a date is shown, so the terms hold the loan's next repayment: a date sent is stored as given.</summary>
    private static void HoldOnTerms(LoanTerms terms, DateOnly? nextDue)
    {
        if (nextDue is DateOnly given) terms.OwnNextDue = given;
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
    /// The schedule the terms give: weekly, fortnightly, or monthly on the start date's day, starting on that date. With
    /// <paramref name="rollForward"/> the pattern is the same but the start is its first occurrence on or after today.
    /// </summary>
    private static void ApplySchedule(ScheduledItem bill, LoanFrequency frequency, DateOnly start, bool rollForward, DateOnly today)
    {
        var nextDue = DateBounds.Check(start, "loan.nextDue");
        bill.StartDate = nextDue;
        var dto = frequency == LoanFrequency.Monthly
            ? new ScheduleDto(SchedulePatternKind.MonthlyOnDay, null, 1, nextDue.Day, null, null, null, 0, WeekendRule.None)
            : new ScheduleDto(SchedulePatternKind.EveryNWeeks, nextDue, frequency == LoanFrequency.Weekly ? 1 : 2, null, null, null, null, 0, WeekendRule.None);
        ScheduleMapping.Apply(bill, dto);
        if (rollForward) StartNoEarlierThan(bill, today);
    }

    /// <summary>True while the bill's amount is still the loan's repayment, so a new repayment carries it along.</summary>
    internal static bool AmountFollows(ScheduledItem bill, long repaymentCents) => bill.AmountCents == repaymentCents;

    /// <summary>
    /// True while the bill still has the plain schedule of the frequency: every one or two weeks, or monthly on
    /// one day, with no offset or weekend rule, and counted so that its own start date is one of its occurrences.
    /// </summary>

    internal static bool IsPlainScheduleOf(ScheduledItem bill, LoanFrequency frequency)
    {
        if (bill.OffsetDays != 0 || bill.WeekendRule != WeekendRule.None || !ScheduledRules.IsOccurrence(bill, bill.StartDate)) return false;
        return frequency == LoanFrequency.Monthly
            ? bill.Pattern == SchedulePatternKind.MonthlyOnDay && (bill.EveryN ?? 1) == 1
            : bill.Pattern == SchedulePatternKind.EveryNWeeks && bill.EveryN == (frequency == LoanFrequency.Weekly ? 1 : 2);
    }
}
