using Budgeting.Engine.Needs;
using Budgeting.Engine.Scheduling;
using Budgeting.Engine.Tests.BudgetMaths;

namespace Budgeting.Engine.Tests.Needs;

/// <summary>
/// SPEC 2.2, a need by a date that does not repeat (owner, 6 December 2026): one date, saved for from a "Save from" month.
/// Its cycle runs from the earlier of the save-from month and the due month to the due month, and every other rule of a
/// need by a date is unchanged. Every budget runs through <see cref="Scenario.Run"/>, which checks conservation, and the
/// worked figures are asserted with the payment absent, early and late. Invented figures.
/// </summary>
public class OneOffNeedTests
{
    private static DateOnly D(int y, int m, int d) => new(y, m, d);
    private static Money Dollars(long dollars) => Money.FromCents(dollars * 100);
    private const DayOfWeek Friday = DayOfWeek.Friday;
    private static readonly Guid Line = Scenario.Fuel;

    private static readonly YearMonth Dec = Scenario.Dec;
    private static readonly YearMonth Jan = Scenario.Jan;
    private static readonly YearMonth Feb = Scenario.Feb;
    private static readonly YearMonth Mar = new(2027, 3);
    private static readonly YearMonth Apr = new(2027, 4);
    private static readonly YearMonth May = new(2027, 5);
    private static readonly YearMonth Jun = new(2027, 6);
    private static readonly YearMonth Jul = new(2027, 7);

    private static readonly DateOnly Due = new(2027, 6, 15);

    /// <summary>1,200.00 due 15 June 2027, saved for from the month given.</summary>
    private static BillNeed Holiday(YearMonth saveFrom, DateOnly today, NeedMode mode = NeedMode.TopUp) =>
        new(Dollars(1200), new Schedule(new Once(Due)), Due, today, mode, saveFrom);

    private static Scenario Funded(DateOnly from) => new Scenario().StartingBalance(Scenario.Cash, from, 10_000);

    private static YearMonth FirstDataMonth(Scenario s) =>
        s.Allocations.Select(a => a.Month).Concat(s.Entries.Select(e => YearMonth.From(e.Date))).Min();

    private static NeedHistory History(Scenario s, YearMonth to) => NeedHistory.From(s.Run(FirstDataMonth(s), to), Line, FirstDataMonth(s));

    public enum Paid { Never, Early, Late }

    private static Scenario Pay(Scenario s, Paid paid)
    {
        if (paid == Paid.Early) s.Spend(Scenario.Cash, D(2027, 5, 20), 1200, Line);
        if (paid == Paid.Late) s.Spend(Scenario.Cash, D(2027, 7, 2), 1200, Line);
        return s;
    }

    // ---- The worked examples ----

    [Theory]
    [InlineData(Paid.Never)]
    [InlineData(Paid.Early)]
    [InlineData(Paid.Late)]
    public void A_one_off_of_1200_due_in_June_saved_for_from_January_asks_200_in_January(Paid paid)
    {
        var s = Pay(Funded(Scenario.Nov1), paid);
        var need = Holiday(Jan, D(2026, 12, 6));
        var history = History(s, Jul);
        var cycle = need.CycleFor(Jan)!;
        Assert.Equal((Jan, Jun, Due, 6, 1), (cycle.Start, cycle.End, cycle.Due, cycle.MonthsLeft, cycle.DueCount));
        Assert.Equal(Dollars(200), need.NeededForMonth(Jan, Friday, history));
    }

    [Theory]
    [InlineData(Paid.Never)]
    [InlineData(Paid.Early)]
    [InlineData(Paid.Late)]
    public void With_200_allocated_each_month_June_asks_200_and_July_asks_nothing(Paid paid)
    {
        var s = Funded(Scenario.Nov1);
        foreach (var m in new[] { Jan, Feb, Mar, Apr, May }) s.Allocate(m, Line, 200);
        Pay(s, paid);
        var history = History(s, Jul);
        var need = Holiday(Jan, D(2027, 6, 1));
        foreach (var m in new[] { Jan, Feb, Mar, Apr, May, Jun })
            Assert.Equal(Dollars(200), need.NeededForMonth(m, Friday, history));
        Assert.Null(need.CycleFor(Jul));
        Assert.Equal(Money.Zero, need.NeededForMonth(Jul, Friday, history));
    }

    [Theory]
    [InlineData(Paid.Never)]
    [InlineData(Paid.Early)]
    [InlineData(Paid.Late)]
    public void Set_up_in_March_saving_from_January_with_nothing_allocated_March_asks_300(Paid paid)
    {
        var s = Pay(Funded(D(2027, 1, 1)), paid);
        var need = Holiday(Jan, D(2027, 3, 4));
        Assert.Equal(Dollars(300), need.NeededForMonth(Mar, Friday, History(s, Jul)));
    }

    [Theory]
    [InlineData(Paid.Never)]
    [InlineData(Paid.Early)]
    [InlineData(Paid.Late)]
    public void Top_up_with_500_carried_into_January_asks_116_67_and_set_aside_asks_200(Paid paid)
    {
        var s = Pay(Funded(Scenario.Nov1).Allocate(Dec, Line, 500), paid);
        var history = History(s, Jul);
        Assert.Equal(Money.FromCents(11667), Holiday(Jan, D(2026, 12, 6)).NeededForMonth(Jan, Friday, history));
        Assert.Equal(Dollars(200), Holiday(Jan, D(2026, 12, 6), NeedMode.SetAside).NeededForMonth(Jan, Friday, history));
    }

    [Fact]
    public void A_month_before_the_save_from_month_is_in_no_cycle_and_asks_nothing()
    {
        var s = Funded(Scenario.Nov1);
        var need = Holiday(Feb, D(2026, 12, 6));
        Assert.Null(need.CycleFor(Jan));
        Assert.Equal(Money.Zero, need.NeededForMonth(Jan, Friday, History(s, Jul)));
        Assert.Equal(Feb, need.CycleFor(Feb)!.Start);
    }

    [Fact]
    public void A_save_from_month_after_the_due_month_makes_the_due_month_its_whole_cycle()
    {
        // The write refuses it; stored data that holds it still reads.
        var need = Holiday(new YearMonth(2027, 9), D(2026, 12, 6));
        var cycle = need.CycleFor(Jun)!;
        Assert.Equal((Jun, Jun, 1), (cycle.Start, cycle.End, cycle.MonthsLeft));
        Assert.Null(need.CycleFor(May));
    }

    [Fact]
    public void Changing_today_never_changes_a_one_offs_months_figure()
    {
        var s = Funded(Scenario.Nov1).Allocate(Jan, Line, 150);
        var history = History(s, Jul);
        var figures = new[] { D(2026, 12, 1), D(2027, 3, 1), D(2027, 6, 15), D(2027, 8, 1) }
            .Select(today => Holiday(Jan, today).NeededForMonth(Mar, Friday, history)).Distinct().ToList();
        Assert.Equal([Money.FromCents(26250)], figures); // (1,200.00 - 150.00) / 4
    }

    // ---- Shape ----

    [Fact]
    public void A_save_from_month_goes_only_with_a_one_off_and_a_one_off_needs_one()
    {
        Assert.ThrowsAny<ArgumentException>(() => new BillNeed(Dollars(1), new Schedule(new MonthlyOnDay(15)), Due, Due, NeedMode.TopUp, Jan));
        Assert.ThrowsAny<ArgumentException>(() => new BillNeed(Dollars(1), new Schedule(new Once(Due)), Due, Due));
        Assert.ThrowsAny<ArgumentException>(() => new BillNeed(Dollars(1), new Schedule(new Once(Due)), Due, Due, NeedMode.TopUp, default(YearMonth)));
    }

    // ---- Plan ----

    [Fact]
    public void A_one_offs_plan_is_the_amount_spread_over_its_cycle_and_nothing_outside_it()
    {
        var need = Holiday(Jan, D(2026, 12, 6));
        foreach (var m in new[] { Jan, Feb, Mar, Apr, May, Jun })
            Assert.Equal(Dollars(200), need.PlanFigure(Scale.Month, m));
        Assert.Equal(Money.Zero, need.PlanFigure(Scale.Month, Dec));
        Assert.Equal(Money.Zero, need.PlanFigure(Scale.Month, Jul));
        // At the week: the month figure times 12 / 52.
        Assert.Equal(Money.FromCents(4615), need.PlanFigure(Scale.Week, Jan));
        // Without a month it happens no times a year.
        Assert.Equal(Money.Zero, need.PlanFigure(Scale.Month));
        // Set up late, the plan is still the whole cycle's share: the catching up is Needed's.
        Assert.Equal(Dollars(200), Holiday(Jan, D(2027, 3, 4)).PlanFigure(Scale.Month, Mar));
    }

    [Fact]
    public void A_one_offs_plan_rounds_its_share_up_to_the_cent()
    {
        var need = new BillNeed(Dollars(1000), new Schedule(new Once(D(2027, 3, 1))), D(2027, 3, 1), D(2026, 12, 6), NeedMode.TopUp, Jan);
        Assert.Equal(Money.FromCents(33334), need.PlanFigure(Scale.Month, Feb));
        Assert.Equal(Money.FromCents(33334), PeriodFunding.PlanMonthForFunding(need, Feb));
    }

    [Fact]
    public void A_repeating_need_by_a_date_keeps_its_plan_whatever_the_month()
    {
        var rates = new BillNeed(Dollars(1140), new Schedule(new MonthlyOnDay(15, 6, Feb)), D(2027, 2, 15), D(2026, 12, 1));
        Assert.Equal(Dollars(190), rates.PlanFigure(Scale.Month, Jul));
        Assert.Equal(Dollars(190), PeriodFunding.PlanMonthForFunding(rates, Jul));
    }

    // ---- What is still to come ----

    [Fact]
    public void Next_due_and_what_falls_due_count_the_one_date_until_it_passes()
    {
        var before = Holiday(Jan, D(2027, 3, 10));
        Assert.Equal(Due, before.NextDue());
        Assert.Equal(Dollars(1200), before.DueInPeriod(new DatePeriod(D(2027, 6, 14), D(2027, 6, 20)), Friday));
        Assert.Equal(Money.Zero, before.DueInPeriod(new DatePeriod(D(2027, 6, 7), D(2027, 6, 13)), Friday));
        var after = Holiday(Jan, D(2027, 6, 16));
        Assert.Null(after.NextDue());
        Assert.Equal(Money.Zero, after.DueInPeriod(new DatePeriod(D(2027, 6, 14), D(2027, 6, 20)), Friday));
    }

    [Fact]
    public void Covering_money_is_what_was_assigned_since_the_save_from_month_and_before_it_the_balance_held()
    {
        var s = Funded(Scenario.Nov1).Allocate(Dec, Line, 50).Allocate(Jan, Line, 200).Allocate(Feb, Line, 200).Allocate(Mar, Line, 200);
        var history = History(s, Jul);
        // Inside the cycle (today 10 March): the 50.00 carried into January, and January to March's allocations.
        Assert.Equal(Dollars(650), Holiday(Jan, D(2027, 3, 10)).CoveringMoney(history, Dollars(650)));
        // Before the cycle begins (today 10 December, saving from January): the balance held now.
        Assert.Equal(Dollars(50), Holiday(Jan, D(2026, 12, 10)).CoveringMoney(history, Dollars(50)));
    }

    [Fact]
    public void Funding_a_month_of_a_one_off_adds_its_needed_and_fund_to_plan_is_the_same()
    {
        var s = Funded(D(2027, 1, 1));
        var need = Holiday(Jan, D(2027, 3, 4));
        var history = History(s, Jul);
        Assert.Equal([new PeriodPart(Mar, Dollars(300))], PeriodFunding.Through(need, history, Mar, Mar.Last, Friday));
        Assert.Equal([new PeriodPart(Mar, Dollars(300))], PeriodFunding.PlanThrough(need, history, Mar, Mar.Last, Friday));
    }

    // ---- Spare ----

    private static Money SpareOf(Scenario s, BillNeed need, YearMonth month, YearMonth last)
    {
        var first = FirstDataMonth(s);
        var result = s.Run(first, last);
        var history = NeedHistory.From(result, Line, first);
        var lowest = result.Months.Where(m => m.Month >= month).Min(m => m.Category(Line).Available.Cents);
        return Spare.For(need, month, Friday, history, history.AllocatedIn(month), Money.FromCents(lowest), last);
    }

    [Theory]
    [InlineData(NeedMode.TopUp, 200)]
    [InlineData(NeedMode.SetAside, 500)]
    public void Spare_before_a_one_offs_save_from_month_is_limited_by_what_its_cycle_counts(NeedMode mode, long dollars)
    {
        // Saving from February: January's 500.00 carries into the cycle. With top up a take lowers what February to June
        // count, and the over-covered later months allow 200.00 (March's 150.00 still covers ceiling((400 + t) / 4) up to
        // t = 200); with set aside the carry is not counted, so the take is limited only by what January holds.
        var s = Funded(Scenario.Nov1).Allocate(Jan, Line, 500).Allocate(Feb, Line, 300);
        foreach (var m in new[] { Mar, Apr, May, Jun }) s.Allocate(m, Line, 150);
        var need = Holiday(Feb, D(2027, 1, 5), mode);
        Assert.Equal(Dollars(dollars), SpareOf(s, need, Jan, Jun));
    }

    [Fact]
    public void Spare_inside_a_one_offs_cycle_is_nothing_when_every_later_month_holds_exactly_its_share()
    {
        var s = Funded(Scenario.Nov1).Allocate(Jan, Line, 300);
        foreach (var m in new[] { Feb, Mar, Apr, May, Jun }) s.Allocate(m, Line, 180);
        Assert.Equal(Money.Zero, SpareOf(s, Holiday(Jan, D(2027, 1, 5)), Jan, Jun));
    }
}
