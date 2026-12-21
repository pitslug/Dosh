using Budgeting.Engine.BudgetMaths;
using Budgeting.Engine.Needs;
using Budgeting.Engine.Scheduling;
using Budgeting.Engine.Tests.BudgetMaths;

namespace Budgeting.Engine.Tests.Needs;

/// <summary>
/// docs/SPEC.md 2.2 and 4.15, "The half-way date" (owner, 21 December 2026): a top up need by a date with a repeating cycle of
/// more than one month counts what the line holds when the month begins up to the month of the half-way date between its two
/// dates, and after that month the line's balance on the half-way date plus what was allocated since. Money leaving before the
/// date is asked for again; money leaving from it on is not. Every budget runs through <see cref="Scenario.Run"/>, which checks
/// conservation. Each figure is Needed (<c>monthNeededCents</c>), with each earlier month's Needed allocated before it unless
/// said ("walked").
/// </summary>
public class BillNeedHalfWayDateTests
{
    private static DateOnly D(int y, int m, int d) => new(y, m, d);
    private static Money Dollars(long dollars) => Money.FromCents(dollars * 100);
    private static Money Cents(long cents) => Money.FromCents(cents);
    private const DayOfWeek Friday = DayOfWeek.Friday;
    private static readonly Guid Line = Scenario.Fuel;
    private static YearMonth M(int y, int m) => new(y, m);

    private static Scenario Funded(DateOnly from, long dollars = 50_000) => new Scenario().StartingBalance(Scenario.Cash, from, dollars);

    private static YearMonth FirstData(Scenario s) =>
        s.Allocations.Select(a => a.Month).Concat(s.Entries.Select(e => YearMonth.From(e.Date))).Min();

    private static NeedHistory History(Scenario s, YearMonth to) => NeedHistory.From(s.Run(FirstData(s), to), Line, FirstData(s));

    /// <summary>Each month's Needed, worked out after the months before have had theirs allocated (and allocates it).</summary>
    private static List<Money> Walk(Scenario s, BillNeed need, YearMonth from, YearMonth to)
    {
        var asks = new List<Money>();
        for (var m = from; m <= to; m = m.Next)
        {
            var ask = need.NeededForMonth(m, Friday, History(s, m));
            asks.Add(ask);
            if (!ask.IsZero) s.Allocations.Add(new Allocation(m, Line, ask));
        }
        return asks;
    }

    private static Money[] Each(params long[] cents) => cents.Select(Money.FromCents).ToArray();

    // ---- Gas: 300.00 every three months on the 28th (28 March, 28 June 2027); cycle April to June, D 13 May ----

    private static Schedule GasDates() => new(new MonthlyOnDay(28, 3, M(2027, 6)));
    private static BillNeed Gas(DateOnly today, NeedMode mode = NeedMode.TopUp) => new(Dollars(300), GasDates(), D(2027, 3, 28), today, mode);

    [Fact]
    public void The_half_way_date_is_the_day_half_way_between_the_two_dates_rounded_down()
    {
        Assert.Equal(D(2027, 5, 13), Gas(D(2027, 4, 1)).CycleFor(M(2027, 4))!.HalfWay);
        // Yearly 19 January 2027 to 19 January 2028: 365 days.
        var yearly = new BillNeed(Dollars(1_200), new Schedule(new MonthlyOnDay(19, 12, M(2028, 1))), D(2027, 1, 19), D(2027, 2, 1));
        Assert.Equal(D(2027, 7, 20), yearly.CycleFor(M(2027, 2))!.HalfWay);
        // Every two months, 5 December 2026 to 5 February 2027 (62 days) and 5 February to 5 April 2027 (59 days, rounded down).
        var twoMonthly = TwoMonthly(D(2027, 1, 1));
        Assert.Equal(D(2027, 1, 5), twoMonthly.CycleFor(M(2027, 1))!.HalfWay);
        Assert.Equal(D(2027, 3, 6), twoMonthly.CycleFor(M(2027, 3))!.HalfWay);
    }

    [Fact]
    public void A_cycle_of_one_month_set_aside_and_a_one_off_have_no_half_way_date()
    {
        Assert.Null(new BillNeed(Dollars(80), new Schedule(new MonthlyOnDay(30)), D(2026, 11, 30), D(2026, 12, 2)).CycleFor(Scenario.Dec)!.HalfWay);
        Assert.Null(Gas(D(2027, 4, 1), NeedMode.SetAside).CycleFor(M(2027, 4))!.HalfWay);
        var oneOff = new BillNeed(Dollars(1_200), new Schedule(new Once(D(2027, 6, 15))), D(2027, 6, 15), D(2027, 1, 1), saveFrom: M(2027, 1));
        Assert.Null(oneOff.CycleFor(M(2027, 3))!.HalfWay);
    }

    [Fact]
    public void Gas_paid_on_time_asks_100_each_month()
    {
        var s = Funded(D(2027, 3, 1)).Spend(Scenario.Cash, D(2027, 6, 28), 300, Line);
        Assert.Equal(Each(10_000, 10_000, 10_000), Walk(s, Gas(D(2027, 4, 1)), M(2027, 4), M(2027, 6)));
    }

    [Fact]
    public void Gas_with_Marchs_paid_late_on_3_April_asks_0_then_150_and_150()
    {
        // 300.00 allocated in March and not yet paid, so 300.00 is carried into April.
        var s = Funded(D(2027, 3, 1)).Allocate(M(2027, 3), Line, 300)
            .Spend(Scenario.Cash, D(2027, 4, 3), 300, Line).Spend(Scenario.Cash, D(2027, 6, 28), 300, Line);
        Assert.Equal(Each(0, 15_000, 15_000), Walk(s, Gas(D(2027, 4, 1)), M(2027, 4), M(2027, 6)));
        Assert.Equal(Money.Zero, s.Run(M(2027, 3), M(2027, 6)).Month(M(2027, 6)).Category(Line).Available);
    }

    [Fact]
    public void Gas_paid_in_part_before_the_half_way_date_settles_by_date()
    {
        // 300.00 carried into April; 100.00 paid on 3 April and 200.00 on 3 May (before 13 May).
        var s = Funded(D(2027, 3, 1)).Allocate(M(2027, 3), Line, 300)
            .Spend(Scenario.Cash, D(2027, 4, 3), 100, Line).Spend(Scenario.Cash, D(2027, 5, 3), 200, Line)
            .Spend(Scenario.Cash, D(2027, 6, 28), 300, Line);
        Assert.Equal(Each(0, 5_000, 25_000), Walk(s, Gas(D(2027, 4, 1)), M(2027, 4), M(2027, 6)));
        Assert.Equal(Money.Zero, s.Run(M(2027, 3), M(2027, 6)).Month(M(2027, 6)).Category(Line).Available);
    }

    [Fact]
    public void Gas_with_450_carried_in_asks_nothing_and_its_target_is_minus_150()
    {
        var s = Funded(D(2027, 3, 1)).Allocate(M(2027, 3), Line, 450).Spend(Scenario.Cash, D(2027, 6, 28), 300, Line);
        var need = Gas(D(2027, 4, 1));
        Assert.Equal(Dollars(-150), need.AllocationTarget(M(2027, 4), Friday, History(s, M(2027, 4))));
        Assert.Equal(Each(0, 0, 0), Walk(s, need, M(2027, 4), M(2027, 6)));
    }

    [Theory]
    [InlineData(4, 10, 10_000, 13_000, 13_000, 30_000)]
    [InlineData(5, 10, 10_000, 10_000, 16_000, 30_000)]
    [InlineData(5, 12, 10_000, 10_000, 16_000, 30_000)]
    [InlineData(5, 13, 10_000, 10_000, 10_000, 24_000)]
    [InlineData(5, 20, 10_000, 10_000, 10_000, 24_000)]
    public void Spending_before_the_half_way_date_is_asked_for_again_and_from_it_on_is_not(int month, int day, long april, long may, long june, long heldOn28June)
    {
        var s = Funded(D(2027, 3, 1)).Spend(Scenario.Cash, D(2027, month, day), 60, Line);
        Assert.Equal(Each(april, may, june), Walk(s, Gas(D(2027, 4, 1)), M(2027, 4), M(2027, 6)));
        Assert.Equal(Cents(heldOn28June), s.Run(M(2027, 3), M(2027, 6)).Month(M(2027, 6)).Category(Line).Available);
    }

    [Fact]
    public void Spending_after_the_half_way_date_is_not_asked_for_again()
    {
        // Accepted (owner, 21 December 2026): 60.00 spent from the line on 20 May is read as the date's payment made early. Cited
        // by TODO.md "Needs by a date, top up: the half-way date".
        var s = Funded(D(2027, 3, 1)).Spend(Scenario.Cash, D(2027, 5, 20), 60, Line).Spend(Scenario.Cash, D(2027, 6, 28), 300, Line);
        Assert.Equal(Each(10_000, 10_000, 10_000), Walk(s, Gas(D(2027, 4, 1)), M(2027, 4), M(2027, 6)));
        Assert.Equal(Dollars(-60), s.Run(M(2027, 3), M(2027, 6)).Month(M(2027, 6)).Category(Line).Available);
    }

    [Fact]
    public void A_payment_half_a_cycle_late_still_leaves_the_line_short()
    {
        // Accepted (owner, 21 December 2026; TODO.md "Needs by a date, top up: the half-way date"): March's 300.00 paid on
        // 20 May, after the half-way date, is read as June's paid early, so the line ends 300.00 short when June's is paid.
        var s = Funded(D(2027, 3, 1)).Allocate(M(2027, 3), Line, 300)
            .Spend(Scenario.Cash, D(2027, 5, 20), 300, Line).Spend(Scenario.Cash, D(2027, 6, 28), 300, Line);
        Assert.Equal(Each(0, 0, 0), Walk(s, Gas(D(2027, 4, 1)), M(2027, 4), M(2027, 6)));
        Assert.Equal(Dollars(-300), s.Run(M(2027, 3), M(2027, 6)).Month(M(2027, 6)).Category(Line).Available);
    }

    [Fact]
    public void Set_aside_reads_only_the_cycles_allocations_whatever_leaves_the_line()
    {
        var s = Funded(D(2027, 3, 1)).Allocate(M(2027, 3), Line, 300).Spend(Scenario.Cash, D(2027, 4, 3), 300, Line);
        Assert.Equal(Each(10_000, 10_000, 10_000), Walk(s, Gas(D(2027, 4, 1), NeedMode.SetAside), M(2027, 4), M(2027, 6)));
    }

    // ---- Every two months, 200.00 due 5 February 2027 (cycle January to February, D 5 January 2027) ----

    private static BillNeed TwoMonthly(DateOnly today) => new(Dollars(200), new Schedule(new MonthlyOnDay(5, 2, M(2027, 2))), D(2026, 12, 5), today);

    [Fact]
    public void Every_two_months_paid_on_the_date_asks_100_and_100()
    {
        var s = Funded(D(2026, 12, 1)).Spend(Scenario.Cash, D(2027, 2, 5), 200, Line);
        Assert.Equal(Each(10_000, 10_000), Walk(s, TwoMonthly(D(2027, 1, 1)), M(2027, 1), M(2027, 2)));
    }

    [Fact]
    public void Every_two_months_paid_on_20_January_after_the_half_way_date_is_not_asked_for_twice()
    {
        var s = Funded(D(2026, 12, 1)).Spend(Scenario.Cash, D(2027, 1, 20), 200, Line);
        Assert.Equal(Each(10_000, 10_000), Walk(s, TwoMonthly(D(2027, 1, 1)), M(2027, 1), M(2027, 2)));
        Assert.Equal(Dollars(-100), s.Run(M(2026, 12), M(2027, 2)).Month(M(2027, 1)).Category(Line).Available);
    }

    [Fact]
    public void Every_two_months_with_5_Februarys_paid_on_3_March_before_the_half_way_date_asks_0_then_200()
    {
        // 200.00 held through February (allocated in February), 5 February's paid on 3 March, before 6 March.
        var s = Funded(D(2027, 2, 1)).Allocate(M(2027, 2), Line, 200)
            .Spend(Scenario.Cash, D(2027, 3, 3), 200, Line).Spend(Scenario.Cash, D(2027, 4, 5), 200, Line);
        Assert.Equal(Each(0, 20_000), Walk(s, TwoMonthly(D(2027, 3, 1)), M(2027, 3), M(2027, 4)));
    }

    // ---- Yearly 1,200.00 due 19 January (cycle February to January, D 20 July) ----

    private static BillNeed Yearly(DateOnly today) => new(Dollars(1_200), new Schedule(new MonthlyOnDay(19, 12, M(2027, 1))), D(2027, 1, 19), today);

    [Fact]
    public void Yearly_paid_on_the_date_asks_100_every_month()
    {
        var s = Funded(D(2027, 2, 1)).Spend(Scenario.Cash, D(2028, 1, 19), 1_200, Line);
        Assert.All(Walk(s, Yearly(D(2027, 2, 1)), M(2027, 2), M(2028, 1)), ask => Assert.Equal(Dollars(100), ask));
    }

    [Fact]
    public void Yearly_paid_each_December_asks_as_before_100_then_91_67_and_91_66()
    {
        var s = Funded(D(2027, 2, 1)).Spend(Scenario.Cash, D(2027, 12, 10), 1_200, Line).Spend(Scenario.Cash, D(2028, 12, 10), 1_200, Line);
        var asks = Walk(s, Yearly(D(2027, 2, 1)), M(2027, 2), M(2029, 1));
        var expected = Enumerable.Repeat(10_000L, 12).Concat(Enumerable.Repeat(9_167L, 8)).Concat(Enumerable.Repeat(9_166L, 4)).Select(Money.FromCents);
        Assert.Equal(expected, asks);
        var run = s.Run(M(2027, 2), M(2028, 1));
        Assert.Equal(Dollars(-100), run.Month(M(2027, 12)).Category(Line).Available);
        Assert.Equal(Dollars(100), run.Month(M(2028, 1)).Category(Line).Available);
    }

    [Fact]
    public void Yearly_paid_late_on_2_February_asks_0_then_109_10_then_109_09()
    {
        var s = Funded(D(2027, 1, 1)).Allocate(M(2027, 1), Line, 1_200).Spend(Scenario.Cash, D(2027, 2, 2), 1_200, Line);
        var asks = Walk(s, Yearly(D(2027, 2, 1)), M(2027, 2), M(2028, 1));
        Assert.Equal(Each(0, 10_910).Concat(Enumerable.Repeat(Cents(10_909), 10)), asks);
    }

    // ---- Quarterly 420.00 due 19 January (cycle November to January, D 4 December) ----

    private static BillNeed Quarterly(DateOnly today, NeedMode mode = NeedMode.TopUp) =>
        new(Dollars(420), new Schedule(new MonthlyOnDay(19, 3, Scenario.Jan)), D(2026, 10, 19), today, mode);

    [Theory]
    [InlineData(28, 14_000)]
    [InlineData(2, 42_000)]
    public void Quarterly_paid_in_December_asks_140_after_the_half_way_date_and_420_before_it(int day, long january)
    {
        var s = Funded(Scenario.Nov1).Allocate(Scenario.Nov, Line, 140).Allocate(Scenario.Dec, Line, 140).Spend(Scenario.Cash, D(2026, 12, day), 420, Line);
        Assert.Equal(Cents(january), Quarterly(D(2027, 1, 1)).NeededForMonth(Scenario.Jan, Friday, History(s, Scenario.Jan)));
        Assert.Equal(Dollars(140), Quarterly(D(2027, 1, 1), NeedMode.SetAside).NeededForMonth(Scenario.Jan, Friday, History(s, Scenario.Jan)));
    }

    [Fact]
    public void A_date_paid_before_the_half_way_date_is_asked_for_again_never_short()
    {
        // Paid on 2 December with 140.00 allocated in November and December: January asks 420.00, which carries into the next
        // cycle, so February to April ask nothing and the line holds 0.00 after 19 April's payment. Cited by TODO.md.
        var s = Funded(Scenario.Nov1).Allocate(Scenario.Nov, Line, 140).Allocate(Scenario.Dec, Line, 140)
            .Spend(Scenario.Cash, D(2026, 12, 2), 420, Line).Spend(Scenario.Cash, D(2027, 4, 19), 420, Line);
        Assert.Equal(Each(42_000, 0, 0, 0), Walk(s, Quarterly(D(2027, 1, 1)), Scenario.Jan, M(2027, 4)));
        Assert.Equal(Money.Zero, s.Run(Scenario.Nov, M(2027, 4)).Month(M(2027, 4)).Category(Line).Available);
    }

    [Fact]
    public void Quarterly_paid_on_20_November_with_only_Novembers_140_asks_210_and_210()
    {
        var s = Funded(Scenario.Nov1).Allocate(Scenario.Nov, Line, 140).Spend(Scenario.Cash, D(2026, 11, 20), 420, Line);
        Assert.Equal(Each(21_000, 21_000), Walk(s, Quarterly(D(2026, 12, 1)), Scenario.Dec, Scenario.Jan));
    }

    // ---- A cycle of one month is unchanged ----

    [Fact]
    public void A_monthly_need_gives_the_1_December_figures_with_a_payment_on_any_day()
    {
        var need = new BillNeed(Dollars(80), new Schedule(new MonthlyOnDay(30)), D(2026, 11, 30), D(2026, 12, 2));
        for (var day = 1; day <= 30; day++)
            foreach (var month in new[] { Scenario.Nov, Scenario.Dec })
            {
                var s = Funded(Scenario.Nov1).Allocate(Scenario.Nov, Line, 100).Spend(Scenario.Cash, D(month.Year, month.Month, day), 70, Line);
                var history = History(s, Scenario.Jan);
                foreach (var m in new[] { Scenario.Dec, Scenario.Jan })
                    Assert.Equal((Dollars(80) - history.CarryInto(m)).ClampToZero(), need.NeededForMonth(m, Friday, history));
            }
    }

    [Fact]
    public void A_monthly_need_late_payment_leaves_the_line_short_once()
    {
        // Accepted (TODO.md "Needs by a date, top up: the half-way date"): 80.00 on the 30th, November's paid on 2 December.
        var s = Funded(Scenario.Nov1).Allocate(Scenario.Nov, Line, 80)
            .Spend(Scenario.Cash, D(2026, 12, 2), 80, Line).Spend(Scenario.Cash, D(2026, 12, 30), 80, Line);
        var need = new BillNeed(Dollars(80), new Schedule(new MonthlyOnDay(30)), D(2026, 11, 30), D(2026, 12, 2));
        Assert.Equal(Each(0, 8_000), Walk(s, need, Scenario.Dec, Scenario.Jan));
        Assert.Equal(Dollars(-80), s.Run(Scenario.Nov, Scenario.Jan).Month(Scenario.Dec).Category(Line).Available);
    }

    // ---- The first cycle after a need is set up ----

    [Theory]
    [InlineData(0, 38_000)]
    [InlineData(200, 31_334)]
    public void Rates_set_up_on_1_December_count_the_line_on_15_November(long heldOnTheDate, long december)
    {
        var rates = new BillNeed(Dollars(1_140), new Schedule(new MonthlyOnDay(15, 6, Scenario.Feb)), D(2027, 2, 15), D(2026, 12, 1));
        Assert.Equal(D(2026, 11, 15), rates.CycleFor(Scenario.Dec)!.HalfWay);
        var s = Funded(Scenario.Nov1).Allocate(Scenario.Nov, Line, heldOnTheDate + 50).Spend(Scenario.Cash, D(2026, 11, 3), 50, Line);
        // Spent after 15 November and before December: read as the date's payment made early (a weakness, SPEC 4.15).
        s.Spend(Scenario.Cash, D(2026, 11, 20), heldOnTheDate / 2, Line);
        Assert.Equal(Cents(december), rates.NeededForMonth(Scenario.Dec, Friday, History(s, Scenario.Dec)));
    }

    // ---- Covering money: a late payment shows the day it lands ----

    [Fact]
    public void Covering_money_before_the_half_way_date_is_the_lines_Available_now_and_from_it_the_balance_on_the_date()
    {
        var s = Funded(D(2027, 3, 1)).Allocate(M(2027, 3), Line, 300).Spend(Scenario.Cash, D(2027, 4, 3), 300, Line)
            .Allocate(M(2027, 5), Line, 150).Allocate(M(2027, 6), Line, 150);
        var run = s.Run(M(2027, 3), M(2027, 6));
        var history = NeedHistory.From(run, Line, M(2027, 3));
        Money Covering(DateOnly today) => Gas(today).CoveringMoney(history, run.Month(YearMonth.From(today)).Category(Line).Available);
        Assert.Equal(Money.Zero, Covering(D(2027, 4, 3)));
        Assert.Equal(Dollars(150), Covering(D(2027, 5, 1)));
        Assert.Equal(Dollars(150), Covering(D(2027, 5, 13)));
        Assert.Equal(Dollars(300), Covering(D(2027, 6, 1)));
    }

    // ---- Funding a period reaching a second month of the same cycle (SPEC 2.3) ----

    [Fact]
    public void The_fortnight_from_28_December_adds_100_to_December_and_40_to_January_read_after_Decembers_add()
    {
        var need = new BillNeed(Dollars(300), new Schedule(new MonthlyOnDay(28, 3, M(2027, 2))), D(2026, 11, 28), D(2026, 12, 28));
        Assert.Equal(D(2027, 1, 13), need.CycleFor(Scenario.Dec)!.HalfWay);
        var s = Funded(Scenario.Nov1);
        var history = NeedHistory.From(s.Run(Scenario.Nov, Scenario.Jan), Line, Scenario.Nov);
        var parts = PeriodFunding.Through(need, history, Scenario.Dec, D(2027, 1, 10), Friday);
        Assert.Equal(new[] { new PeriodPart(Scenario.Dec, Dollars(100)), new PeriodPart(Scenario.Jan, Dollars(40)) }, parts);
    }

    [Fact]
    public void The_fortnight_from_25_January_reads_February_after_the_turn_through_Januarys_add()
    {
        // February is after the half-way date's month (D 13 January 2027), so its Counted is the balance on the date, which
        // holds January's allocation: read after January's 100.00 is added, February asks 100.00 and its first share is 25.00.
        var need = new BillNeed(Dollars(300), new Schedule(new MonthlyOnDay(28, 3, M(2027, 2))), D(2026, 11, 28), D(2027, 1, 25));
        var s = Funded(Scenario.Nov1).Allocate(Scenario.Dec, Line, 100);
        var history = NeedHistory.From(s.Run(Scenario.Nov, Scenario.Feb), Line, Scenario.Nov);
        var parts = PeriodFunding.Through(need, history, Scenario.Jan, D(2027, 2, 7), Friday);
        Assert.Equal(new[] { new PeriodPart(Scenario.Jan, Dollars(100)), new PeriodPart(Scenario.Feb, Dollars(25)) }, parts);
    }

    // ---- Dated activity is read only for a need with a half-way date ----

    [Fact]
    public void A_budget_whose_needs_have_no_half_way_date_reads_no_dates()
    {
        var s = RandomBudgets.Make(7);
        var result = s.Run(Scenario.Nov, M(2027, 6));
        var history = NeedHistory.From(result, Line, Scenario.Nov);
        var today = D(2026, 12, 5);
        Need[] needs =
        [
            new WeeklyNeed(Dollars(25)), new MonthlyNeed(Dollars(80)),
            new BillNeed(Dollars(28), new Schedule(new MonthlyOnDay(15)), D(2026, 11, 15), today),
            new BillNeed(Dollars(420), new Schedule(new MonthlyOnDay(19, 3, Scenario.Jan)), D(2026, 10, 19), today, NeedMode.SetAside),
            new BillNeed(Dollars(900), new Schedule(new Once(D(2027, 3, 15))), D(2027, 3, 15), today, saveFrom: Scenario.Dec),
        ];
        foreach (var need in needs)
            for (var m = Scenario.Nov; m <= M(2027, 6); m = m.Next)
            {
                need.NeededForMonth(m, Friday, history);
                Spare.LargestTakeLeavingLaterMonths(need, m, Friday, history, M(2027, 6), Dollars(1_000));
                if (need is BillNeed bill) bill.CoveringMoney(history, Dollars(10));
            }
        Assert.False(result.Prepared!.DatedActivityRead);

        new BillNeed(Dollars(420), new Schedule(new MonthlyOnDay(19, 3, Scenario.Jan)), D(2026, 10, 19), today).NeededForMonth(Scenario.Jan, Friday, history);
        Assert.True(result.Prepared!.DatedActivityRead);
    }

    // ---- Explain panel ----

    [Fact]
    public void Assigned_is_counted_plus_the_months_allocation()
    {
        var s = Funded(D(2027, 3, 1)).Allocate(M(2027, 3), Line, 300).Spend(Scenario.Cash, D(2027, 4, 3), 100, Line)
            .Spend(Scenario.Cash, D(2027, 5, 3), 200, Line).Allocate(M(2027, 5), Line, 50).Allocate(M(2027, 6), Line, 250);
        var cycle = Gas(D(2027, 6, 1)).CycleFor(M(2027, 6), History(s, M(2027, 6)))!;
        Assert.Equal(Dollars(50), cycle.Counted);
        Assert.Equal(Dollars(300), cycle.Assigned);
    }
}
