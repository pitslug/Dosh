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

    [Fact]
    public void A_row_dated_in_2206_still_gives_the_figure_the_rule_allows()
    {
        var s = RandomBudgets.Make(4, new YearMonth(2206, 3));
        AssertSameAsTheRule(s, [Scenario.Dec], [37_123]);
    }

    public static TheoryData<int, int?> GappyBudgets()
    {
        var data = new TheoryData<int, int?>();
        for (var seed = 1; seed <= 24; seed++) data.Add(seed, (seed % 4) switch { 0 => 2206, 1 => 2027, 2 => 2999, _ => null });
        return data;
    }

    [Theory]
    [MemberData(nameof(GappyBudgets))]
    public void Judging_a_stretch_of_months_with_no_data_once_gives_what_judging_every_month_gives(int seed, int? farYear)
    {
        // The read's history holds a stretch of months with no data as one figure, and spare's check judges such a stretch only
        // where the need's rule can tell its months apart. A history made month by month is judged in every month; the figures
        // must agree on every need, month and cap. Gaps: nothing in December, March or April.
        var s = RandomBudgets.Make(seed, farYear is { } y ? new YearMonth(y, y == 2999 ? 12 : 3) : null);
        var empty = new[] { Scenario.Dec, new YearMonth(2027, 3), new YearMonth(2027, 4) };
        s.Entries.RemoveAll(e => empty.Contains(YearMonth.From(e.Date)) && !e.IsStartingBalance);
        s.Allocations.RemoveAll(a => empty.Contains(a.Month));
        var last = RandomBudgets.LastDataMonth(s);
        var through = new[] { last, new YearMonth(2027, 6) }.Max();
        var result = s.Run(Nov, through);
        var byStretch = NeedHistory.From(result, Pot, Nov);
        var byMonth = HistoryReference.Eager(result, Pot, Nov);
        foreach (var (name, need) in Needs())
            foreach (var month in RandomBudgets.NearMonths())
                foreach (var cap in new long[] { 1, 5_000, 37_123, 200_000 })
                {
                    var expected = Spare.LargestTakeLeavingLaterMonths(need, month, Friday, byMonth, through, Cents(cap));
                    var take = Spare.LargestTakeLeavingLaterMonths(need, month, Friday, byStretch, through, Cents(cap));
                    Assert.True(expected == take, $"{name} in {month}, up to {cap}: expected {expected}, got {take} (seed {seed})");
                }
    }

    public static TheoryData<long> HeldAmounts() => new() { 0, 40, 99, 100, 101, 108, 110, 125, 130, 250, 300, 599, 600, 601, 900, 2_000 };

    [Theory]
    [MemberData(nameof(HeldAmounts))]
    public void A_stretch_after_a_category_holds_about_a_need_s_figure_is_judged_as_every_month_judges_it(long held)
    {
        // The category holds about one month's or one cycle's figure as a stretch with no data begins (January to a purchase dated
        // March 2206, or February to April with nothing in January), where a month with five Fridays, a due month or a cycle's
        // last month is the one that limits the take.
        foreach (var farMonth in new[] { new YearMonth(2206, 3), new YearMonth(2027, 4) })
        {
            var s = new Scenario().StartingBalance(Scenario.Cash, Scenario.Nov1, 50_000)
                .Allocate(Nov, Pot, held / 2).Allocate(Scenario.Dec, Pot, held - held / 2 + 30).Spend(Scenario.Cash, new DateOnly(2026, 12, 9), 30, Pot)
                .Spend(Scenario.Cash, new DateOnly(farMonth.Year, farMonth.Month, 3), 5, Scenario.Fuel);
            if (farMonth.Year == 2027) s.Allocate(Scenario.Feb, Pot, held % 7);
            var result = s.Run(Nov, farMonth);
            var byStretch = NeedHistory.From(result, Pot, Nov);
            var byMonth = HistoryReference.Eager(result, Pot, Nov);
            foreach (var (name, need) in Needs())
                foreach (var month in new[] { Nov, Scenario.Dec, Scenario.Jan })
                    foreach (var cap in new long[] { 1, 2_500, 10_000, 1_000_000 })
                    {
                        var expected = Spare.LargestTakeLeavingLaterMonths(need, month, Friday, byMonth, farMonth, Cents(cap));
                        var take = Spare.LargestTakeLeavingLaterMonths(need, month, Friday, byStretch, farMonth, Cents(cap));
                        Assert.True(expected == take, $"{name} holding {held}, far {farMonth}, in {month}, up to {cap}: expected {expected}, got {take}");
                    }
        }
    }

    public static TheoryData<string> StretchedNeeds() => new() { "weekly top up", "fortnightly top up", "monthly top up" };

    [Theory]
    [MemberData(nameof(StretchedNeeds))]
    public void A_row_dated_in_2206_costs_a_weekly_fortnightly_or_monthly_need_a_few_reads_not_one_per_month(string name)
    {
        // 1,000.00 allocated in December and a 5.00 purchase dated March 2206: 2,159 later months, all but one in two stretches.
        var s = new Scenario().StartingBalance(Scenario.Cash, Scenario.Nov1, 2_000)
            .Allocate(Scenario.Dec, Pot, 1_000).Spend(Scenario.Cash, new DateOnly(2206, 3, 3), 5, Pot);
        var last = new YearMonth(2206, 3);
        var result = s.Run(Nov, last);
        var history = NeedHistory.From(result, Pot, Nov);
        var need = Needs().Single(n => n.Name == name).Need;

        var take = Spare.LargestTakeLeavingLaterMonths(need, Scenario.Dec, Friday, history, last, Cents(100_000));

        Assert.Equal(Spare.LargestTakeLeavingLaterMonths(need, Scenario.Dec, Friday, HistoryReference.Eager(result, Pot, Nov), last, Cents(100_000)), take);
        Assert.True(take < Cents(100_000), "the later months must limit the take, or the test proves nothing");
        Assert.True(history.Reads <= 40, $"{history.Reads} reads of the history for {last - Scenario.Dec} later months");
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

    public static TheoryData<int> HalfWayMonths() => new() { 2026_12, 2027_01, 2027_03, 2027_04, 2027_05 };

    [Theory]
    [MemberData(nameof(HalfWayMonths))]
    public void A_need_by_a_date_with_a_half_way_date_is_judged_at_each_later_months_own_base(int viewed)
    {
        // docs/SPEC.md 2.2 "Spare" and "The half-way date": yearly 1,200.00 due 10 October 2027, top up (cycle November 2026 to
        // October 2027, half-way date 10 April 2027). The viewed month is before April, April itself or after it; May's Available
        // is lower than April's; June to September is a stretch with no data inside the same cycle; money leaves the line before
        // and after the half-way date. Checked against the search over cents and a history read month by month.
        var need = new BillNeed(Cents(120_000), new Schedule(new MonthlyOnDay(10, 12, new YearMonth(2027, 10))), new DateOnly(2026, 10, 10), Today);
        Assert.Equal(new DateOnly(2027, 4, 10), need.CycleFor(Scenario.Dec)!.HalfWay);
        var s = new Scenario().StartingBalance(Scenario.Cash, Scenario.Nov1, 9_000)
            .Allocate(Nov, Pot, 300).Allocate(Scenario.Dec, Pot, 400).Allocate(Scenario.Jan, Pot, 100)
            .Spend(Scenario.Cash, new DateOnly(2027, 3, 3), 30, Pot).Allocate(new YearMonth(2027, 3), Pot, 100)
            .Spend(Scenario.Cash, new DateOnly(2027, 4, 2), 20, Pot).Spend(Scenario.Cash, new DateOnly(2027, 4, 20), 15, Pot).Allocate(new YearMonth(2027, 4), Pot, 120)
            .Spend(Scenario.Cash, new DateOnly(2027, 5, 6), 250, Pot)
            .Spend(Scenario.Cash, new DateOnly(2027, 10, 3), 5, Scenario.Fuel);
        var last = new YearMonth(2027, 10);
        var result = s.Run(Nov, last);
        var byStretch = NeedHistory.From(result, Pot, Nov);
        var byMonth = HistoryReference.Eager(result, Pot, Nov);
        var month = new YearMonth(viewed / 100, viewed % 100);
        var limited = false;
        foreach (var cap in new long[] { 1, 2_500, 9_000, 40_000, 1_000_000 })
        {
            var expected = ReferenceLargestTake(need, month, result, last, Cents(cap));
            Assert.Equal(expected, Spare.LargestTakeLeavingLaterMonths(need, month, Friday, byStretch, last, Cents(cap)));
            Assert.Equal(expected, Spare.LargestTakeLeavingLaterMonths(need, month, Friday, byMonth, last, Cents(cap)));
            limited |= expected < Cents(cap);
        }
        Assert.True(limited, "a later month must limit the take, or the test proves nothing");
    }

    [Fact]
    public void A_half_way_date_strictly_inside_a_stretch_with_no_data_is_judged_on_both_sides_of_its_month()
    {
        // BillStretchLimit's split (docs/SPEC.md 2.4): yearly 1,200.01 due 10 October 2027, top up, half-way date 10 April 2027;
        // data only in November and December 2026 and in October 2027, so January to September 2027 is one stretch with April
        // strictly inside it; the viewed month, December, is before it. 1,200.01, so no month's figure divides evenly and every
        // month of the stretch, April's both sides, is judged.
        var need = new BillNeed(Cents(120_001), new Schedule(new MonthlyOnDay(10, 12, new YearMonth(2027, 10))), new DateOnly(2026, 10, 10), Today);
        var s = new Scenario().StartingBalance(Scenario.Cash, Scenario.Nov1, 9_000)
            .Allocate(Nov, Pot, 300).Allocate(Scenario.Dec, Pot, 400).Spend(Scenario.Cash, new DateOnly(2026, 12, 4), 20, Pot)
            .Spend(Scenario.Cash, new DateOnly(2027, 10, 3), 5, Scenario.Fuel);
        var last = new YearMonth(2027, 10);
        var result = s.Run(Nov, last);
        var history = NeedHistory.From(result, Pot, Nov);
        Assert.Equal(new YearMonth(2027, 9), history.StretchEnd(Scenario.Jan));
        var limited = false;
        foreach (var cap in new long[] { 1, 2_500, 9_000, 40_000, 1_000_000 })
        {
            var expected = ReferenceLargestTake(need, Scenario.Dec, result, last, Cents(cap));
            Assert.Equal(expected, Spare.LargestTakeLeavingLaterMonths(need, Scenario.Dec, Friday, history, last, Cents(cap)));
            limited |= expected < Cents(cap);
        }
        Assert.True(limited, "a later month must limit the take, or the test proves nothing");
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
