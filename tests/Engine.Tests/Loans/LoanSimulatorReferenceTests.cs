using System.Diagnostics;
using Budgeting.Engine.Loans;

namespace Budgeting.Engine.Tests.Loans;

/// <summary>
/// The owner's example against the owner's own simulator, and a loose timing guard (SPEC 4.27 "Building 4.27").
/// </summary>
public class LoanSimulatorReferenceTests
{
    /// <summary>The owner's example figures, dated from 10 December 2026 as the mock-up dates them.</summary>
    internal static LoanSimulationInputs OwnersExample(bool recycling = true) => new()
    {
        BalanceCents = 65_000_000,
        RateBasisPoints = 610,
        Frequency = LoanSimulationFrequency.Fortnightly,
        StartDate = Sim.D(2026, 12, 10),
        TermMonths = 27 * 12,
        OffsetCents = 4_000_000,
        OffsetMonthlyCents = 150_000,
        RepaymentCents = 210_000,
        LumpSums = [new(Sim.D(2027, 7, 15), 1_500_000)],
        RateChanges = [new(Sim.D(2027, 12, 10), 585, false)],
        Advanced = true,
        RepaymentGrowthBp = 500,
        Bonus = new(1_000_000, Sim.D(2027, 9, 15), 500, LoanSimulationBonusTo.Loan),
        Redraws = [new(Sim.D(2028, 12, 10), 12_000_000)],
        Property = new(110_000_000, 400),
        Headroom = new(20_000_000, 8000, null),
        Recycling = new(recycling, 10_000, 0, 8000, null, 400, 400, 4700),
    };

    // The owner's simulator: its simulate() run on its EXAMPLE inputs with the start on 10 December 2026 (12 December 2026).
    private static readonly DateOnly OwnerMinimumPaidOff = new(2053, 11, 19);
    private const long OwnerMinimumInterestCents = 64_463_908;
    private static readonly DateOnly OwnerStrategyPaidOff = new(2038, 8, 3);
    private const long OwnerStrategyInterestCents = 22_063_064;
    private static readonly DateOnly OwnerRecyclingPaidOff = new(2038, 9, 28);
    private const long OwnerRecyclingInterestCents = 22_253_075;

    // The same, monthly, paying $4,550.00 a month. Both simulators step calendar months there.
    private static readonly DateOnly OwnerMonthlyMinimumPaidOff = new(2053, 12, 10);
    private const long OwnerMonthlyMinimumInterestCents = 64_516_289;
    private static readonly DateOnly OwnerMonthlyStrategyPaidOff = new(2038, 8, 10);
    private const long OwnerMonthlyStrategyInterestCents = 22_151_203;
    private static readonly DateOnly OwnerMonthlyRecyclingPaidOff = new(2038, 10, 10);
    private const long OwnerMonthlyRecyclingInterestCents = 22_341_596;

    private static void WithinAMonth(DateOnly owner, DateOnly? engine)
    {
        Assert.NotNull(engine);
        Assert.InRange(engine!.Value, owner.AddMonths(-1), owner.AddMonths(1));
    }

    private static void WithinHalfAPercent(long owner, long engine) =>
        Assert.True(Math.Abs(engine - owner) * 1000 <= owner * 5, $"Engine {engine} against the owner's {owner}.");

    [Fact]
    public void The_owners_example_strategy_is_within_a_month_of_payoff_and_half_a_percent_of_interest_of_the_owners_simulator()
    {
        var withRecycling = LoanSimulator.Run(OwnersExample());
        var without = LoanSimulator.Run(OwnersExample(recycling: false));

        WithinAMonth(OwnerStrategyPaidOff, without.Tiles.PaidOff);
        WithinHalfAPercent(OwnerStrategyInterestCents, without.Tiles.TotalInterestCents);
        WithinAMonth(OwnerRecyclingPaidOff, withRecycling.Tiles.PaidOff);
        WithinHalfAPercent(OwnerRecyclingInterestCents, withRecycling.Tiles.TotalInterestCents);
        Assert.Equal(without.Tiles.PaidOff, withRecycling.Recycling!.PaidOffWithout);
    }

    [Fact]
    public void The_owners_example_paid_monthly_is_within_a_month_of_payoff_and_half_a_percent_of_interest_on_every_line()
    {
        var monthly = OwnersExample() with { Frequency = LoanSimulationFrequency.Monthly, RepaymentCents = 455_000 };

        var withRecycling = LoanSimulator.Run(monthly);
        var without = LoanSimulator.Run(monthly with { Recycling = monthly.Recycling! with { On = false } });

        WithinAMonth(OwnerMonthlyMinimumPaidOff, withRecycling.Tiles.MinimumPaidOff);
        WithinHalfAPercent(OwnerMonthlyMinimumInterestCents, withRecycling.Tiles.MinimumTotalInterestCents);
        WithinAMonth(OwnerMonthlyStrategyPaidOff, without.Tiles.PaidOff);
        WithinHalfAPercent(OwnerMonthlyStrategyInterestCents, without.Tiles.TotalInterestCents);
        WithinAMonth(OwnerMonthlyRecyclingPaidOff, withRecycling.Tiles.PaidOff);
        WithinHalfAPercent(OwnerMonthlyRecyclingInterestCents, withRecycling.Tiles.TotalInterestCents);
    }

    /// <summary>
    /// Minimum only, fortnightly, is the one line outside a month and half a percent, for the documented difference of
    /// whole 14-day fortnights (the owner's simulator spaces them 365 / 26 days apart). Over 702 fortnights that ends the
    /// term 27 days sooner (end date 6 Nov 2053), and a 14-day fortnight charges 364/365 of the interest the annuity's
    /// rate / 26 assumes, so the minimum clears the loan two fortnights before its end date: 9 Oct 2053 and $640,977.49
    /// against the owner's 19 Nov 2053 and $644,639.08 (41 days, -0.57%). The monthly test above, where both step
    /// calendar months, holds this line to the spec's bounds.
    /// </summary>
    [Fact]
    public void The_owners_example_minimum_only_fortnightly_differs_only_by_whole_fortnights()
    {
        var result = LoanSimulator.Run(OwnersExample());

        Assert.Equal(new DateOnly(2053, 11, 6), result.Term.EndDate);
        Assert.Equal(result.Term.EndDate.AddDays(-28), result.Tiles.MinimumPaidOff);
        Assert.Equal(OwnerMinimumPaidOff.AddDays(-41), result.Tiles.MinimumPaidOff);
        Assert.InRange(OwnerMinimumInterestCents - result.Tiles.MinimumTotalInterestCents, OwnerMinimumInterestCents * 5 / 1000, OwnerMinimumInterestCents * 6 / 1000);
    }

    [Fact]
    public void A_fifty_year_weekly_run_with_every_Advanced_part_on_takes_well_under_a_second()
    {
        var inputs = OwnersExample() with
        {
            Frequency = LoanSimulationFrequency.Weekly,
            TermMonths = 600,
            BalanceCents = 200_000_000,
            RepaymentCents = 100_000,
            RateChanges = [new(Sim.D(2027, 12, 10), 585, false), new(Sim.D(2035, 3, 1), 720, false), new(Sim.D(2050, 3, 1), 480, false)],
            Redraws = [new(Sim.D(2028, 12, 10), 12_000_000), new(Sim.D(2040, 1, 1), 5_000_000)],
            Property = new(300_000_000, 400),
        };
        LoanSimulator.Run(inputs);

        var clock = Stopwatch.StartNew();
        var result = LoanSimulator.Run(inputs);
        clock.Stop();

        Assert.NotNull(result.Series.HoldingBack);
        Assert.NotNull(result.Series.WithoutRecycling);
        Assert.True(clock.ElapsedMilliseconds < 1000, $"The run took {clock.ElapsedMilliseconds} ms.");
    }
}
