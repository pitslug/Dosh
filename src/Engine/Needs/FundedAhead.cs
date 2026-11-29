using Budgeting.Engine.Scheduling;

namespace Budgeting.Engine.Needs;

/// <summary>One leaf category's input to <see cref="FundedAhead.Calculate"/>.</summary>
/// <param name="Available">The category's available balance in the current month. Only a positive balance counts.</param>
/// <param name="Need">The category's need, or null if it has none.</param>
public sealed record FundedAheadCategory(Money Available, Need? Need);

/// <summary>A run of whole weeks covered, counted from the Monday of today's week.</summary>
/// <param name="Weeks">Whole weeks fully covered, 0 to <see cref="FundedAhead.MaxWeeks"/>.</param>
/// <param name="CoveredThrough">
/// The last day of the run: the Sunday ending the last covered week. With zero weeks it is the Sunday before
/// today's week, meaning nothing is covered.
/// </param>
public readonly record struct FundedAheadRun(int Weeks, DateOnly CoveredThrough);

/// <summary>The answer from <see cref="FundedAhead.Calculate"/>.</summary>
/// <param name="PerCategory">One entry per input category, in the same order; null for a category with no need.</param>
/// <param name="Overall">How far the pooled money covers every category's need.</param>
public sealed record FundedAheadResult(IReadOnlyList<FundedAheadRun?> PerCategory, FundedAheadRun Overall);

/// <summary>
/// "How many weeks can I budget forward": how many whole weeks, from the Monday of today's week, the money held
/// covers what falls due each week (<see cref="Need.DueInPeriod"/>). Unpaid bill occurrences dated before this week are charged in the first week.
/// </summary>
public static class FundedAhead
{
    /// <summary>The walk stops after this many weeks (two years).</summary>
    public const int MaxWeeks = 104;

    /// <summary>Works out funded-ahead weeks per category and overall.</summary>
    /// <param name="today">Today's date.</param>
    /// <param name="nominatedWeekday">The budget-wide weekday used to count weekly needs.</param>
    /// <param name="categories">Every leaf category with its current-month available balance and need.</param>
    /// <param name="unallocatedPlusFutureDraw">
    /// Unallocated plus FutureDraw for the current month: cash in hand that the current and earlier months have not
    /// allocated. Added to the overall pool if positive.
    /// </param>
    public static FundedAheadResult Calculate(
        DateOnly today,
        DayOfWeek nominatedWeekday,
        IReadOnlyList<FundedAheadCategory> categories,
        Money unallocatedPlusFutureDraw)
    {
        ArgumentNullException.ThrowIfNull(categories);
        Weekdays.ValidateWeekday(nominatedWeekday, nameof(nominatedWeekday));
        var monday = Weekdays.MondayOf(today);
        var weeks = Enumerable.Range(0, MaxWeeks)
            .Select(k => new DatePeriod(monday.AddDays(7 * k), monday.AddDays(7 * k + 6)))
            .ToArray();

        var perCategory = new FundedAheadRun?[categories.Count];
        var overallWeekly = new Money[MaxWeeks];
        var pool = unallocatedPlusFutureDraw.ClampToZero();

        for (int i = 0; i < categories.Count; i++)
        {
            var category = categories[i] ?? throw new ArgumentException("A category entry is null.", nameof(categories));
            if (category.Need is not { } need) continue;
            var weekly = new Money[MaxWeeks];
            for (int k = 0; k < MaxWeeks; k++)
            {
                weekly[k] = need.DueInPeriod(weeks[k], nominatedWeekday);
            }
            // Overdue bills come first: anything unpaid from before this week is charged in week 0.
            weekly[0] += need.OverdueBefore(monday);
            for (int k = 0; k < MaxWeeks; k++) overallWeekly[k] += weekly[k];
            var balance = category.Available.ClampToZero();
            pool += balance;
            perCategory[i] = Walk(monday, weekly, balance);
        }

        return new FundedAheadResult(perCategory, Walk(monday, overallWeekly, pool));
    }

    private static FundedAheadRun Walk(DateOnly monday, Money[] weeklyNeed, Money money)
    {
        var cumulative = Money.Zero;
        int covered = 0;
        while (covered < weeklyNeed.Length)
        {
            cumulative += weeklyNeed[covered];
            if (cumulative > money) break;
            covered++;
        }
        return new FundedAheadRun(covered, monday.AddDays(7 * covered - 1));
    }
}
