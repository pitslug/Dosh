using Budgeting.Engine.Loans;

namespace Budgeting.Engine.Tests.Loans;

/// <summary>Debt recycling and the borrowing headroom finder (SPEC 4.27, Advanced).</summary>
public class LoanSimulatorRecyclingTests
{
    // $120,000 at 0% over ten years: a minimum of $1,000.00 a month, and $1,500.00 paid, so $500.00 a month above it.
    private static LoanSimulationInputs Paying(LoanSimulationRecycling? recycling, long propertyCents = 100_000_000) =>
        Sim.Monthly(12_000_000, 0, 120) with
        {
            RepaymentCents = 150_000,
            Advanced = true,
            Property = new(propertyCents, 0),
            Recycling = recycling,
        };

    private static LoanSimulationRecycling AllOf(int splitRate = 0, int yield = 0, int tax = 0, int maxLvr = 8000) =>
        new(true, 10_000, 0, maxLvr, splitRate, yield, 0, tax);

    [Fact]
    public void The_yearly_step_recycles_the_years_paydown_above_the_minimum_on_the_first_repayment_on_or_after_the_anniversary()
    {
        var result = LoanSimulator.Run(Paying(AllOf()));
        var s = result.Series.Strategy;

        Assert.Equal(0, Sim.At(s, Sim.D(2027, 12, 1)).SplitCents);
        // February to December 2027: eleven payments of $500.00 above the minimum.
        Assert.Equal(550_000, Sim.At(s, Sim.D(2028, 1, 1)).SplitCents);
        Assert.Equal(550_000, Sim.At(s, Sim.D(2028, 1, 1)).PortfolioCents);
        Assert.Equal(1_150_000, Sim.At(s, Sim.D(2029, 1, 1)).SplitCents);

        var r = Assert.IsType<LoanSimulationRecyclingResult>(result.Recycling);
        Assert.Equal(Sim.D(2033, 9, 1), result.Tiles.PaidOff);
        // Six steps: 550,000 then five years of twelve payments.
        Assert.Equal(3_550_000, r.RecycledCents);
        Assert.Equal(3_550_000, r.SplitCents);
        Assert.Equal(3_550_000, r.PortfolioCents);
        Assert.Equal(Sim.D(2033, 9, 1), r.PaidOffWithout);
        Assert.Equal(new LoanSimulationPaidOffChange(0, 0, false), r.PaidOffChange);
    }

    [Fact]
    public void The_step_is_capped_under_the_max_LVR_leaving_room_for_redraws_still_to_come()
    {
        // On 1 January 2028 the home loan is 12,000,000 - 11 x 150,000 = 10,350,000; 80% of 13,000,000 is 10,400,000.
        var capped = LoanSimulator.Run(Paying(AllOf(), 13_000_000));
        Assert.Equal(50_000, Sim.At(capped.Series.Strategy, Sim.D(2028, 1, 1)).SplitCents);

        var withRedraw = Paying(AllOf(), 13_000_000) with { Redraws = [new(Sim.D(2029, 6, 10), 20_000)] };
        Assert.Equal(30_000, Sim.At(LoanSimulator.Run(withRedraw).Series.Strategy, Sim.D(2028, 1, 1)).SplitCents);
    }

    [Fact]
    public void The_step_never_recycles_more_than_all_paydown_above_the_minimum_so_far_less_all_recycled()
    {
        var fixedOnly = new LoanSimulationRecycling(true, 0, 100_000_000, 8000, 0, 0, 0, 0);

        var s = LoanSimulator.Run(Paying(fixedOnly)).Series.Strategy;

        Assert.Equal(550_000, Sim.At(s, Sim.D(2028, 1, 1)).SplitCents);
        Assert.Equal(1_150_000, Sim.At(s, Sim.D(2029, 1, 1)).SplitCents);
    }

    [Fact]
    public void Positive_net_income_is_paid_onto_the_home_loan_and_not_counted_as_repaid()
    {
        // At 36.50% a day's income is the portfolio over 1,000: 550 a day from 1 January 2028.
        var without = LoanSimulator.Run(Paying(AllOf())).Series.Strategy;
        var with = LoanSimulator.Run(Paying(AllOf(yield: 3650))).Series.Strategy;

        Assert.Equal(Sim.At(without, Sim.D(2028, 1, 1)).BalanceCents - 550, Sim.At(with, Sim.D(2028, 1, 1)).BalanceCents);
        Assert.Equal(Sim.At(without, Sim.D(2028, 2, 1)).BalanceCents - 550 - 17_050, Sim.At(with, Sim.D(2028, 2, 1)).BalanceCents);
        Assert.Equal(Sim.At(without, Sim.D(2028, 2, 1)).PaidToDateCents, Sim.At(with, Sim.D(2028, 2, 1)).PaidToDateCents);
    }

    [Fact]
    public void Negative_net_income_comes_out_of_what_is_paid_above_the_minimum()
    {
        var s = LoanSimulator.Run(Paying(AllOf(splitRate: 3650))).Series.Strategy;

        Assert.Equal(150_000 - 550, Sim.PaidOn(s, Sim.D(2028, 1, 1)));
        Assert.Equal(150_000 - 17_050, Sim.PaidOn(s, Sim.D(2028, 2, 1)));
    }

    [Fact]
    public void Negative_net_income_never_takes_a_payment_below_the_minimum_and_the_rest_is_out_of_pocket()
    {
        var result = LoanSimulator.Run(Paying(AllOf(splitRate: 10_000)));
        var s = result.Series.Strategy;

        for (var i = 1; i < s.Count; i++)
        {
            var paid = s[i].PaidToDateCents - s[i - 1].PaidToDateCents;
            var owingBefore = s[i - 1].BalanceCents;
            Assert.True(paid >= Math.Min(100_000, owingBefore), $"Paid {paid} on {s[i].Date}.");
        }
        var r = Assert.IsType<LoanSimulationRecyclingResult>(result.Recycling);
        Assert.True(r.OutOfPocketCents > 0);
        Assert.True(r.SplitInterestCents > r.OutOfPocketCents);
    }

    [Fact]
    public void The_years_tax_is_settled_first_with_a_refund_onto_the_home_loan()
    {
        var jan2029 = Sim.D(2029, 1, 1);
        var untaxed = LoanSimulator.Run(Paying(AllOf(splitRate: 3650))).Series.Strategy;
        var taxed = LoanSimulator.Run(Paying(AllOf(splitRate: 3650, tax: 5000)));

        var r = Assert.IsType<LoanSimulationRecyclingResult>(taxed.Recycling);
        Assert.Equal(0, r.TaxPaidCents);
        // The year to the step on 1 January 2029 holds the periods charged from 1 January to 1 December 2028:
        // 336 days of 550 split interest a day (the step comes before 1 January 2029's own interest), refunded at 50%.
        var refund = Sim.At(untaxed, jan2029).BalanceCents - Sim.At(taxed.Series.Strategy, jan2029).BalanceCents
            + Sim.PaidOn(untaxed, jan2029) - Sim.PaidOn(taxed.Series.Strategy, jan2029);
        Assert.Equal(336L * 550 / 2, refund);
        Assert.Equal(Sim.At(untaxed, Sim.D(2028, 12, 1)).BalanceCents, Sim.At(taxed.Series.Strategy, Sim.D(2028, 12, 1)).BalanceCents);
    }

    [Fact]
    public void Income_above_the_splits_interest_is_taxed_and_counted_as_paid_from_elsewhere()
    {
        var result = LoanSimulator.Run(Paying(AllOf(yield: 3650, tax: 5000)));

        var r = Assert.IsType<LoanSimulationRecyclingResult>(result.Recycling);
        Assert.Equal(0, r.RefundsCents);
        Assert.True(r.TaxPaidCents > 0);
        Assert.True(r.IncomeCents > 0);
    }

    [Fact]
    public void Debt_recycling_compares_against_your_strategy_without_it()
    {
        var result = LoanSimulator.Run(Paying(AllOf(splitRate: 900, yield: 400, tax: 3250)) with { OffsetCents = 100_000 });

        Assert.NotNull(result.Series.WithoutRecycling);
        var r = Assert.IsType<LoanSimulationRecyclingResult>(result.Recycling);
        Assert.Equal(result.Series.WithoutRecycling![^1].Date, r.PaidOffWithout);
        Assert.True(r.PaidOffChange.Later);
        Assert.NotNull(r.SellDown);
    }

    [Fact]
    public void The_sell_down_date_and_the_net_position_against_no_recycling_are_worked_from_the_points()
    {
        // The first step (1 January 2028) buys 550,000 that grows 20% a year in a straight line. On 1 February 2028
        // (31 days) its gain is 9,342, capital gains tax at half of 50% is 2,336, so after tax it is 557,006: at least the
        // split (550,000) plus the home loan (10,050,000) less the offset (10,045,000). A lump sum clears the loan on
        // 15 February, so both projections are paid off on 1 March 2028, and neither is ever effectively paid off.
        var inputs = Paying(new(true, 10_000, 0, 8000, 0, 0, 2000, 5000)) with
        {
            OffsetCents = 10_045_000,
            LumpSums = [new(Sim.D(2028, 2, 15), 10_050_000)],
        };

        var result = LoanSimulator.Run(inputs);

        var r = Assert.IsType<LoanSimulationRecyclingResult>(result.Recycling);
        Assert.Equal(
            new LoanSimulationSellDown(
                Sim.D(2028, 2, 1), new LoanSimulationDuration(1, 1), 559_342, 2_336, 550_000, 5_000,
                Sim.D(2028, 3, 1), new LoanSimulationSellDownChange(0, 1, true)),
            r.SellDown);
        Assert.Equal(Sim.D(2028, 3, 1), result.Tiles.PaidOff);
        Assert.Equal(Sim.D(2028, 3, 1), r.PaidOffWithout);
        // At payoff the portfolio has grown 60 days: 550,000 x 20% x 60 / 365 = 18,082 more than the split. Property and
        // offset are the same with and without recycling, and both home loans are cleared.
        Assert.Equal(568_082, r.PortfolioCents);
        Assert.Equal(18_082, r.NetPositionVsWithoutCents);
    }

    [Fact]
    public void The_finder_says_available_now_when_the_headroom_at_the_start_reaches_the_amount()
    {
        var inputs = Paying(null, 20_000_000) with { Headroom = new(3_000_000, null, null) };

        var h = Assert.IsType<LoanSimulationHeadroomResult>(LoanSimulator.Run(inputs).Headroom);

        Assert.Equal(Sim.Start, h.FitsOn);
        Assert.Equal(new LoanSimulationDuration(0, 0), h.FitsIn);
        Assert.Equal(4_000_000, h.HeadroomThenCents);
        Assert.Equal(7500, h.LvrAfterBp);
    }

    [Fact]
    public void The_finder_gives_the_first_repayment_date_the_headroom_reaches_the_amount()
    {
        var inputs = Paying(null, 20_000_000) with { Headroom = new(5_000_000, 8000, null) };

        var h = Assert.IsType<LoanSimulationHeadroomResult>(LoanSimulator.Run(inputs).Headroom);

        // After seven payments the loan is 10,950,000 and the headroom 5,050,000; after six it is 4,900,000.
        Assert.Equal(Sim.D(2027, 8, 1), h.FitsOn);
        Assert.Equal(new LoanSimulationDuration(0, 7), h.FitsIn);
        Assert.Equal(5_050_000, h.HeadroomThenCents);
    }

    [Fact]
    public void The_finder_says_when_the_amount_is_not_reachable_with_the_most_headroom_and_its_date()
    {
        var inputs = Paying(null, 20_000_000) with { Headroom = new(5_000_000, 1000, Sim.D(2030, 1, 15)) };

        var result = LoanSimulator.Run(inputs);
        var h = Assert.IsType<LoanSimulationHeadroomResult>(result.Headroom);

        Assert.Null(h.FitsOn);
        Assert.Equal(2_000_000, h.BestCents);
        Assert.Equal(result.Tiles.PaidOff, h.BestOn);
        // The headroom on its own date: the first point on or after 15 January 2030, 1 February 2030 (37 payments made).
        Assert.Equal(Sim.D(2030, 2, 1), h.ByDate);
        Assert.Equal(0, h.ByDateCents);
        Assert.Equal(12_000_000 - 37 * 150_000, h.ByDateDebtCents);
    }

    [Fact]
    public void With_recycling_on_the_finder_reads_the_projection_that_holds_the_amount_back()
    {
        var inputs = Paying(AllOf(), 14_000_000) with { Headroom = new(500_000, 8000, null) };

        var result = LoanSimulator.Run(inputs);

        var held = Assert.IsAssignableFrom<IReadOnlyList<LoanSimulationPoint>>(result.Series.HoldingBack);
        Assert.True(Sim.At(held, Sim.D(2028, 1, 1)).SplitCents < Sim.At(result.Series.Strategy, Sim.D(2028, 1, 1)).SplitCents);
        // Cap on 1 January 2028: 80% of 14,000,000 less 10,350,000 is 850,000; holding 500,000 back leaves 350,000.
        Assert.Equal(350_000, Sim.At(held, Sim.D(2028, 1, 1)).SplitCents);
    }
}
