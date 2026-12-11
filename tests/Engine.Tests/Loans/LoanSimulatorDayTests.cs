using Budgeting.Engine.Loans;

namespace Budgeting.Engine.Tests.Loans;

/// <summary>The day-by-day rules of a projection (SPEC 4.27 "The sums").</summary>
public class LoanSimulatorDayTests
{
    // At 36.50% a year a day's interest is the balance over 1,000: 3,650 / (10,000 x 365).
    private const int ThousandthADay = 3650;

    [Fact]
    public void Interest_accrues_daily_from_the_day_after_the_start_and_is_charged_on_the_repayment_date()
    {
        var result = LoanSimulator.Run(Sim.Monthly(1_000_000, ThousandthADay, 12));

        // 2 January to 1 February: 31 days at 1,000 cents a day.
        Assert.Equal(31_000, Sim.At(result.Series.Strategy, Sim.D(2027, 2, 1)).InterestToDateCents);
        Assert.Equal(31_000, Sim.At(result.Series.Minimum, Sim.D(2027, 2, 1)).InterestToDateCents);
    }

    [Fact]
    public void A_shorter_first_period_charges_interest_for_its_own_days_only()
    {
        var inputs = Sim.Monthly(1_000_000, ThousandthADay, 12) with { FirstRepayment = Sim.D(2027, 1, 11) };

        var result = LoanSimulator.Run(inputs);

        Assert.Equal(10_000, Sim.At(result.Series.Strategy, Sim.D(2027, 1, 11)).InterestToDateCents);
    }

    [Fact]
    public void Same_day_events_happen_in_order_before_the_days_interest_and_the_repayment()
    {
        var feb1 = Sim.D(2027, 2, 1);
        var inputs = Sim.Monthly(1_000_000, ThousandthADay, 12) with
        {
            OffsetMonthlyCents = 100_000,
            LumpSums = [new(feb1, 500_000)],
            RateChanges = [new(feb1, 7300, false)],
        };

        var result = LoanSimulator.Run(inputs);
        var point = Sim.At(result.Series.Strategy, feb1);

        // 30 days at 1,000 a day, then 1 February on (500,000 - 100,000) at 73.00%: 800.
        Assert.Equal(30_800, point.InterestToDateCents);
        // The minimum is re-issued on the balance after the lump sum, over all 12 dates (1 February is one of them).
        var minimum = LoanSimulator.Annuity(500_000, 7300, 12, 12);
        Assert.Equal(500_000 + minimum, point.PaidToDateCents);
        Assert.Equal(1_000_000 - 500_000 + 30_800 - minimum, point.BalanceCents);
        Assert.Equal(100_000, point.OffsetCents);
    }

    [Fact]
    public void Every_event_on_one_day_happens_in_the_spec_order_before_that_days_interest_and_repayment()
    {
        // 1 January 2028 is an anniversary, a repayment date, an offset money date and the first recycling step. On it:
        // the rate goes from 0% to 36.50% (a thousandth a day), offset money grows to 11,000 and is added, a lump sum of
        // 100,000 and a bonus of 50,000 come off, a redraw of 30,000 goes on, the minimum is re-issued, and the step
        // recycles the year's paydown above the minimum (only the lump sum and the bonus).
        var day = Sim.D(2028, 1, 1);
        var inputs = Sim.Monthly(12_000_000, 0, 120) with
        {
            OffsetMonthlyCents = 10_000,
            LumpSums = [new(day, 100_000)],
            RateChanges = [new(day, ThousandthADay, false)],
            Advanced = true,
            OffsetGrowthBp = 1000,
            Bonus = new(50_000, day, 0, LoanSimulationBonusTo.Loan),
            Redraws = [new(day, 30_000)],
            Property = new(100_000_000, 0),
            Recycling = new(true, 10_000, 0, 8000, 0, 0, 0, 0),
        };

        var s = LoanSimulator.Run(inputs).Series.Strategy;
        var point = Sim.At(s, day);

        // Eleven minimum payments of 100,000 leave 10,900,000; the lump sum, the bonus and the redraw make it 10,780,000.
        const long balance = 10_780_000;
        // The minimum re-issued at the new rate on that balance, over 109 dates (1 January 2028 is the twelfth of 120).
        var minimum = LoanSimulator.Annuity(balance, ThousandthADay, 12, 109);
        // The day's interest on the balance less the offset (110,000 + 11,000) at the new rate.
        const long interest = (balance - 121_000) / 1000;
        Assert.Equal(interest, point.InterestToDateCents);
        Assert.Equal(100_000 + 50_000 + minimum, Sim.PaidOn(s, day));
        Assert.Equal(balance + interest - minimum, point.BalanceCents);
        Assert.Equal(121_000, point.OffsetCents);
        Assert.Equal(150_000, point.SplitCents);
    }

    [Fact]
    public void Two_lump_sums_or_two_redraws_on_one_day_each_count()
    {
        var day = Sim.D(2027, 4, 10);
        var one = Sim.Monthly(12_000_000, 600) with { Advanced = true, LumpSums = [new(day, 300_000)], Redraws = [new(Sim.D(2027, 6, 10), 500_000)] };
        var two = one with
        {
            LumpSums = [new(day, 100_000), new(day, 200_000)],
            Redraws = [new(Sim.D(2027, 6, 10), 200_000), new(Sim.D(2027, 6, 10), 300_000)],
        };

        var a = LoanSimulator.Run(one);
        var b = LoanSimulator.Run(two);

        Assert.Equal(a.Series.Strategy, b.Series.Strategy);
        Assert.Equal(a.Tiles, b.Tiles);
        Assert.Equal(300_000, Sim.PaidOn(b.Series.Strategy, Sim.D(2027, 5, 1)) - Sim.PaidOn(b.Series.Minimum, Sim.D(2027, 5, 1)));
    }

    [Fact]
    public void An_offset_equal_to_the_balance_charges_no_interest()
    {
        var inputs = Sim.Monthly(1_000_000, 600, 12) with { OffsetCents = 1_000_000 };

        var result = LoanSimulator.Run(inputs);

        Assert.Equal(0, result.Tiles.TotalInterestCents);
        Assert.Equal(Sim.D(2027, 2, 1), result.Tiles.EffectivelyPaidOff);
        Assert.True(result.Tiles.MinimumTotalInterestCents > 0);
    }

    [Fact]
    public void A_lump_sum_after_payoff_does_nothing()
    {
        var plain = Sim.Monthly() with { RepaymentCents = 3_000_000 };
        var late = plain with { LumpSums = [new(Sim.D(2027, 8, 1), 100_000)] };

        var a = LoanSimulator.Run(plain);
        var b = LoanSimulator.Run(late);

        Assert.Equal(Sim.D(2027, 5, 1), a.Tiles.PaidOff);
        Assert.Equal(a.Tiles, b.Tiles);
        Assert.Equal(a.Milestones, b.Milestones);
        Assert.Equal(a.Series.Strategy, b.Series.Strategy);
    }

    [Fact]
    public void A_lump_sum_never_takes_off_more_than_is_owing()
    {
        var inputs = Sim.Monthly(1_000_000) with { LumpSums = [new(Sim.D(2027, 1, 10), 5_000_000)] };

        var result = LoanSimulator.Run(inputs);

        Assert.Equal(Sim.D(2027, 2, 1), result.Tiles.PaidOff);
        Assert.Equal(1_000_000, result.Milestones.TotalRepaidCents);
    }

    [Fact]
    public void A_minimum_reissued_on_a_cleared_balance_still_takes_the_interest_left_owing()
    {
        var jan20 = Sim.D(2027, 1, 20);
        var inputs = Sim.Monthly(1_000_000, ThousandthADay, 12) with
        {
            LumpSums = [new(jan20, 1_000_000)],
            RateChanges = [new(jan20, ThousandthADay + 1, false)],
        };

        var result = LoanSimulator.Run(inputs);

        // 2 to 19 January at 1,000 a day is charged on 1 February and paid then.
        Assert.Equal(Sim.D(2027, 2, 1), result.Tiles.PaidOff);
        Assert.Equal(18_000, result.Tiles.TotalInterestCents);
    }

    [Fact]
    public void A_rate_change_reissues_the_minimum_on_the_balance_over_the_repayment_dates_left()
    {
        var inputs = Sim.Monthly(12_000_000, 600, 12) with { RateChanges = [new(Sim.D(2027, 4, 10), 900, false)] };

        var result = LoanSimulator.Run(inputs);
        var april = Sim.At(result.Series.Minimum, Sim.D(2027, 4, 1)).BalanceCents;

        // From 1 May (the fourth of twelve dates) nine are left.
        var reissued = LoanSimulator.Annuity(april, 900, 12, 9);
        Assert.Equal(reissued, Sim.PaidOn(result.Series.Minimum, Sim.D(2027, 5, 1)));
        Assert.Equal(reissued, Sim.PaidOn(result.Series.Minimum, Sim.D(2027, 6, 1)));
        Assert.Equal(reissued, Sim.PaidOn(result.Series.Strategy, Sim.D(2027, 5, 1)));
        Assert.Equal(LoanSimulator.Annuity(12_000_000, 600, 12, 12), Sim.PaidOn(result.Series.Minimum, Sim.D(2027, 4, 1)));
    }

    [Fact]
    public void A_redraw_reissues_the_minimum_on_the_balance_with_interest_not_yet_charged_left_out()
    {
        var inputs = Sim.Monthly(12_000_000, 600, 12) with
        {
            Advanced = true,
            Redraws = [new(Sim.D(2027, 4, 1), 1_000_000)],
        };

        var result = LoanSimulator.Run(inputs);
        var march = Sim.At(result.Series.Strategy, Sim.D(2027, 3, 1)).BalanceCents;

        // 1 April is the third of twelve dates, so ten are left counting it.
        var reissued = LoanSimulator.Annuity(march + 1_000_000, 600, 12, 10);
        Assert.Equal(reissued, Sim.PaidOn(result.Series.Strategy, Sim.D(2027, 4, 1)));
        // Minimum only has no redraw.
        Assert.Equal(LoanSimulator.Annuity(12_000_000, 600, 12, 12), Sim.PaidOn(result.Series.Minimum, Sim.D(2027, 4, 1)));
    }

    [Fact]
    public void Growth_compounds_on_each_anniversary_of_the_start_and_property_rises_in_a_straight_line_between()
    {
        var inputs = Sim.Monthly(10_000_000, 0, 600) with
        {
            StartDate = Sim.D(2027, 1, 15),
            RepaymentCents = 200_000,
            OffsetMonthlyCents = 10_000,
            Advanced = true,
            RepaymentGrowthBp = 1000,
            OffsetGrowthBp = 1000,
            Property = new(100_000_000, 1000),
        };

        var s = LoanSimulator.Run(inputs).Series.Strategy;

        Assert.Equal(200_000, Sim.PaidOn(s, Sim.D(2027, 12, 15)));
        Assert.Equal(220_000, Sim.PaidOn(s, Sim.D(2028, 1, 15)));
        Assert.Equal(220_000, Sim.PaidOn(s, Sim.D(2028, 2, 15)));
        Assert.Equal(242_000, Sim.PaidOn(s, Sim.D(2029, 1, 15)));
        // Offset money on the 15th of each month from February: eleven of 10,000, then 11,000 on the anniversary.
        Assert.Equal(110_000, Sim.At(s, Sim.D(2027, 12, 15)).OffsetCents);
        Assert.Equal(121_000, Sim.At(s, Sim.D(2028, 1, 15)).OffsetCents);
        // 181 days after the start: 100,000,000 x (1 + 10% x 181 / 365).
        Assert.Equal(104_958_904, Sim.At(s, Sim.D(2027, 7, 15)).PropertyCents);
        Assert.Equal(110_000_000, Sim.At(s, Sim.D(2028, 1, 15)).PropertyCents);
    }

    [Fact]
    public void With_no_repayment_of_your_own_repayment_growth_grows_from_the_starting_minimum()
    {
        var inputs = Sim.Monthly(10_000_000, 0, 100) with { Advanced = true, RepaymentGrowthBp = 1000 };

        var s = LoanSimulator.Run(inputs).Series.Strategy;

        Assert.Equal(100_000, Sim.PaidOn(s, Sim.D(2027, 12, 1)));
        Assert.Equal(110_000, Sim.PaidOn(s, Sim.D(2028, 1, 1)));
    }

    [Fact]
    public void The_bonus_is_paid_on_its_date_each_year_and_grows_only_after_its_first_payment()
    {
        var inputs = Sim.Monthly(10_000_000, 0, 600) with
        {
            StartDate = Sim.D(2027, 1, 15),
            Advanced = true,
            Bonus = new(50_000, Sim.D(2027, 3, 20), 1000, LoanSimulationBonusTo.Offset),
        };

        var s = LoanSimulator.Run(inputs).Series.Strategy;

        Assert.Equal(0, Sim.At(s, Sim.D(2027, 3, 15)).OffsetCents);
        Assert.Equal(50_000, Sim.At(s, Sim.D(2027, 4, 15)).OffsetCents);
        Assert.Equal(105_000, Sim.At(s, Sim.D(2028, 4, 15)).OffsetCents);
        Assert.Equal(165_500, Sim.At(s, Sim.D(2029, 4, 15)).OffsetCents);
    }

    [Fact]
    public void A_bonus_dated_on_or_before_the_start_is_paid_from_its_next_anniversary_grown_once_for_each_passed()
    {
        var inputs = Sim.Monthly(10_000_000, 0, 600) with
        {
            StartDate = Sim.D(2027, 1, 15),
            Advanced = true,
            Bonus = new(50_000, Sim.D(2026, 3, 20), 1000, LoanSimulationBonusTo.Offset),
        };

        var result = LoanSimulator.Run(inputs);

        Assert.Equal(55_000, Sim.At(result.Series.Strategy, Sim.D(2027, 4, 15)).OffsetCents);
        Assert.Equal(115_500, Sim.At(result.Series.Strategy, Sim.D(2028, 4, 15)).OffsetCents);
        Assert.Empty(result.Ignored);
    }

    [Fact]
    public void A_bonus_to_the_loan_is_repaid_and_never_more_than_is_owing()
    {
        var inputs = Sim.Monthly(1_000_000, 0, 10) with
        {
            Advanced = true,
            Bonus = new(5_000_000, Sim.D(2027, 2, 10), 0, LoanSimulationBonusTo.Loan),
        };

        var result = LoanSimulator.Run(inputs);

        Assert.Equal(Sim.D(2027, 3, 1), result.Tiles.PaidOff);
        Assert.Equal(1_000_000, result.Milestones.TotalRepaidCents);
    }

    [Fact]
    public void Offset_money_taken_out_never_takes_the_offset_below_zero()
    {
        var inputs = Sim.Monthly() with { OffsetCents = 100, OffsetMonthlyCents = -1_000 };

        var s = LoanSimulator.Run(inputs).Series.Strategy;

        Assert.Equal(0, Sim.At(s, Sim.D(2027, 2, 1)).OffsetCents);
        Assert.Equal(0, Sim.At(s, Sim.D(2027, 3, 1)).OffsetCents);
    }

    [Fact]
    public void Minimum_only_has_no_offset_lump_sums_or_repayment_of_your_own()
    {
        var inputs = Sim.Monthly(12_000_000, 600, 12) with
        {
            OffsetCents = 1_000_000,
            OffsetMonthlyCents = 50_000,
            RepaymentCents = 2_000_000,
            LumpSums = [new(Sim.D(2027, 3, 5), 100_000)],
        };

        var result = LoanSimulator.Run(inputs);
        var bare = LoanSimulator.Run(Sim.Monthly(12_000_000, 600, 12));

        Assert.Equal(bare.Series.Minimum, result.Series.Minimum);
        Assert.Equal(bare.Tiles.MinimumTotalInterestCents, result.Tiles.MinimumTotalInterestCents);
    }

    [Fact]
    public void What_is_paid_is_the_larger_of_the_minimum_and_your_repayment()
    {
        var below = LoanSimulator.Run(Sim.Monthly(12_000_000, 0, 120) with { RepaymentCents = 50_000 });
        var above = LoanSimulator.Run(Sim.Monthly(12_000_000, 0, 120) with { RepaymentCents = 150_000 });

        Assert.Equal(100_000, Sim.PaidOn(below.Series.Strategy, Sim.D(2027, 2, 1)));
        Assert.Equal(150_000, Sim.PaidOn(above.Series.Strategy, Sim.D(2027, 2, 1)));
        Assert.Equal(100_000, below.Tiles.RepaymentNowCents);
        Assert.Equal(150_000, above.Tiles.RepaymentNowCents);
        Assert.Equal(50_000, above.Tiles.AboveMinimumCents);
    }
}
