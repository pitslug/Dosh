using Budgeting.Engine.Loans;

namespace Budgeting.Engine.Tests.Loans;

/// <summary>What a run answers (SPEC 4.27 "What a run answers").</summary>
public class LoanSimulatorResultTests
{
    [Theory]
    [InlineData(2027, 1, 15, 2028, 3, 15, 1, 2)]
    [InlineData(2027, 1, 15, 2028, 3, 14, 1, 1)]
    [InlineData(2027, 1, 31, 2027, 2, 28, 0, 0)]
    [InlineData(2027, 1, 1, 2027, 1, 1, 0, 0)]
    [InlineData(2027, 5, 1, 2027, 1, 1, 0, 0)]
    public void A_duration_counts_whole_months_with_a_month_counted_when_the_later_day_is_on_or_after_the_earlier(
        int y1, int m1, int d1, int y2, int m2, int d2, int years, int months)
    {
        Assert.Equal(new LoanSimulationDuration(years, months), LoanSimulator.DurationBetween(new(y1, m1, d1), new(y2, m2, d2)));
    }

    [Fact]
    public void A_series_has_the_start_the_last_repayment_of_each_calendar_month_and_the_end()
    {
        var inputs = Sim.Monthly(5_000_000, 600, 24) with { Frequency = LoanSimulationFrequency.Weekly };

        var result = LoanSimulator.Run(inputs);
        var s = result.Series.Minimum;

        Assert.Equal(Sim.Start, s[0].Date);
        Assert.Equal(result.Tiles.MinimumPaidOff, s[^1].Date);
        for (var i = 1; i < s.Count - 1; i++)
        {
            Assert.Equal(0, s[i].Date.DayNumber % 7 - Sim.Start.DayNumber % 7);
            Assert.NotEqual(s[i].Date.Month, s[i].Date.AddDays(7).Month);
        }
        Assert.Equal(s.Count, s.Select(p => (p.Date.Year, p.Date.Month)).Distinct().Count() + 1);
    }

    [Fact]
    public void A_point_carries_net_owing_and_no_Advanced_figures_in_Simple()
    {
        var result = LoanSimulator.Run(Sim.Monthly(12_000_000, 600, 120) with { OffsetCents = 13_000_000 });
        var first = result.Series.Strategy[1];

        Assert.Equal(0, first.NetOwingCents);
        Assert.Equal(0, first.PropertyCents);
        Assert.Equal(0, first.SplitCents);
        Assert.Equal(0, first.PortfolioCents);
        Assert.Null(first.LvrBp);
    }

    [Fact]
    public void Milestones_are_read_from_your_strategy_on_repayment_dates()
    {
        var inputs = Sim.Monthly() with { RepaymentCents = 150_000, OffsetCents = 6_000_000 };

        var m = LoanSimulator.Run(inputs).Milestones;

        Assert.Equal(Sim.D(2028, 9, 1), m.Below75);  // 20 payments: 9,000,000 left
        Assert.Equal(Sim.D(2030, 5, 1), m.Below50);  // 40 payments
        Assert.Equal(Sim.D(2032, 1, 1), m.Below25);  // 60 payments
        Assert.Equal(Sim.D(2027, 2, 1), m.OffsetHalf);
        Assert.Equal(Sim.D(2030, 5, 1), m.EffectivelyPaidOff);
        Assert.Equal(Sim.D(2033, 9, 1), m.PaidOff);
        Assert.Equal(12_000_000, m.TotalRepaidCents);
        Assert.Equal(0, m.InterestShareBp);
    }

    [Fact]
    public void Tiles_compare_your_strategy_with_minimum_repayments_only()
    {
        var result = LoanSimulator.Run(Sim.Monthly() with { RepaymentCents = 150_000 });
        var t = result.Tiles;

        Assert.True(t.Cleared);
        Assert.Equal(Sim.D(2033, 9, 1), t.PaidOff);
        Assert.Equal(new LoanSimulationDuration(6, 8), t.PaidOffIn);
        Assert.Equal(Sim.D(2037, 1, 1), t.MinimumPaidOff);
        Assert.Equal(new LoanSimulationDuration(3, 4), t.TimeSaved);
        Assert.Equal(0, t.InterestSavedCents);
        Assert.Equal(150_000, t.RepaymentNowCents);
        Assert.Equal(100_000, t.MinimumNowCents);
        Assert.Equal(50_000, t.AboveMinimumCents);
    }

    [Fact]
    public void Interest_saved_is_minimum_only_interest_less_yours()
    {
        var t = LoanSimulator.Run(Sim.Monthly(12_000_000, 600) with { RepaymentCents = 200_000 }).Tiles;

        Assert.Equal(t.MinimumTotalInterestCents - t.TotalInterestCents, t.InterestSavedCents);
        Assert.True(t.InterestSavedCents > 0);
    }

    [Fact]
    public void Financial_years_end_on_30_June_and_add_up_to_the_projection()
    {
        var result = LoanSimulator.Run(Sim.Monthly(12_000_000, 600) with
        {
            RepaymentCents = 200_000,
            LumpSums = [new(Sim.D(2027, 6, 30), 100_000)],
        });

        var years = result.Years;
        Assert.Equal(2027, years[0].Fy);
        Assert.Equal(Enumerable.Range(2027, years.Count), years.Select(y => y.Fy));
        Assert.Equal(result.Tiles.TotalInterestCents, years.Sum(y => y.InterestCents));
        Assert.Equal(result.Milestones.TotalRepaidCents, years.Sum(y => y.RepaidCents));
        Assert.All(years, y => Assert.Equal(y.RepaidCents - y.InterestCents, y.PrincipalCents));
        Assert.Equal(0, years[^1].ClosingCents);
        // FY27 is January to June 2027: five payments and the lump sum on 30 June.
        Assert.Equal(5 * 200_000 + 100_000, years[0].RepaidCents);
        Assert.Equal(Sim.At(result.Series.Strategy, Sim.D(2027, 6, 1)).BalanceCents - 100_000, years[0].ClosingCents);
    }

    [Fact]
    public void Property_answers_value_LVR_and_equity_today_in_five_years_and_at_payoff()
    {
        var result = LoanSimulator.Run(Sim.Monthly() with
        {
            RepaymentCents = 150_000,
            Advanced = true,
            Property = new(20_000_000, 0),
        });

        var p = Assert.IsType<LoanSimulationPropertyResult>(result.Property);
        Assert.Equal(new LoanSimulationPropertyAt(Sim.Start, 20_000_000, 6000, 8_000_000), p.Today);
        // Five years on is 1 January 2032, a repayment date: 60 payments made.
        Assert.Equal(new LoanSimulationPropertyAt(Sim.D(2032, 1, 1), 20_000_000, 1500, 17_000_000), p.In5Years);
        Assert.Equal(new LoanSimulationPropertyAt(Sim.D(2033, 9, 1), 20_000_000, 0, 20_000_000), p.AtPayoff);
        Assert.Equal(4_000_000, p.UsableTodayCents);
        Assert.Equal(13_000_000, p.UsableIn5YearsCents);
        Assert.Equal(6000, result.Series.Strategy[0].LvrBp);
    }
}
