using Budgeting.Api.Accounts;
using Budgeting.Api.Data;
using Budgeting.Api.Transactions;
using Budgeting.Engine.Scheduling;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Scheduled;

/// <summary>
/// A loan's repayment is a bill on the loan's payment category, made from the loan's terms (brief 5.6), so the
/// minimum repayment shows as Needed without the owner setting anything. The owner may change the bill or replace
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
    /// <item>No bill and no other need on the category: the bill is created from the terms.</item>
    /// <item>The owner gave the category a weekly or monthly need instead: nothing is done.</item>
    /// <item>A bill exists: its schedule follows the terms only while it is still the plain schedule of the old
    /// frequency and the terms really changed (the same frequency with a next-due date that is one of the bill's
    /// own occurrences is the same schedule). Its amount follows only while it still equals the old repayment,
    /// and not when the frequency changed under a schedule that stayed put.</item>
    /// </list>
    /// The stored next-due date is not moved on as repayments are made. A next-due date sent back equal to what the
    /// account reported before the edit (the bill's next unpaid occurrence while it is active, otherwise the stored
    /// date) was not typed by the owner: a schedule built from it starts at its first occurrence on or after today,
    /// never with a run of repayments that were not owed (SPEC 4.8, the echo rule). A date the owner has just given
    /// is taken as given, past or not. When the schedule moves, the bill's links are re-fitted
    /// (<see cref="OccurrenceMatcher.RefitAsync"/>) with nothing owed-and-paid before the new start date.
    /// </summary>
    /// <param name="before">The terms before this edit, or null for a loan being created.</param>
    public static async Task SyncAsync(AppDbContext db, OccurrenceMatcher matcher, Account account, Terms? before, LoanTerms now, DateOnly today)
    {
        if (account.PaymentCategoryId is not Guid categoryId) return;
        var bill = await FindAsync(db, categoryId);
        var stale = before is { } was && now.NextDue == await ReportedNextDueAsync(db, bill, was.NextDue, today);
        if (bill is null)
        {
            if (await db.Set<Budgeting.Api.Categories.Need>().AnyAsync(n => n.CategoryId == categoryId)) return;
            bill = new ScheduledItem
            {
                Kind = ScheduledKind.Bill,
                Name = account.Name,
                CategoryId = categoryId,
                AmountCents = now.RepaymentCents,
                IsActive = !account.IsClosed,
            };
            ApplySchedule(bill, now, stale, today);
            db.Add(bill);
            return;
        }
        if (before is not { } old) return;

        // The same frequency and date as before is never a schedule change, whatever the owner did to the bill since.
        var sameSchedule = now.Frequency == old.Frequency && (now.NextDue == old.NextDue || ScheduledRules.IsOccurrence(bill, now.NextDue));
        var scheduleFollows = !sameSchedule && IsPlainScheduleOf(bill, old.Frequency);
        if (bill.AmountCents == old.RepaymentCents && (scheduleFollows || now.Frequency == old.Frequency))
            bill.AmountCents = now.RepaymentCents;
        if (!scheduleFollows) return;
        var asItWas = ItemBefore.Of(bill);
        ApplySchedule(bill, now, stale, today);
        // A next-due date the owner typed is unpaid by definition, and so is one rolled on from an echo: no
        // repayment dated before it settles it or anything after it.
        await matcher.RefitAsync(bill, asItWas, unpaidFrom: bill.StartDate);
    }

    /// <summary>
    /// What <c>GET /accounts</c> reported as the loan's next-due date before this edit: the bill's next unpaid occurrence
    /// while it is active (links as stored), otherwise the stored date.
    /// </summary>
    private static async Task<DateOnly> ReportedNextDueAsync(AppDbContext db, ScheduledItem? bill, DateOnly stored, DateOnly today)
    {
        if (bill is not { IsActive: true }) return stored;
        var settlements = Settlements.From(await db.Set<Transaction>().AsNoTracking().Where(t => t.ScheduledItemId == bill.Id).ToListAsync());
        return ScheduledRules.NextDue(bill, settlements, today) ?? stored;
    }

    /// <summary>
    /// Switches the loan's bill on or off with the account. Coming back on never creates arrears for the time it
    /// was off: a closed loan owed nothing, so a start date that has passed moves to the bill's first occurrence
    /// on or after today. No re-fit runs, so no link moves: links before the new start date stay as history.
    /// </summary>
    public static async Task SetActiveAsync(AppDbContext db, Account account, bool active, DateOnly today)
    {
        if (account.Group != AccountGroup.Loan || account.PaymentCategoryId is not Guid categoryId) return;
        if (await FindAsync(db, categoryId) is not { } bill) return;
        bill.IsActive = active;
        if (active) StartNoEarlierThan(bill, today);
    }

    /// <summary>Moves a start date that has passed to the bill's first occurrence on or after today; its pattern stays.</summary>
    private static void StartNoEarlierThan(ScheduledItem bill, DateOnly today)
    {
        if (bill.StartDate >= today) return;
        bill.StartDate = ScheduleMapping.ToEngine(bill).Occurrences(today, DateBounds.Max).Cast<DateOnly?>().FirstOrDefault() ?? bill.StartDate;
    }

    /// <summary>The loan's bill, or null if the owner removed it or replaced it with another need.</summary>
    public static Task<ScheduledItem?> FindAsync(AppDbContext db, Guid categoryId) =>
        db.Set<ScheduledItem>().FirstOrDefaultAsync(s => s.Kind == ScheduledKind.Bill && s.CategoryId == categoryId);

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
    private static bool IsPlainScheduleOf(ScheduledItem bill, LoanFrequency frequency)
    {
        if (bill.OffsetDays != 0 || bill.WeekendRule != WeekendRule.None || !ScheduledRules.IsOccurrence(bill, bill.StartDate)) return false;
        return frequency == LoanFrequency.Monthly
            ? bill.Pattern == SchedulePatternKind.MonthlyOnDay && (bill.EveryN ?? 1) == 1
            : bill.Pattern == SchedulePatternKind.EveryNWeeks && bill.EveryN == (frequency == LoanFrequency.Weekly ? 1 : 2);
    }
}
