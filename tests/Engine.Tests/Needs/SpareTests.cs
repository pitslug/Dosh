using Budgeting.Engine.BudgetMaths;
using Budgeting.Engine.Needs;
using Budgeting.Engine.Scheduling;
using Budgeting.Engine.Tests.BudgetMaths;

namespace Budgeting.Engine.Tests.Needs;

/// <summary>
/// A category's spare money (owner, 3 December 2026; docs/SPEC.md 2.2, "Spare"): what fund underfunded may take from it
/// for other categories. With no need, the lowest Available it has from the viewed month through the last month with
/// data, never below zero; with a need, the smaller of that and what the month's allocation is above the need's
/// allocation target. Taking it sends no month below zero and lowers no month's Unallocated. Every budget runs through
/// <see cref="Scenario.Run"/>, which checks conservation. Friday weeks: December 2026 has four Fridays, January 2027 five.
/// Invented figures.
/// </summary>
public class SpareTests
{
    private static DateOnly D(int y, int m, int d) => new(y, m, d);
    private static Money Dollars(long dollars) => Money.FromCents(dollars * 100);
    private const DayOfWeek Friday = DayOfWeek.Friday;
    private static readonly Guid Pot = Scenario.Groceries;
    private static readonly Guid Other = Scenario.Fuel;
    private static readonly YearMonth Nov = Scenario.Nov;
    private static readonly YearMonth Dec = Scenario.Dec;
    private static readonly YearMonth Jan = Scenario.Jan;
    private static readonly YearMonth Feb = Scenario.Feb;

    private static Scenario Opened() => new Scenario().StartingBalance(Scenario.Cash, Scenario.Nov1, 2_000);

    /// <summary>The source's spare in the month, from a run that reaches every data month (Nov to Feb).</summary>
    private static Money SpareOf(Scenario s, Guid source, YearMonth month, Need? need)
    {
        var result = s.Run(Nov, Feb);
        var history = NeedHistory.From(result, source, Nov);
        var lowest = result.Months.Where(m => m.Month >= month).Min(m => m.Category(source).Available.Cents);
        return Spare.For(need, month, Friday, history, history.AllocatedIn(month), Money.FromCents(lowest), LastDataMonth(s));
    }

    private static YearMonth LastDataMonth(Scenario s) =>
        s.Allocations.Select(a => a.Month).Concat(s.Entries.Select(e => YearMonth.From(e.Date))).Max();

    /// <summary>The need's Underfunded in each month after <paramref name="month"/> through the last month with data.</summary>
    private static long[] UnderfundedAfter(Scenario s, Need need, YearMonth month)
    {
        var history = NeedHistory.From(s.Run(Nov, Feb), Pot, Nov);
        var figures = new List<long>();
        for (var m = month.Next; m <= LastDataMonth(s); m = m.Next)
            figures.Add(need.Underfunded(m, Friday, history, history.AllocatedIn(m)).Cents);
        return figures.ToArray();
    }

    /// <summary>
    /// Moves <paramref name="take"/> from the source to the target in the month, as fund underfunded from a category does,
    /// and checks money stays put: no month from the viewed one on has a lower Unallocated, and the source's Available is
    /// below zero in none. Conservation is checked by <see cref="Scenario.Run"/> on both runs.
    /// </summary>
    private static Scenario TakeAndCheck(Scenario s, Guid source, Guid target, YearMonth month, Money take)
    {
        var before = s.Run(Nov, Feb);
        var after = new Scenario();
        after.Entries.AddRange(s.Entries);
        after.Allocations.AddRange(s.Allocations);
        after.Allocations.Add(new Allocation(month, source, -take));
        after.Allocations.Add(new Allocation(month, target, take));
        var run = after.Run(Nov, Feb);
        foreach (var m in run.Months.Where(m => m.Month >= month))
        {
            Assert.True(m.Unallocated >= before.Month(m.Month).Unallocated, $"Unallocated fell in {m.Month}");
            Assert.False(m.Category(source).Available.IsNegative, $"The source went below zero in {m.Month}");
        }
        return after;
    }

    // ---- With no need: the lowest Available from the month on ----

    [Fact]
    public void A_pot_with_no_need_offers_the_lowest_Available_it_has_from_the_month_on()
    {
        // 500.00 in November, 400.00 moved out in January: it holds 500.00, 500.00, then 100.00.
        var s = Opened().Allocate(Nov, Pot, 500).Allocate(Jan, Pot, -400);
        var spare = SpareOf(s, Pot, Nov, need: null);
        Assert.Equal(Dollars(100), spare);
        TakeAndCheck(s, Pot, Other, Nov, spare);
    }

    [Fact]
    public void A_pot_with_no_need_and_nothing_later_offers_what_it_holds()
    {
        var s = Opened().Allocate(Nov, Pot, 300).Spend(Scenario.Cash, Scenario.Nov15, 120, Pot);
        var spare = SpareOf(s, Pot, Nov, need: null);
        Assert.Equal(Dollars(180), spare);
        TakeAndCheck(s, Pot, Other, Nov, spare);
    }

    [Fact]
    public void A_pot_below_zero_in_a_later_month_offers_nothing()
    {
        var s = Opened().Allocate(Nov, Pot, 100).Spend(Scenario.Cash, Scenario.Jan10, 150, Pot);
        Assert.Equal(Money.Zero, SpareOf(s, Pot, Nov, need: null));
    }

    // ---- With a need: the 'or' rule, each clause on its own ----

    [Fact]
    public void Only_the_forward_cap_binds_when_a_later_month_takes_money_out()
    {
        // 50.00 a month, set aside: November's target is 50.00, so 450.00 is above it, but January keeps only 100.00 of it.
        // Set aside never counts money carried in, so no later month's Underfunded moves with the take. (Until 3 December
        // 2026 this was a top up need; since then a later month binds it, below.)
        var s = Opened().Allocate(Nov, Pot, 500).Allocate(Jan, Pot, -400);
        var need = new MonthlyNeed(Dollars(50), NeedMode.SetAside);
        var spare = SpareOf(s, Pot, Nov, need);
        Assert.Equal(Dollars(100), spare);
        TakeAndCheck(s, Pot, Other, Nov, spare);

        // With top up, January counts what is carried in: it holds 100.00 against its 50.00, so only 50.00 can go.
        var topUp = new MonthlyNeed(Dollars(50));
        Assert.Equal(Dollars(50), SpareOf(s, Pot, Nov, topUp));
        Assert.Equal(UnderfundedAfter(s, topUp, Nov), UnderfundedAfter(TakeAndCheck(s, Pot, Other, Nov, Dollars(50)), topUp, Nov));
    }

    [Fact]
    public void Only_the_target_binds_for_a_quarterly_need_by_a_date_part_funded()
    {
        // 420.00 a quarter by 19 January: the cycle is November to January and nothing went in in November, so December
        // asks 210.00. 140.00 is allocated: it holds money in every month, but none of it is above the target.
        var s = Opened().Allocate(Dec, Pot, 140);
        var need = new BillNeed(Dollars(420), new Schedule(new MonthlyOnDay(19, 3, Jan)), D(2026, 10, 19), D(2026, 12, 9));
        Assert.Equal(Money.Zero, SpareOf(s, Pot, Dec, need));
    }

    [Fact]
    public void A_need_offers_what_its_allocation_is_above_its_target()
    {
        var s = Opened().Allocate(Dec, Pot, 200);
        var need = new MonthlyNeed(Dollars(80));
        var spare = SpareOf(s, Pot, Dec, need);
        Assert.Equal(Dollars(120), spare);
        TakeAndCheck(s, Pot, Other, Dec, spare);
    }

    [Fact]
    public void A_top_up_need_counts_money_carried_in_beyond_its_figure_as_spare()
    {
        // 700.00 carried into December against 100.00 (25.00 a week, four Fridays): the target is -600.00, so with nothing
        // allocated in December 600.00 is spare.
        var s = Opened().Allocate(Nov, Pot, 700);
        var need = new WeeklyNeed(Dollars(25));
        var spare = SpareOf(s, Pot, Dec, need);
        Assert.Equal(Dollars(600), spare);
        TakeAndCheck(s, Pot, Other, Dec, spare);
    }

    [Fact]
    public void A_source_with_anything_spare_is_never_underfunded_before_or_after_the_take()
    {
        foreach (var (need, november, december) in new (Need, long, long)[]
        {
            (new MonthlyNeed(Dollars(80)), 0, 200),
            (new WeeklyNeed(Dollars(25)), 700, -50),
            (new FortnightlyNeed(Dollars(120)), 100, 400),
            (new MonthlyNeed(Dollars(80), NeedMode.SetAside), 300, 150),
        })
        {
            var s = Opened();
            if (november != 0) s.Allocate(Nov, Pot, november);
            if (december != 0) s.Allocate(Dec, Pot, december);
            var spare = SpareOf(s, Pot, Dec, need);
            Assert.True(spare > Money.Zero);
            Assert.Equal(Money.Zero, UnderfundedInDecember(need, s));
            var after = TakeAndCheck(s, Pot, Other, Dec, spare);
            Assert.Equal(Money.Zero, UnderfundedInDecember(need, after));
            Assert.Equal(Money.Zero, SpareOf(after, Pot, Dec, need));
        }
    }

    private static Money UnderfundedInDecember(Need need, Scenario s)
    {
        var history = NeedHistory.From(s.Run(Nov, Feb), Pot, Nov);
        return need.Underfunded(Dec, Friday, history, history.AllocatedIn(Dec));
    }

    // ---- No later month becomes more underfunded (owner, 3 December 2026) ----

    [Fact]
    public void A_take_that_would_leave_a_later_month_underfunded_is_not_spare()
    {
        // 25.00 a week, top up. November: 700.00 allocated and unspent. December (four Fridays, 100.00) has 600.00 moved out,
        // so it holds exactly its 100.00 and is not underfunded. Anything taken from November comes off what December
        // carries in and leaves December short by as much, so nothing is spare (until 3 December 2026: 100.00, the lowest
        // Available from November on).
        var s = Opened().Allocate(Nov, Pot, 700).Allocate(Dec, Pot, -600);
        var need = new WeeklyNeed(Dollars(25));
        Assert.Equal(new long[] { 0 }, UnderfundedAfter(s, need, Nov));
        Assert.Equal(Money.Zero, SpareOf(s, Pot, Nov, need));
    }

    [Fact]
    public void Only_the_later_month_binds_when_it_holds_a_little_more_than_its_need()
    {
        // As above with 500.00 moved out of December: it holds 200.00 against its 100.00, so 100.00 can be taken from
        // November and no more, although November's allocation is 600.00 above its target and it holds 200.00 from then on.
        var s = Opened().Allocate(Nov, Pot, 700).Allocate(Dec, Pot, -500);
        var need = new WeeklyNeed(Dollars(25));
        var spare = SpareOf(s, Pot, Nov, need);
        Assert.Equal(Dollars(100), spare);
        var after = TakeAndCheck(s, Pot, Other, Nov, spare);
        Assert.Equal(UnderfundedAfter(s, need, Nov), UnderfundedAfter(after, need, Nov));
        Assert.Equal(Money.Zero, SpareOf(after, Pot, Nov, need));
    }

    [Fact]
    public void A_later_month_already_underfunded_by_its_own_allocation_does_not_bind()
    {
        // 80.00 a month, set aside: money carried in never counts, so December's Underfunded (180.00, with 100.00 moved out)
        // does not move whatever November gives up, and the forward cap binds as before: December holds 200.00.
        var s = Opened().Allocate(Nov, Pot, 300).Allocate(Dec, Pot, -100);
        var need = new MonthlyNeed(Dollars(80), NeedMode.SetAside);
        Assert.Equal(new long[] { 18_000 }, UnderfundedAfter(s, need, Nov));
        var spare = SpareOf(s, Pot, Nov, need);
        Assert.Equal(Dollars(200), spare);
        var after = TakeAndCheck(s, Pot, Other, Nov, spare);
        Assert.Equal(new long[] { 18_000 }, UnderfundedAfter(after, need, Nov));
    }

    [Fact]
    public void A_need_by_a_date_whose_later_month_counts_this_months_allocation_offers_only_what_the_cycle_can_spare()
    {
        // 420.00 a quarter by 19 January (cycle November to January), add every month so only allocations count. November
        // 300.00 and December 200.00: December asks ceiling((420.00 - 300.00) / 2) = 60.00, so 140.00 of December is above
        // its target. January then counts 500.00 against 420.00 and asks nothing; with 50.00 moved out of January it holds
        // 450.00 (target -80.00, allocated -50.00): 30.00 can leave December before January falls short.
        var s = Opened().Allocate(Nov, Pot, 300).Allocate(Dec, Pot, 200).Allocate(Jan, Pot, -50);
        var need = new BillNeed(Dollars(420), new Schedule(new MonthlyOnDay(19, 3, Jan)), D(2026, 10, 19), D(2026, 12, 9), NeedMode.SetAside);
        Assert.Equal(new long[] { 0 }, UnderfundedAfter(s, need, Dec));
        var spare = SpareOf(s, Pot, Dec, need);
        Assert.Equal(Dollars(30), spare);
        var after = TakeAndCheck(s, Pot, Other, Dec, spare);
        Assert.Equal(new long[] { 0 }, UnderfundedAfter(after, need, Dec));
    }

    // ---- The monthly buffer, with no exception ----

    private static readonly BufferNeed Buffer = new([new WeeklyNeed(Dollars(25))]);

    [Fact]
    public void The_buffer_in_a_long_month_offers_its_release_amount()
    {
        // 100.00 put in in December; January has five Fridays, so BufferFor is -16.67 and Release would take 16.67.
        var s = Opened().Allocate(Dec, Pot, 100);
        var spare = SpareOf(s, Pot, Jan, Buffer);
        var history = NeedHistory.From(s.Run(Nov, Feb), Pot, Nov);
        Assert.Equal(Money.FromCents(1_667), spare);
        Assert.Equal(Buffer.Release(Jan, Friday, history.AllocatedIn(Jan), Dollars(100)).Release, spare);
        TakeAndCheck(s, Pot, Other, Jan, spare);
    }

    [Fact]
    public void The_buffer_in_a_long_month_holding_less_than_its_release_offers_what_it_holds()
    {
        var s = Opened().Allocate(Dec, Pot, 10);
        Assert.Equal(Dollars(10), SpareOf(s, Pot, Jan, Buffer));
    }

    [Fact]
    public void The_buffer_in_a_short_month_offers_only_what_it_holds_above_its_Needed()
    {
        // December has four Fridays: BufferFor is +8.33. 50.00 allocated, so 41.67 is above it.
        var s = Opened().Allocate(Dec, Pot, 50);
        var spare = SpareOf(s, Pot, Dec, Buffer);
        Assert.Equal(Money.FromCents(4_167), spare);
        TakeAndCheck(s, Pot, Other, Dec, spare);
    }

    [Fact]
    public void Spare_is_never_below_zero()
    {
        var s = Opened().Allocate(Dec, Pot, 20);
        Assert.Equal(Money.Zero, SpareOf(s, Pot, Dec, new MonthlyNeed(Dollars(80))));
        Assert.Equal(Money.Zero, Spare.For(null, Dec, Friday, null, Money.Zero, Dollars(-5), Dec));
    }

    [Fact]
    public void A_need_without_a_history_is_refused_even_one_whose_target_reads_no_history()
    {
        // The monthly buffer's target is BufferFor(m), which reads no history, so only Spare's own check refuses this.
        var buffer = new BufferNeed([new WeeklyNeed(Dollars(25))]);
        var refused = Assert.Throws<ArgumentNullException>(() => Spare.For(buffer, Dec, Friday, null, Money.Zero, Money.Zero, Dec));
        Assert.Equal("history", refused.ParamName);
    }
}
