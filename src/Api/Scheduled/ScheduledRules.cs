using Budgeting.Api.Accounts;
using Budgeting.Api.Categories;
using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
using Budgeting.Engine;
using Budgeting.Engine.Scheduling;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Scheduled;

/// <summary>Small, named rules about needs by a date (bills in code) and pays.</summary>
public static class ScheduledRules
{
    /// <summary>True if any bill (active or not) is on the category. A bill is the category's need.</summary>
    public static Task<bool> HasBillAsync(AppDbContext db, Guid categoryId) =>
        db.Set<ScheduledItem>().AnyAsync(s => s.Kind == ScheduledKind.Bill && s.CategoryId == categoryId);

    /// <summary>
    /// A bill's category is a normal leaf category or a loan's payment category, with no other need: no weekly or
    /// monthly Needed amount and no other bill (SPEC 3: at most one need per category, counting both). Which categories
    /// take a need is the need window's rule (<see cref="OneNeed.RequireCanTakeAsync"/>), with its statuses and codes. A savings
    /// category takes no need by a date (<see cref="SavingsRule"/>).
    /// This door refuses a second need where the window's write replaces it.
    /// </summary>
    public static async Task RequireBillCategoryAsync(AppDbContext db, Guid categoryId, Guid billId)
    {
        var category = await db.Set<Category>().FindAsync(categoryId)
            ?? throw ApiProblem.BadInput($"There is no category with id {categoryId}.");
        await OneNeed.RequireCanTakeAsync(db, category, byDate: true);
        if (SavingsRule.Refusal(category.Priority, category.Kind, byDate: true, mode: null, amountCents: 0) is { } notSavings) throw ApiProblem.Conflict(notSavings, SavingsRule.Code);
        if (await db.Set<Budgeting.Api.Categories.Need>().AnyAsync(n => n.CategoryId == categoryId))
            throw ApiProblem.Conflict($"{category.Name} already has a Needed amount. Remove it before adding a need by a date; a category has one need.");
        if (await db.Set<ScheduledItem>().AnyAsync(s => s.Kind == ScheduledKind.Bill && s.CategoryId == categoryId && s.Id != billId))
            throw ApiProblem.Conflict($"{category.Name} already has a need by a date. A category has one need.");
    }

    /// <summary>The refusal of a save-from month after the month of a one-off's date, in the need window's words.</summary>
    public const string SaveFromAfterDate = "The month to save from must be no later than the month of the date.";

    /// <summary>The refusal of an offset or a weekend rule on a one-off, which falls on its date (the shape rule and the schedule preview).</summary>
    public const string OneOffTakesNoRule = "A need by a date that does not repeat falls on its date, with no days before or after and no weekend rule.";

    /// <summary>
    /// The refusal of a new or changed save-from month before today's (coordinator, 6 December 2026): money allocated, and maybe
    /// spent, before today's month would count towards it, so a year-back month could read Needed 0.00. A stored one-off keeps
    /// the month it has (CategoryNeedService.SetOnce).
    /// </summary>
    public const string SaveFromBeforeThisMonth = "The month to save from must be this month or later.";

    /// <summary>
    /// The one shape rule of a need by a date that does not repeat (docs/SPEC.md 4.9), asked by every write that can store one
    /// (the scheduled-items door and the need write): a save-from month is set if and only if the pattern is a one-off; a
    /// one-off is a need by a date (never a pay), has its date and a start date equal to it, no offset and no weekend rule, a
    /// save-from month no later than its date's month, and is never on a loan's payment category. The words reach a person;
    /// null when the item has the shape. It loads the category's kind (only when the item's own fields pass) and asks
    /// <see cref="OneOffRefusal"/>.
    /// </summary>
    public static async Task<string?> OneOffRefusalAsync(AppDbContext db, ScheduledItem item)
    {
        if (OneOffRefusal(item, categoryKind: null) is { } refused) return refused;
        if (item.Pattern != SchedulePatternKind.Once || item.CategoryId is not Guid categoryId) return null;
        return OneOffRefusal(item, (await db.Set<Category>().FindAsync(categoryId))?.Kind);
    }

    /// <summary>
    /// <see cref="OneOffRefusalAsync"/>'s rule over what is already loaded: the item and the kind of its category (null when it
    /// has none, or it is not known). Pure, so a reader of a whole tree (a new budget from another, docs/SPEC.md 4.43) judges a
    /// one-off as the write would.
    /// </summary>
    public static string? OneOffRefusal(ScheduledItem item, CategoryKind? categoryKind)
    {
        if (item.Pattern != SchedulePatternKind.Once)
            return item.SaveFrom is null ? null : "Only a need by a date that does not repeat saves from a month.";
        if (item.Kind != ScheduledKind.Bill) return "A pay repeats, so it cannot be set up to happen once.";
        if (item.SaveFrom is not { } saveFrom) return "Choose the month to save from.";
        if (item.Anchor is not { } date || item.StartDate != date) return "A need by a date that does not repeat counts from its date: its start date is the date.";
        if (item.OffsetDays != 0 || item.WeekendRule != WeekendRule.None) return OneOffTakesNoRule;
        if (YearMonth.From(saveFrom) > YearMonth.From(date)) return SaveFromAfterDate;
        if (categoryKind == CategoryKind.LoanPayment) return "A loan's repayment repeats, so it cannot be set up as a need that does not repeat.";
        return null;
    }

    /// <summary>
    /// The item's first occurrence on or after the later of today and its start date, or null when it is inactive or
    /// has none. The same for a bill and a pay: a date rolls on by itself once it passes, and nothing is ever overdue.
    /// It is the engine's own search (<c>Schedule.NextOnOrAfter</c>, as <c>BillNeed.NextDue</c> uses), so the item list
    /// and the budget can never give two answers.
    /// </summary>
    public static DateOnly? NextDue(ScheduledItem item, DateOnly today) =>
        item.IsActive ? ScheduleMapping.TryToEngine(item)?.NextOnOrAfter(ClipToStart(item, today)) : null;

    /// <summary>
    /// The one rule for which occurrences are still to come (the strip, <c>nextDate</c>, <c>nextDue</c>, the Runway's
    /// pays): every occurrence on or after the later of <paramref name="from"/> and the item's start date, up to
    /// <paramref name="through"/>, where <paramref name="from"/> is never before today. Judged by date only.
    /// </summary>
    public static IEnumerable<DateOnly> StillToCome(ScheduledItem item, DateOnly from, DateOnly through)
    {
        var start = ClipToStart(item, from);
        return start > through ? [] : ScheduleMapping.TryToEngine(item)?.Occurrences(start, through) ?? [];
    }

    /// <summary>
    /// The pay Fund until next pay funds up to (owner, 6 December 2026; SPEC 2.3): the earliest occurrence <b>strictly after</b>
    /// today of any active pay, counting only occurrences on or after the pay's start date; two pays on that day are named by
    /// name (case ignored), then id. Strictly after, because a pay dated today is the pay being shared out: the one rule beside
    /// <see cref="NextDue"/>'s "on or after today" that every other pay reader uses. The soonest pay, never the largest
    /// (<c>weeksToPay</c> keeps the largest). Null with no such pay. Judged by date only; never throws.
    /// </summary>
    public static (ScheduledItem Pay, DateOnly Date)? NextPayAfter(IEnumerable<ScheduledItem> pays, DateOnly today)
    {
        if (today >= DateOnly.MaxValue) return null;
        var tomorrow = today.AddDays(1);
        return pays.Where(p => p.IsActive && p.Kind == ScheduledKind.Pay)
            .Select(p => (Pay: p, Date: NextDue(p, tomorrow)))
            .Where(x => x.Date is not null)
            .Select(x => (x.Pay, Date: x.Date!.Value))
            .OrderBy(x => x.Date).ThenBy(x => x.Pay.Name, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Pay.Id)
            .Select(x => ((ScheduledItem, DateOnly)?)x)
            .FirstOrDefault();
    }

    /// <summary>True if the date is one of the item's occurrences on or after its start date.</summary>
    public static bool IsOccurrence(ScheduledItem item, DateOnly date) =>
        date >= item.StartDate && ScheduleMapping.TryToEngine(item)?.Occurrences(date, date).Any() == true;

    /// <summary>The first day an occurrence counts from in a period: the period start, or the item's start if later.</summary>
    public static DateOnly ClipToStart(ScheduledItem item, DateOnly periodStart) =>
        item.StartDate > periodStart ? item.StartDate : periodStart;
}
