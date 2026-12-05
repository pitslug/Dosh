using Budgeting.Engine.BudgetMaths;
using Budgeting.Engine.Needs;
using Budgeting.Engine.Scheduling;
using Budgeting.Engine.Tests.BudgetMaths;

namespace Budgeting.Engine.Tests.Needs;

/// <summary>
/// Spare's later-month check (docs/SPEC.md 2.2, "Spare") worked out in one pass: each later month through the last month
/// with data is judged once, never once per step of a search, so a far-future data month (a mistyped year) costs one step
/// per month. Every figure must be what the rule as stated gives: the largest take after which no later month is more
/// underfunded than before. The reference below is that rule done the slow way (a search over cents, judging every later
/// month on a copied history for each step), checked on invented budgets run through <see cref="Scenario.Run"/>, which
/// checks conservation. Friday weeks. Invented figures.
/// </summary>
public class SpareOnePassTests
{
    private const DayOfWeek Friday = DayOfWeek.Friday;
    private static readonly Guid Pot = Scenario.Groceries;
    private static readonly YearMonth Nov = Scenario.Nov;
    private static Money Cents(long cents) => Money.FromCents(cents);
    private static readonly DateOnly Today = new(2026, 12, 5);

    private static IEnumerable<(string Name, Need Need)> Needs()
    {
        var start = new DateOnly(2026, 11, 1);
        yield return ("weekly top up", new WeeklyNeed(Cents(2_500)));
        yield return ("weekly set aside", new WeeklyNeed(Cents(4_000), NeedMode.SetAside));
        yield return ("fortnightly top up", new FortnightlyNeed(Cents(12_000)));
        yield return ("monthly top up", new MonthlyNeed(Cents(30_000)));
        yield return ("monthly set aside", new MonthlyNeed(Cents(20_000), NeedMode.SetAside));
        yield return ("by the 15th", new BillNeed(Cents(10_000), new Schedule(new MonthlyOnDay(15)), start, Today));
        yield return ("quarterly top up", new BillNeed(Cents(60_000), new Schedule(new MonthlyOnDay(10, 3, new YearMonth(2027, 1))), start, Today));
        yield return ("quarterly set aside", new BillNeed(Cents(60_000), new Schedule(new MonthlyOnDay(10, 3, new YearMonth(2027, 1))), start, Today, NeedMode.SetAside));
        yield return ("fortnightly by date", new BillNeed(Cents(5_000), new Schedule(new EveryNWeeks(new DateOnly(2026, 11, 6), 2)), start, Today));
        yield return ("two-monthly from February", new BillNeed(Cents(24_000), new Schedule(new MonthlyOnDay(20, 2, new YearMonth(2026, 12))), new DateOnly(2027, 2, 1), Today));
        // A need by a date that does not repeat: its cycle runs from its save-from month to its date's month.
        yield return ("one-off top up", new BillNeed(Cents(90_000), new Schedule(new Once(new DateOnly(2027, 3, 15))), new DateOnly(2027, 3, 15), Today,
            saveFrom: new YearMonth(2026, 12)));
        yield return ("one-off set aside", new BillNeed(Cents(90_000), new Schedule(new Once(new DateOnly(2027, 2, 10))), new DateOnly(2027, 2, 10), Today,
            NeedMode.SetAside, new YearMonth(2026, 11)));
        yield return ("buffer", new BufferNeed([new WeeklyNeed(Cents(2_500)), new FortnightlyNeed(Cents(12_000))]));
    }

    public static TheoryData<int> Seeds()
    {
        var data = new TheoryData<int>();
        for (var seed = 1; seed <= 30; seed++) data.Add(seed);
        return data;
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void The_one_pass_check_gives_the_largest_take_the_rule_allows_on_every_need_month_and_cap(int seed)
    {
        var s = RandomBudgets.Make(seed, seed % 5 == 0 ? new YearMonth(2027, 11) : null);
        AssertSameAsTheRule(s, RandomBudgets.NearMonths(), [1, 5_000, 37_123, 200_000]);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(8)]
    [InlineData(12)]
    public void With_a_far_future_data_month_the_one_pass_check_still_gives_the_figure_the_rule_allows(int seed)
    {
        var s = RandomBudgets.Make(seed, new YearMonth(2062, 9));
        AssertSameAsTheRule(s, [Scenario.Dec, new YearMonth(2027, 3)], [37_123, 200_000]);
    }

    private static void AssertSameAsTheRule(Scenario s, IEnumerable<YearMonth> months, long[] caps)
    {
        var last = RandomBudgets.LastDataMonth(s);
        // The run reaches every month asked about as well as the last data month, as the read's run does.
        var monthList = months.ToList();
        var result = s.Run(Nov, monthList.Append(last).Max());
        var history = NeedHistory.From(result, Pot, Nov);
        foreach (var (name, need) in Needs())
            foreach (var month in monthList)
            {
                var lowest = Money.FromCents(result.Months.Where(m => m.Month >= month).Min(m => m.Category(Pot).Available.Cents));
                var spare = Spare.For(need, month, Friday, history, history.AllocatedIn(month), lowest, last);
                Assert.True(ReferenceSpare(need, month, result, last, lowest) == spare, $"{name} in {month}: spare {spare}");
                foreach (var cap in caps)
                {
                    var take = Spare.LargestTakeLeavingLaterMonths(need, month, Friday, history, last, Cents(cap));
                    var expected = ReferenceLargestTake(need, month, result, last, Cents(cap));
                    Assert.True(expected == take, $"{name} in {month}, up to {cap}: expected {expected}, got {take}");
                }
            }
    }

    public static TheoryData<string> CountedNeeds() => new() { "weekly top up", "by the 15th" };

    [Theory]
    [MemberData(nameof(CountedNeeds))]
    public void A_far_future_data_month_has_each_later_month_read_a_few_times_not_once_per_step_of_a_search(string name)
    {
        // 1,000.00 allocated in December, and a 5.00 purchase dated September 2062 (a mistyped year). Asked to take up to
        // 1,000.00, a take of more than the slack in any later month raises its Underfunded, so a search over cents would need
        // about 17 steps, each reading all 429 later months. The history counts every month figure read from it.
        var s = new Scenario().StartingBalance(Scenario.Cash, Scenario.Nov1, 2_000)
            .Allocate(Scenario.Dec, Pot, 1_000).Spend(Scenario.Cash, new DateOnly(2062, 9, 3), 5, Pot);
        var last = new YearMonth(2062, 9);
        var result = s.Run(Nov, last);
        var history = NeedHistory.From(result, Pot, Nov);
        var need = Needs().Single(n => n.Name == name).Need;

        var take = Spare.LargestTakeLeavingLaterMonths(need, Scenario.Dec, Friday, history, last, Cents(100_000));

        Assert.Equal(ReferenceLargestTake(need, Scenario.Dec, result, last, Cents(100_000)), take);
        Assert.True(take < Cents(100_000), "the later months must limit the take, or the test proves nothing");
        var laterMonths = last - Scenario.Dec;
        Assert.True(history.Reads <= 6 * laterMonths, $"{history.Reads} reads of the history for {laterMonths} later months");
    }

    // ---- A need kind the one-pass check has no rule for ----

    /// <summary>A need kind the engine does not know (made here, delegating to a weekly top up need).</summary>
    private sealed record UnknownNeed(WeeklyNeed Inner) : Need
    {
        public override Money NeededForMonth(YearMonth month, DayOfWeek nominatedWeekday, NeedHistory history) => Inner.NeededForMonth(month, nominatedWeekday, history);
        public override Money AllocationTarget(YearMonth month, DayOfWeek nominatedWeekday, NeedHistory history) => Inner.AllocationTarget(month, nominatedWeekday, history);
        public override Money PlanFigure(Scale scale) => Inner.PlanFigure(scale);
        public override Money DueInPeriod(DatePeriod period, DayOfWeek nominatedWeekday) => Inner.DueInPeriod(period, nominatedWeekday);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(10)]
    public void A_need_kind_with_no_one_pass_rule_is_judged_by_searching_every_take_never_refused(int seed)
    {
        // A future kind must never break a budget read: it falls back to the search over cents.
        var s = RandomBudgets.Make(seed);
        var last = RandomBudgets.LastDataMonth(s);
        var result = s.Run(Nov, new[] { last, new YearMonth(2027, 6) }.Max());
        var history = NeedHistory.From(result, Pot, Nov);
        var need = new UnknownNeed(new WeeklyNeed(Cents(2_500)));
        foreach (var month in RandomBudgets.NearMonths())
            foreach (var cap in new long[] { 5_000, 200_000 })
                Assert.Equal(ReferenceLargestTake(need, month, result, last, Cents(cap)),
                    Spare.LargestTakeLeavingLaterMonths(need, month, Friday, history, last, Cents(cap)));
    }

    // ---- The rule done the slow way (the search this check replaced) ----

    private static Money ReferenceSpare(Need need, YearMonth month, BudgetResult result, YearMonth last, Money lowest)
    {
        var history = Copy(result, Pot, null);
        var forward = lowest.ClampToZero();
        var aboveTarget = (history.AllocatedIn(month) - need.AllocationTarget(month, Friday, history)).ClampToZero();
        return ReferenceLargestTake(need, month, result, last, Money.Min(forward, aboveTarget));
    }

    private static Money ReferenceLargestTake(Need need, YearMonth month, BudgetResult result, YearMonth last, Money upTo)
    {
        if (!upTo.IsPositive || last <= month) return upTo;
        var history = Copy(result, Pot, null);
        var before = new List<Money>();
        for (var m = month.Next; m <= last; m = m.Next) before.Add(need.Underfunded(m, Friday, history, history.AllocatedIn(m)));

        bool Leaves(long take)
        {
            var after = Copy(result, Pot, (month, Money.FromCents(-take)));
            var i = 0;
            for (var m = month.Next; m <= last; m = m.Next, i++)
                if (need.Underfunded(m, Friday, after, after.AllocatedIn(m)) > before[i]) return false;
            return true;
        }

        if (Leaves(upTo.Cents)) return upTo;
        long low = 0, high = upTo.Cents;
        while (high - low > 1)
        {
            var mid = low + (high - low) / 2;
            if (Leaves(mid)) low = mid; else high = mid;
        }
        return Money.FromCents(low);
    }

    private static NeedHistory Copy(BudgetResult result, Guid id, (YearMonth Month, Money Add)? added) =>
        added is { } a ? HistoryReference.Eager(result, id, Nov, a) : HistoryReference.Eager(result, id, Nov);
}
