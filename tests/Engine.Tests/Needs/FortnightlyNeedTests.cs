using Budgeting.Engine.Needs;
using Budgeting.Engine.Scheduling;

namespace Budgeting.Engine.Tests.Needs;

public class FortnightlyNeedTests
{
    private static DateOnly D(int y, int m, int d) => new(y, m, d);
    private static Money Dollars(long dollars) => Money.FromCents(dollars * 100);
    private static readonly YearMonth Dec2026 = new(2026, 12);
    private static readonly YearMonth Jan2027 = new(2027, 1);
    private const DayOfWeek Friday = DayOfWeek.Friday;

    private static NeedHistory Carry(YearMonth month, Money carry) => new(month, month, new[] { carry }, new[] { Money.Zero });
    private static NeedHistory Nothing(YearMonth month) => Carry(month, Money.Zero);

    [Fact]
    public void Fortnightly_need_of_400_needs_800_in_a_four_week_month_and_1000_in_a_five_week_month()
    {
        var need = new FortnightlyNeed(Dollars(400));
        Assert.Equal(Dollars(800), need.NeededForMonth(Dec2026, Friday, Nothing(Dec2026)));
        Assert.Equal(Dollars(1000), need.NeededForMonth(Jan2027, Friday, Nothing(Jan2027)));
    }

    [Fact]
    public void A_half_cent_is_rounded_up()
    {
        var need = new FortnightlyNeed(Money.FromCents(1));
        Assert.Equal(Money.FromCents(3), need.NeededForMonth(Jan2027, Friday, Nothing(Jan2027)));
        Assert.Equal(Money.FromCents(2), need.NeededForMonth(Dec2026, Friday, Nothing(Dec2026)));
        Assert.Equal(Money.FromCents(38), new FortnightlyNeed(Money.FromCents(15)).NeededForMonth(Jan2027, Friday, Nothing(Jan2027)));
    }

    [Fact]
    public void Top_up_counts_the_carry_over_towards_the_month_floored_at_zero()
    {
        var need = new FortnightlyNeed(Dollars(400), NeedMode.TopUp);
        Assert.Equal(Dollars(700), need.NeededForMonth(Dec2026, Friday, Carry(Dec2026, Dollars(100))));
        Assert.Equal(Money.Zero, need.NeededForMonth(Dec2026, Friday, Carry(Dec2026, Dollars(900))));
        Assert.Equal(Dollars(800), need.NeededForMonth(Dec2026, Friday, Carry(Dec2026, Dollars(-300))));
    }

    [Fact]
    public void Set_aside_ignores_the_carry_over()
    {
        var need = new FortnightlyNeed(Dollars(400), NeedMode.SetAside);
        Assert.Equal(Dollars(800), need.NeededForMonth(Dec2026, Friday, Carry(Dec2026, Dollars(900))));
        Assert.Equal(Dollars(1000), need.NeededForMonth(Jan2027, Friday, Carry(Jan2027, Dollars(100))));
    }

    [Fact]
    public void Top_up_is_the_default_mode()
    {
        Assert.Equal(NeedMode.TopUp, new FortnightlyNeed(Dollars(400)).Mode);
    }

    [Fact]
    public void The_month_figure_reads_only_the_carry_into_the_month()
    {
        var history = new NeedHistory(Dec2026, Dec2026, new[] { Dollars(100) }, new[] { Dollars(900) });
        Assert.Equal(Dollars(700), new FortnightlyNeed(Dollars(400)).NeededForMonth(Dec2026, Friday, history));
    }

    [Fact]
    public void Negative_amount_and_unknown_mode_are_rejected()
    {
        Assert.ThrowsAny<ArgumentException>(() => new FortnightlyNeed(Money.FromCents(-1)));
        Assert.ThrowsAny<ArgumentException>(() => new FortnightlyNeed(Dollars(1), (NeedMode)7));
    }

    [Fact]
    public void Plan_figure_annualises_by_26()
    {
        var need = new FortnightlyNeed(Dollars(400));
        Assert.Equal(Dollars(200), need.PlanFigure(Scale.Week));
        Assert.Equal(Dollars(400), need.PlanFigure(Scale.Fortnight));
        Assert.Equal(Money.FromCents(86667), need.PlanFigure(Scale.Month));
        Assert.Equal(Dollars(10400), need.PlanFigure(Scale.Year));
    }

    [Fact]
    public void What_falls_due_is_the_weekly_shares_of_each_months_figure()
    {
        var need = new FortnightlyNeed(Dollars(400));
        Assert.Equal(Dollars(200), need.DueInPeriod(ScaleMaths.PeriodFor(Scale.Week, D(2026, 12, 2)), Friday));
        Assert.Equal(Dollars(400), need.DueInPeriod(ScaleMaths.PeriodFor(Scale.Fortnight, D(2026, 12, 2)), Friday));
        // Straddling: Friday 25 December (a quarter of December's 800.00) and Friday 1 January (a fifth of January's 1,000.00).
        Assert.Equal(Dollars(400), need.DueInPeriod(new DatePeriod(D(2026, 12, 21), D(2027, 1, 3)), Friday));
        // 2026 holds 52 Fridays: half of 400.00 for each.
        Assert.Equal(Dollars(10400), need.DueInPeriod(ScaleMaths.PeriodFor(Scale.Year, D(2026, 6, 1)), Friday));
    }

    [Fact]
    public void A_months_weekly_shares_add_up_to_its_figure_exactly()
    {
        var need = new FortnightlyNeed(Money.FromCents(1));
        var fridays = new[] { D(2027, 1, 1), D(2027, 1, 8), D(2027, 1, 15), D(2027, 1, 22), D(2027, 1, 29) };
        List<long> shares = fridays.Select(f => need.DueInPeriod(new DatePeriod(f, f), Friday).Cents).ToList();
        Assert.Equal(new[] { 1L, 1, 1, 0, 0 }, shares);
        Assert.Equal(need.NeededForMonth(Jan2027, Friday, Nothing(Jan2027)).Cents, shares.Sum());
        Assert.Equal(Money.FromCents(3), need.DueInPeriod(new DatePeriod(Jan2027.First, Jan2027.Last), Friday));
    }

    [Fact]
    public void Mode_changes_the_month_figure_only_not_plan_or_what_falls_due()
    {
        var topUp = new FortnightlyNeed(Dollars(400), NeedMode.TopUp);
        var setAside = new FortnightlyNeed(Dollars(400), NeedMode.SetAside);
        foreach (var scale in new[] { Scale.Week, Scale.Fortnight, Scale.Month, Scale.Year })
            Assert.Equal(setAside.PlanFigure(scale), topUp.PlanFigure(scale));
        var week = ScaleMaths.PeriodFor(Scale.Week, D(2026, 12, 2));
        Assert.Equal(setAside.DueInPeriod(week, Friday), topUp.DueInPeriod(week, Friday));
    }
}
