using Budgeting.Engine.Loans;

namespace Budgeting.Engine.Tests.Loans;

/// <summary>Shared set-up for the loan simulator tests (SPEC 4.27).</summary>
internal static class Sim
{
    public static readonly DateOnly Start = new(2027, 1, 1);

    public static DateOnly D(int y, int m, int d) => new(y, m, d);

    /// <summary>A monthly loan from 1 January 2027, first repaid on 1 February 2027.</summary>
    public static LoanSimulationInputs Monthly(long balance = 12_000_000, int rate = 0, int termMonths = 120) => new()
    {
        BalanceCents = balance,
        RateBasisPoints = rate,
        Frequency = LoanSimulationFrequency.Monthly,
        StartDate = Start,
        TermMonths = termMonths,
    };

    public static LoanSimulationPoint At(IReadOnlyList<LoanSimulationPoint> series, DateOnly date) =>
        series.Single(p => p.Date == date);

    /// <summary>What was repaid on a date (repayments, lump sums and a bonus to the loan since the point before).</summary>
    public static long PaidOn(IReadOnlyList<LoanSimulationPoint> series, DateOnly date)
    {
        var i = series.ToList().FindIndex(p => p.Date == date);
        Assert.True(i > 0, $"No point on {date}.");
        return series[i].PaidToDateCents - series[i - 1].PaidToDateCents;
    }
}

public class LoanSimulatorTermTests
{
    [Fact]
    public void Five_hundred_thousand_at_six_percent_monthly_over_thirty_years_has_a_minimum_of_2997_76()
    {
        Assert.Equal(299_776, LoanSimulator.Annuity(50_000_000, 600, 12, 360));

        var result = LoanSimulator.Run(Sim.Monthly(50_000_000, 600, 360));

        Assert.Equal(299_776, result.Term.MinimumCents);
        Assert.Equal(360, result.Term.Periods);
        Assert.Equal(Sim.D(2057, 1, 1), result.Term.EndDate);
    }

    [Theory]
    [InlineData(299_776, 360, 2057, 1, 1)]
    [InlineData(299_775, 361, 2057, 2, 1)]
    public void A_given_minimum_gives_the_fewest_periods_whose_annuity_is_no_more_than_it(long minimum, int periods, int y, int m, int d)
    {
        var inputs = Sim.Monthly(50_000_000, 600) with { TermMonths = null, MinimumCents = minimum };

        var result = LoanSimulator.Run(inputs);

        Assert.Equal(periods, result.Term.Periods);
        Assert.Equal(Sim.D(y, m, d), result.Term.EndDate);
        Assert.Equal(minimum, result.Term.MinimumCents);
    }

    [Fact]
    public void A_fortnightly_term_of_360_months_is_780_periods_of_whole_fortnights()
    {
        var inputs = Sim.Monthly(50_000_000, 600, 360) with { Frequency = LoanSimulationFrequency.Fortnightly };

        var result = LoanSimulator.Run(inputs);

        Assert.Equal(780, result.Term.Periods);
        Assert.Equal(Sim.Start.AddDays(14 + 779 * 14), result.Term.EndDate);
    }

    [Fact]
    public void A_weekly_term_rounds_its_periods_up()
    {
        var inputs = Sim.Monthly(1_000_000, 600, 1) with { Frequency = LoanSimulationFrequency.Weekly };

        Assert.Equal(5, LoanSimulator.Run(inputs).Term.Periods);
    }

    [Fact]
    public void At_zero_percent_the_minimum_is_the_balance_over_the_periods_rounded_up_and_the_last_payment_clears_it()
    {
        var result = LoanSimulator.Run(Sim.Monthly(1_000_000, 0, 7));

        Assert.Equal(142_858, result.Term.MinimumCents);
        Assert.Equal(0, result.Tiles.MinimumTotalInterestCents);
        Assert.Equal(result.Term.EndDate, result.Tiles.MinimumPaidOff);
        Assert.Equal(142_852, Sim.PaidOn(result.Series.Minimum, result.Term.EndDate));
        Assert.Equal(0, result.Series.Minimum[^1].BalanceCents);
    }

    [Fact]
    public void A_minimum_that_never_pays_off_within_fifty_years_is_refused_in_plain_words()
    {
        var inputs = Sim.Monthly(65_000_000, 610) with
        {
            Frequency = LoanSimulationFrequency.Fortnightly,
            TermMonths = null,
            MinimumCents = 120_000,
        };

        Assert.Equal("At 6.10% a repayment of $1,200.00 a fortnight never pays off $650,000.00.", LoanSimulator.Check(inputs));
        var refused = Assert.Throws<LoanSimulationRefusedException>(() => LoanSimulator.Run(inputs));
        Assert.Equal("At 6.10% a repayment of $1,200.00 a fortnight never pays off $650,000.00.", refused.Words);
    }

    [Fact]
    public void The_given_minimum_not_the_annuity_is_what_is_paid_until_a_reissue()
    {
        var inputs = Sim.Monthly(12_000_000, 600) with { TermMonths = null, MinimumCents = 300_000 };

        var result = LoanSimulator.Run(inputs);

        Assert.Equal(300_000, Sim.PaidOn(result.Series.Minimum, Sim.D(2027, 2, 1)));
        Assert.Equal(300_000, Sim.PaidOn(result.Series.Minimum, Sim.D(2027, 3, 1)));
        Assert.Equal(300_000, result.Tiles.MinimumNowCents);
    }

    [Fact]
    public void Monthly_repayment_dates_keep_their_day_with_the_last_day_of_a_shorter_month_standing_in()
    {
        var inputs = Sim.Monthly(1_000_000, 600, 6) with { StartDate = Sim.D(2027, 1, 30), FirstRepayment = Sim.D(2027, 1, 31) };

        var dates = LoanSimulator.Run(inputs).Series.Minimum.Select(p => p.Date).Take(5).ToArray();

        Assert.Equal(new[] { Sim.D(2027, 1, 30), Sim.D(2027, 1, 31), Sim.D(2027, 2, 28), Sim.D(2027, 3, 31), Sim.D(2027, 4, 30) }, dates);
    }

    [Fact]
    public void On_the_end_date_minimum_only_pays_whatever_is_then_owing()
    {
        var result = LoanSimulator.Run(Sim.Monthly(50_000_000, 600, 360));

        Assert.Equal(Sim.D(2057, 1, 1), result.Term.EndDate);
        Assert.Equal(Sim.D(2057, 1, 1), result.Tiles.MinimumPaidOff);
        Assert.Equal(0, result.Series.Minimum[^1].BalanceCents);
    }

    [Fact]
    public void A_projection_that_clears_before_the_end_date_still_clears_then()
    {
        var result = LoanSimulator.Run(Sim.Monthly(50_000_000, 600, 360) with { Frequency = LoanSimulationFrequency.Fortnightly });

        Assert.True(result.Tiles.MinimumPaidOff < result.Term.EndDate);
    }

    [Theory]
    [InlineData(31, new[] { 28, 31, 30, 31 })]
    [InlineData(29, new[] { 28, 29, 29, 29 })]
    [InlineData(30, new[] { 28, 30, 30, 30 })]
    public void With_no_first_repayment_a_monthly_start_late_in_the_month_keeps_its_day(int startDay, int[] days)
    {
        var inputs = Sim.Monthly(1_000_000, 600, 12) with { StartDate = Sim.D(2027, 1, startDay) };

        var dates = LoanSimulator.Run(inputs).Series.Minimum.Skip(1).Take(4).Select(p => p.Date).ToArray();

        Assert.Equal(days.Select((d, k) => Sim.D(2027, 2 + k, d)).ToArray(), dates);
    }

    [Fact]
    public void No_first_repayment_means_one_period_after_the_start()
    {
        var weekly = LoanSimulator.Run(Sim.Monthly(1_000_000, 600, 12) with { Frequency = LoanSimulationFrequency.Weekly });

        // The weekly series keeps the last repayment of each month: 1 Jan + 7 days steps, January's last is 29 Jan.
        Assert.Equal(Sim.D(2027, 1, 29), weekly.Series.Minimum[1].Date);
    }
}
