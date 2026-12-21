using Budgeting.Engine.BudgetMaths;
using Budgeting.Engine.Needs;
using Budgeting.Engine.Scheduling;
using Budgeting.Engine.Tests.BudgetMaths;

namespace Budgeting.Engine.Tests.Needs;

/// <summary>
/// Spare's later-month check for a need by a date (docs/SPEC.md 2.2, "Spare") judges a stretch of months with no data without
/// looking up every month: the cycle that holds the stretch's first month and the one cut off by its end are judged over their
/// months in the stretch, and every whole cycle between them by the month with the most dates. The reference is the check as
/// it was, every month judged in turn, which a history made month by month (<see cref="HistoryReference.Eager"/>) still gives.
/// The cases are invented: every schedule pattern, offsets, weekend rules, one-offs, start dates before and inside a stretch,
/// top up and set aside, amounts below, about and above what the category holds, and stretches ending nine months, five years,
/// 180 years and 973 years ahead. Friday weeks.
/// </summary>
public class SpareBillStretchTests
{
    private const DayOfWeek Friday = DayOfWeek.Friday;
    private static readonly Guid Pot = Scenario.Groceries;
    private static readonly YearMonth Nov = Scenario.Nov;
    private static readonly DateOnly Today = new(2026, 12, 5);
    private static Money Cents(long cents) => Money.FromCents(cents);

    private static readonly int[] EveryMonths = [1, 1, 1, 2, 3, 6, 7, 12];
    private static readonly int[] Offsets = [0, 0, 0, -3, 2, 5, -10, 20];
    private static readonly DateOnly[] StartDates =
        [new(2026, 11, 1), new(2026, 11, 1), new(2027, 2, 14), new(2030, 7, 9), new(2100, 5, 3), new(2205, 12, 20)];
    private static readonly DateOnly[] OnceDates =
        [new(2027, 3, 15), new(2027, 6, 30), new(2031, 6, 29), new(2150, 1, 10), new(2206, 2, 1), new(2400, 5, 6)];
    private static readonly YearMonth[] SaveFroms = [new(2026, 11), new(2027, 1), new(2030, 1), new(2149, 6)];

    /// <summary>A need by a date of a random shape, with an amount chosen around what the category holds.</summary>
    private static (string Name, BillNeed Need) RandomBill(Random r, long heldCents)
    {
        var every = EveryMonths[r.Next(EveryMonths.Length)];
        YearMonth? anchor = every == 1 ? null : new YearMonth(2026, r.Next(1, 13));
        var kind = r.Next(6);
        SchedulePattern pattern = kind switch
        {
            0 => new MonthlyOnDay(r.Next(1, 32), every, anchor),
            1 => new MonthlyLastDay(every, anchor),
            2 => new MonthlyNthWeekday((WeekOfMonth)r.Next(1, 6), (DayOfWeek)r.Next(7), every, anchor),
            3 => TwiceMonthlyOf(r),
            4 => new EveryNWeeks(new DateOnly(2026, 11, 1).AddDays(r.Next(0, 60)), r.Next(1, 5)),
            _ => new Once(OnceDates[r.Next(OnceDates.Length)]),
        };
        var offset = pattern is Once ? 0 : Offsets[r.Next(Offsets.Length)];
        var weekend = pattern is Once ? WeekendRule.None : (WeekendRule)r.Next(3);
        var schedule = new Schedule(pattern, offset, weekend);
        var mode = r.Next(3) == 0 ? NeedMode.SetAside : NeedMode.TopUp;
        long[] amounts = [0, 1, 999, heldCents / 7, heldCents / 4, heldCents / 2, heldCents, heldCents + 1, heldCents * 3];
        var amount = Cents(Math.Max(0, amounts[r.Next(amounts.Length)]));
        var name = $"{pattern} offset {offset} {weekend} {mode} {amount}";
        if (pattern is Once once)
        {
            var saveFrom = SaveFroms[r.Next(SaveFroms.Length)];
            return ($"{name} from {saveFrom}", new BillNeed(amount, schedule, once.Date, Today, mode, saveFrom));
        }
        var start = StartDates[r.Next(StartDates.Length)];
        return ($"{name} start {start}", new BillNeed(amount, schedule, start, Today, mode));
    }

    private static TwiceMonthly TwiceMonthlyOf(Random r)
    {
        var a = r.Next(1, 32);
        var b = r.Next(1, 31);
        return new TwiceMonthly(a, b >= a ? b + 1 : b);
    }

    public static TheoryData<int> Seeds()
    {
        var data = new TheoryData<int>();
        for (var seed = 1; seed <= 48; seed++) data.Add(seed);
        return data;
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void Judging_a_stretch_by_its_cycles_gives_what_judging_every_month_gives(int seed)
    {
        var r = new Random(seed);
        // What the category holds as the first stretch begins, and where the last data month lies. Every fourth budget has a
        // second stretch (a purchase in May 2031 between them), and some leave December or March and April 2027 empty.
        long held = new long[] { 0, 40, 99, 100, 101, 250, 600, 2_000, 9_000 }[r.Next(9)];
        var farMonth = (seed % 8) switch
        {
            0 => new YearMonth(2999, 12),
            1 or 5 => new YearMonth(2206, 3),
            2 or 6 => new YearMonth(2031, 11),
            _ => new YearMonth(2027, 9),
        };
        var s = new Scenario().StartingBalance(Scenario.Cash, Scenario.Nov1, 50_000)
            .Allocate(Nov, Pot, held / 2);
        if (seed % 3 != 0) s.Allocate(Scenario.Dec, Pot, held - held / 2 + 30).Spend(Scenario.Cash, new DateOnly(2026, 12, 9), 30, Pot);
        else s.Allocate(Scenario.Jan, Pot, held - held / 2);
        if (seed % 4 == 0 && farMonth > new YearMonth(2031, 5)) s.Spend(Scenario.Cash, new DateOnly(2031, 5, 12), 7, Pot);
        if (seed % 5 == 0) s.Allocate(Scenario.Feb, Pot, held % 7 + 3);
        var far = new DateOnly(farMonth.Year, farMonth.Month, 3);
        if (seed % 2 == 0) s.Spend(Scenario.Cash, far, 5, Scenario.Fuel); else s.Spend(Scenario.Cash, far, 5, Pot);
        var result = s.Run(Nov, farMonth);
        var byStretch = NeedHistory.From(result, Pot, Nov);
        var byMonth = HistoryReference.Eager(result, Pot, Nov);

        // Far budgets judge fewer needs: the reference walks every month.
        var needs = farMonth.Year > 2100 ? 4 : 24;
        for (var n = 0; n < needs; n++)
        {
            var (name, need) = RandomBill(r, held * 100);
            foreach (var month in new[] { Nov, Scenario.Dec, Scenario.Jan, new YearMonth(2027, 3) })
                foreach (var cap in new long[] { 1, 2_500, 1_000_000 })
                {
                    var expected = Spare.LargestTakeLeavingLaterMonths(need, month, Friday, byMonth, farMonth, Cents(cap));
                    var take = Spare.LargestTakeLeavingLaterMonths(need, month, Friday, byStretch, farMonth, Cents(cap));
                    Assert.True(expected == take, $"{name}, holding {held}, far {farMonth}, in {month}, up to {cap}: expected {expected}, got {take} (seed {seed})");
                }
        }
    }

    [Fact]
    public void Every_month_of_a_cycle_the_stretch_s_end_cuts_off_is_judged_because_rounding_up_can_let_an_earlier_one_allow_less()
    {
        // A yearly need of 150.09 by 15 March. 300.00 allocated (November and December) and 150.00 spent in December, so the
        // cycle to March 2027 is over-covered and the next one starts with 150.00 carried in: 0.09 short. A purchase in
        // September 2027 leaves January to August with no data, cutting that cycle off after August. With eight months left
        // (August) its Needed of 0.02 leaves 0.07 to take; with nine (July) 0.01 a month covers it exactly and nothing can go.
        var s = new Scenario().StartingBalance(Scenario.Cash, Scenario.Nov1, 50_000)
            .Allocate(Nov, Pot, 100).Allocate(Scenario.Dec, Pot, 200).Spend(Scenario.Cash, new DateOnly(2026, 12, 9), 150, Pot)
            .Spend(Scenario.Cash, new DateOnly(2027, 9, 3), 5, Scenario.Fuel);
        var last = new YearMonth(2027, 9);
        var result = s.Run(Nov, last);
        var need = new BillNeed(Cents(15_009), new Schedule(new MonthlyOnDay(15, 12, new YearMonth(2027, 3))), Scenario.Nov1, Today);

        var take = Spare.LargestTakeLeavingLaterMonths(need, Scenario.Dec, Friday, NeedHistory.From(result, Pot, Nov), last, Cents(1_000_000));

        Assert.Equal(Spare.LargestTakeLeavingLaterMonths(need, Scenario.Dec, Friday, HistoryReference.Eager(result, Pot, Nov), last, Cents(1_000_000)), take);
        Assert.Equal(Money.Zero, take);
    }

    public static TheoryData<string, long> Shapes() => new()
    {
        // Monthly by the 15th, weekly by date with a weekend rule, a one-off saved for over 150 years, and twice monthly with an
        // offset; each holding more than its dates ask for in any month (the walk reaches the stretch's end) or less.
        { "by the 15th", 100_000 },
        { "by the 15th", 1_000 },
        { "weekly, next weekday", 100_000 },
        { "weekly, next weekday", 1_000 },
        { "one-off in 2400", 100_000 },
        { "twice monthly, offset", 100_000 },
    };

    private static BillNeed Shape(string name) => name switch
    {
        "by the 15th" => new BillNeed(Cents(10_000), new Schedule(new MonthlyOnDay(15)), Scenario.Nov1, Today),
        "weekly, next weekday" => new BillNeed(Cents(2_000), new Schedule(new EveryNWeeks(new DateOnly(2026, 11, 7), 1), 0, WeekendRule.NextWeekday), Scenario.Nov1, Today),
        "one-off in 2400" => new BillNeed(Cents(90_000), new Schedule(new Once(new DateOnly(2400, 5, 6))), new DateOnly(2400, 5, 6), Today, saveFrom: new YearMonth(2027, 1)),
        "twice monthly, offset" => new BillNeed(Cents(3_000), new Schedule(new TwiceMonthly(14, 30), 3, WeekendRule.PreviousWeekday), Scenario.Nov1, Today),
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
    };

    /// <summary>The bytes one later-month check allocates on this thread, for a budget whose last data month is <paramref name="last"/>.</summary>
    private static (long Bytes, Money Take, Money Expected) Measure(BillNeed need, long allocatedDollars, YearMonth last)
    {
        var s = new Scenario().StartingBalance(Scenario.Cash, Scenario.Nov1, 50_000)
            .Allocate(Scenario.Dec, Pot, allocatedDollars).Spend(Scenario.Cash, new DateOnly(last.Year, last.Month, 3), 5, Scenario.Fuel);
        var result = s.Run(Nov, last);
        var history = NeedHistory.From(result, Pot, Nov);
        // Once to warm every lazy path, then the measured check.
        _ = Spare.LargestTakeLeavingLaterMonths(need, Scenario.Dec, Friday, history, last, Cents(1_000_000));
        var before = GC.GetAllocatedBytesForCurrentThread();
        var take = Spare.LargestTakeLeavingLaterMonths(need, Scenario.Dec, Friday, history, last, Cents(1_000_000));
        var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        var expected = Spare.LargestTakeLeavingLaterMonths(need, Scenario.Dec, Friday, HistoryReference.Eager(result, Pot, Nov), last, Cents(1_000_000));
        return (bytes, take, expected);
    }

    [Theory]
    [MemberData(nameof(Shapes))]
    public void A_row_dated_in_2206_costs_a_need_by_a_date_about_what_a_row_nine_months_ahead_costs(string name, long allocatedDollars)
    {
        // The same budget with its one far row nine months ahead, then 180 years ahead: 9 or 2,159 later months, nearly all in
        // one stretch with no data. Judged month by month the second allocated about 1 KB a month more.
        var need = Shape(name);
        var near = Measure(need, allocatedDollars, new YearMonth(2027, 9));
        var far = Measure(need, allocatedDollars, new YearMonth(2206, 3));

        Assert.Equal(near.Expected, near.Take);
        Assert.Equal(far.Expected, far.Take);
        Assert.True(far.Bytes <= near.Bytes + 2_048, $"{name}: a row in 2206 allocated {far.Bytes:N0} bytes; a row in 2027-09 {near.Bytes:N0}.");
    }
}
