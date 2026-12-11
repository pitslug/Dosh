using System.Text.Json;
using Budgeting.Engine.Loans;

namespace Budgeting.Engine.Tests.Loans;

/// <summary>What a run refuses, what Simple leaves out, and what is listed as ignored (SPEC 4.27 "The inputs").</summary>
public class LoanSimulatorCheckTests
{
    private static readonly LoanSimulationInputs Valid = Sim.Monthly(12_000_000, 600, 120);

    private static string? CheckWith(Func<LoanSimulationInputs, LoanSimulationInputs> change) => LoanSimulator.Check(change(Valid));

    [Fact]
    public void Valid_inputs_have_no_refusal()
    {
        Assert.Null(LoanSimulator.Check(Valid));
    }

    public static TheoryData<string, Func<LoanSimulationInputs, LoanSimulationInputs>> Refusals => new()
    {
        { "The balance owing must be more than $0.00.", i => i with { BalanceCents = 0 } },
        { "The balance owing must be no more than $10,000,000,000.00.", i => i with { BalanceCents = LoanSimulator.MaxCents + 1 } },
        { "The interest rate must be between 0% and 100%.", i => i with { RateBasisPoints = 10_001 } },
        { "The interest rate must be between 0% and 100%.", i => i with { RateBasisPoints = -1 } },
        { "The start date must be between 1 Jan 1900 and 31 Dec 2999.", i => i with { StartDate = Sim.D(1899, 12, 31) } },
        { "The start date is too late: the projection would run past 31 Dec 2999.", i => i with { StartDate = Sim.D(2950, 1, 1), TermMonths = 600 } },
        { "The first repayment must be after the start date and no more than a month after it.", i => i with { FirstRepayment = Sim.Start } },
        { "The first repayment must be after the start date and no more than a month after it.", i => i with { FirstRepayment = Sim.D(2027, 2, 2) } },
        { "The first repayment must be after the start date and no more than a fortnight after it.", i => i with { Frequency = LoanSimulationFrequency.Fortnightly, FirstRepayment = Sim.D(2027, 1, 16) } },
        { "Enter the remaining term or the minimum repayment.", i => i with { TermMonths = null } },
        { "Enter the remaining term or the minimum repayment, not both.", i => i with { MinimumCents = 100_000 } },
        { "The remaining term must be between 1 month and 50 years.", i => i with { TermMonths = 0 } },
        { "The remaining term must be between 1 month and 50 years.", i => i with { TermMonths = 601 } },
        { "The minimum repayment must be more than $0.00.", i => i with { TermMonths = null, MinimumCents = 0 } },
        { "The offset balance cannot be below $0.00.", i => i with { OffsetCents = -1 } },
        { "The offset balance must be no more than $10,000,000,000.00.", i => i with { OffsetCents = LoanSimulator.MaxCents + 1 } },
        { "The offset money each month must be between −$10,000,000,000.00 and $10,000,000,000.00.", i => i with { OffsetMonthlyCents = -LoanSimulator.MaxCents - 1 } },
        { "The offset money each month must be between −$10,000,000,000.00 and $10,000,000,000.00.", i => i with { OffsetMonthlyCents = long.MinValue } },
        { "The offset money each month must be between −$10,000,000,000.00 and $10,000,000,000.00.", i => i with { OffsetMonthlyCents = long.MaxValue } },
        { "Each lump sum needs a date and an amount.", i => i with { LumpSums = [null!] } },
        { "Each rate change needs a date and a rate.", i => i with { RateChanges = [new(Sim.D(2027, 5, 1), 500, false), null!] } },
        { "Each redraw needs a date and an amount.", i => i with { Advanced = true, Redraws = [null!] } },
        { "The balance owing must be more than $0.00.", i => i with { BalanceCents = long.MinValue } },
        { "The minimum repayment must be more than $0.00.", i => i with { TermMonths = null, MinimumCents = long.MinValue } },
        { "Your repayment must be more than $0.00, or empty to pay the minimum.", i => i with { RepaymentCents = long.MinValue } },
        { "Your repayment must be more than $0.00, or empty to pay the minimum.", i => i with { RepaymentCents = 0 } },
        { "A lump sum must be more than $0.00.", i => i with { LumpSums = [new(Sim.D(2027, 5, 1), 0)] } },
        { "A lump sum must be no more than $10,000,000,000.00.", i => i with { LumpSums = [new(Sim.D(2027, 5, 1), LoanSimulator.MaxCents + 1)] } },
        { "A lump sum's date must be between 1 Jan 1900 and 31 Dec 2999.", i => i with { LumpSums = [new(Sim.D(3000, 1, 1), 100)] } },
        { "Enter at most 50 lump sums.", i => i with { LumpSums = Enumerable.Range(0, 51).Select(n => new LoanSimulationDatedAmount(Sim.D(2027, 5, 1).AddDays(n), 100)).ToList() } },
        { "A rate change must be between 0% and 100%.", i => i with { RateChanges = [new(Sim.D(2027, 5, 1), 10_001, false)] } },
        { "Two rate changes are on 1 May 2027.", i => i with { RateChanges = [new(Sim.D(2027, 5, 1), 500, false), new(Sim.D(2027, 5, 1), 550, true)] } },
        { "Enter at most 50 rate changes.", i => i with { RateChanges = Enumerable.Range(0, 51).Select(n => new LoanSimulationRateChange(Sim.D(2027, 5, 1).AddDays(n), 500, false)).ToList() } },
        { "The repayment growth must be between 0% and 20%.", i => i with { Advanced = true, RepaymentGrowthBp = 2001 } },
        { "The offset money growth must be between 0% and 20%.", i => i with { Advanced = true, OffsetGrowthBp = -1 } },
        { "The bonus must be more than $0.00.", i => i with { Advanced = true, Bonus = new(0, Sim.D(2027, 9, 1), 0, LoanSimulationBonusTo.Loan) } },
        { "The bonus growth must be between 0% and 20%.", i => i with { Advanced = true, Bonus = new(100, Sim.D(2027, 9, 1), 2001, LoanSimulationBonusTo.Loan) } },
        { "The date the bonus is first paid must be between 1 Jan 1900 and 31 Dec 2999.", i => i with { Advanced = true, Bonus = new(100, Sim.D(1800, 9, 1), 0, LoanSimulationBonusTo.Loan) } },
        { "A redraw must be more than $0.00.", i => i with { Advanced = true, Redraws = [new(Sim.D(2027, 5, 1), -5)] } },
        { "Enter at most 50 redraws.", i => i with { Advanced = true, Redraws = Enumerable.Range(0, 51).Select(n => new LoanSimulationDatedAmount(Sim.D(2027, 5, 1).AddDays(n), 100)).ToList() } },
        { "The property value must be more than $0.00.", i => i with { Advanced = true, Property = new(0, 0) } },
        { "The property growth must be between −20% and 20%.", i => i with { Advanced = true, Property = new(100_000_000, -2001) } },
        { "The amount to take out cannot be below $0.00.", i => i with { Advanced = true, Property = new(100_000_000, 0), Headroom = new(-1, null, null) } },
        { "The max LVR must be between 0.01% and 100%.", i => i with { Advanced = true, Property = new(100_000_000, 0), Headroom = new(null, 0, null) } },
        { "The headroom date must be between 1 Jan 1900 and 31 Dec 2999.", i => i with { Advanced = true, Property = new(100_000_000, 0), Headroom = new(null, null, Sim.D(3001, 1, 1)) } },
        { "Debt recycling needs a property value.", i => i with { Advanced = true, Recycling = Recycling() } },
        { "The share recycled must be between 0% and 100%.", i => i with { Advanced = true, Property = new(100_000_000, 0), Recycling = Recycling() with { ShareBp = 10_001 } } },
        { "The amount recycled each year cannot be below $0.00.", i => i with { Advanced = true, Property = new(100_000_000, 0), Recycling = Recycling() with { FixedYearCents = -1 } } },
        { "The recycling max LVR must be between 0.01% and 100%.", i => i with { Advanced = true, Property = new(100_000_000, 0), Recycling = Recycling() with { MaxLvrBp = 10_001 } } },
        { "The investment split rate must be between 0% and 100%.", i => i with { Advanced = true, Property = new(100_000_000, 0), Recycling = Recycling() with { RateBasisPoints = -1 } } },
        { "The income yield must be between 0% and 100%.", i => i with { Advanced = true, Property = new(100_000_000, 0), Recycling = Recycling() with { YieldBp = 10_001 } } },
        { "The portfolio growth must be between −20% and 20%.", i => i with { Advanced = true, Property = new(100_000_000, 0), Recycling = Recycling() with { GrowthBp = 2001 } } },
        { "The tax rate must be between 0% and 60%.", i => i with { Advanced = true, Property = new(100_000_000, 0), Recycling = Recycling() with { TaxBp = 6001 } } },
    };

    private static LoanSimulationRecycling Recycling() => new(true, 10_000, 0, 8000, null, 400, 400, 3250);

    [Theory]
    [MemberData(nameof(Refusals))]
    public void Every_bound_is_refused_in_plain_words_naming_the_box(string words, Func<LoanSimulationInputs, LoanSimulationInputs> change)
    {
        Assert.Equal(words, CheckWith(change));
        var refused = Assert.Throws<LoanSimulationRefusedException>(() => LoanSimulator.Run(change(Valid)));
        Assert.Equal(words, refused.Words);
    }

    public static TheoryData<string, Func<LoanSimulationInputs, LoanSimulationInputs>> AdvancedRefusalsInSimple => new()
    {
        { "repayment growth", i => i with { RepaymentGrowthBp = 99_999 } },
        { "offset money growth", i => i with { OffsetGrowthBp = -5 } },
        { "bonus", i => i with { Bonus = new(-1, Sim.D(1800, 1, 1), 99_999, LoanSimulationBonusTo.Loan) } },
        { "redraws", i => i with { Redraws = Enumerable.Range(0, 60).Select(n => new LoanSimulationDatedAmount(Sim.D(3100, 1, 1), -1)).ToList() } },
        { "property", i => i with { Property = new(-1, 99_999) } },
        { "headroom", i => i with { Property = new(100_000_000, 0), Headroom = new(-1, 0, Sim.D(3100, 1, 1)) } },
        { "recycling without a property", i => i with { Recycling = Recycling() } },
        { "recycling out of bounds", i => i with { Property = new(100_000_000, 0), Recycling = new(true, -1, -1, 0, -1, -1, 99_999, 99_999) } },
    };

    [Theory]
    [MemberData(nameof(AdvancedRefusalsInSimple))]
    public void Each_Advanced_input_is_left_out_of_every_refusal_while_Simple_is_on(string what, Func<LoanSimulationInputs, LoanSimulationInputs> change)
    {
        Assert.Null(LoanSimulator.Check(change(Valid)));
        Assert.NotNull(LoanSimulator.Check(change(Valid) with { Advanced = true }));
        Assert.NotNull(what);
    }

    private static LoanSimulationInputs Same(LoanSimulationInputs i) => i;

    private static LoanSimulationInputs WithProperty(LoanSimulationInputs i) => i with { Property = new(30_000_000, 400) };

    /// <summary>Each row: what the baseline holds already, and the one Advanced input added to it.</summary>
    public static TheoryData<string, Func<LoanSimulationInputs, LoanSimulationInputs>, Func<LoanSimulationInputs, LoanSimulationInputs>> AdvancedFiguresInSimple => new()
    {
        { "repayment growth", Same, i => i with { RepaymentGrowthBp = 1000 } },
        { "offset money growth", Same, i => i with { OffsetGrowthBp = 1000 } },
        { "bonus", Same, i => i with { Bonus = new(500_000, Sim.D(2027, 6, 1), 500, LoanSimulationBonusTo.Loan) } },
        { "redraws", Same, i => i with { Redraws = [new(Sim.D(2028, 1, 10), 2_000_000)] } },
        { "property", Same, i => i with { Property = new(100_000_000, 400) } },
        { "headroom", WithProperty, i => i with { Headroom = new(1_000_000, 7000, Sim.D(2030, 1, 1)) } },
        { "recycling", WithProperty, i => i with { Recycling = Recycling() } },
    };

    [Theory]
    [MemberData(nameof(AdvancedFiguresInSimple))]
    public void Each_Advanced_input_is_left_out_of_every_figure_while_Simple_is_on(
        string what, Func<LoanSimulationInputs, LoanSimulationInputs> holds, Func<LoanSimulationInputs, LoanSimulationInputs> change)
    {
        var baseline = holds(Valid with { OffsetCents = 500_000, OffsetMonthlyCents = 20_000, RepaymentCents = 150_000 });

        var simple = LoanSimulator.Run(change(baseline));

        Assert.Equal(Json(LoanSimulator.Run(baseline)), Json(simple));
        Assert.NotEqual(Json(LoanSimulator.Run(baseline with { Advanced = true })), Json(LoanSimulator.Run(change(baseline) with { Advanced = true })));
        Assert.Null(simple.Property);
        Assert.Null(simple.Headroom);
        Assert.Null(simple.Recycling);
        Assert.NotNull(what);
    }

    private static string Json(LoanSimulationResult result) => JsonSerializer.Serialize(result);

    [Fact]
    public void A_dated_input_on_or_before_the_start_is_left_out_of_the_sums_and_listed_in_ignored()
    {
        var plain = Valid with { Advanced = true, LumpSums = [new(Sim.D(2027, 7, 1), 100_000)] };
        var stale = plain with
        {
            LumpSums = [new(Sim.D(2027, 7, 1), 100_000), new(Sim.Start, 900_000)],
            RateChanges = [new(Sim.D(2026, 12, 1), 900, true)],
            Redraws = [new(Sim.D(2026, 6, 1), 300_000)],
        };

        var a = LoanSimulator.Run(plain);
        var b = LoanSimulator.Run(stale);

        Assert.Equal(
            new[] { new LoanSimulationIgnored("redraw", Sim.D(2026, 6, 1)), new LoanSimulationIgnored("rateChange", Sim.D(2026, 12, 1)), new LoanSimulationIgnored("lumpSum", Sim.Start) },
            b.Ignored);
        Assert.Equal(Json(a with { Ignored = [] }), Json(b with { Ignored = [] }));
    }

    [Fact]
    public void Null_lists_read_as_empty_and_a_null_redraw_is_not_read_in_Simple()
    {
        Assert.Null(LoanSimulator.Check(Valid with { LumpSums = null!, RateChanges = null!, Redraws = null! }));
        Assert.Null(LoanSimulator.Check(Valid with { Redraws = [null!] }));
        Assert.Null(LoanSimulator.Check(Valid with { Advanced = true, LumpSums = null!, RateChanges = null!, Redraws = null! }));
    }

    [Fact]
    public void A_redraw_before_the_start_is_not_listed_while_Simple_is_on()
    {
        var result = LoanSimulator.Run(Valid with { Redraws = [new(Sim.D(2026, 6, 1), 300_000)] });

        Assert.Empty(result.Ignored);
    }

    [Fact]
    public void Two_rate_changes_on_one_date_before_the_start_are_ignored_not_refused()
    {
        var inputs = Valid with { RateChanges = [new(Sim.D(2026, 5, 1), 500, false), new(Sim.D(2026, 5, 1), 550, true)] };

        Assert.Null(LoanSimulator.Check(inputs));
        Assert.Equal(2, LoanSimulator.Run(inputs).Ignored.Count);
    }

    [Fact]
    public void Figures_growing_past_ten_to_the_fifteen_cents_are_refused_not_overflowed()
    {
        var inputs = Sim.Monthly(1_000_000, 600, 600) with
        {
            OffsetMonthlyCents = LoanSimulator.MaxCents,
            Advanced = true,
            OffsetGrowthBp = 2000,
        };

        Assert.Null(LoanSimulator.Check(inputs));
        var refused = Assert.Throws<LoanSimulationRefusedException>(() => LoanSimulator.Run(inputs));
        Assert.Equal("These figures grow too large to project.", refused.Words);

        // In Simple the growth is not counted, and six hundred months of the largest amount stay under the cap.
        var simple = LoanSimulator.Run(inputs with { Advanced = false });
        Assert.True(simple.Tiles.Cleared);
    }

    [Fact]
    public void A_property_growing_past_the_cap_is_refused()
    {
        var inputs = Sim.Monthly(1_000_000, 600, 600) with { Advanced = true, Property = new(LoanSimulator.MaxCents, 2000) };

        var refused = Assert.Throws<LoanSimulationRefusedException>(() => LoanSimulator.Run(inputs));
        Assert.Equal("These figures grow too large to project.", refused.Words);
    }

    [Fact]
    public void A_bonus_rolled_forward_past_the_cap_is_refused()
    {
        var inputs = Valid with { Advanced = true, Bonus = new(LoanSimulator.MaxCents, Sim.D(1900, 1, 1), 2000, LoanSimulationBonusTo.Offset) };

        var refused = Assert.Throws<LoanSimulationRefusedException>(() => LoanSimulator.Run(inputs));
        Assert.Equal("These figures grow too large to project.", refused.Words);
    }

    [Fact]
    public void A_periods_interest_at_the_cap_is_worked_exactly_in_128_bits()
    {
        // 10^15 cents at 100.00% for 31 days: 10^15 x 10,000 x 31 / 3,650,000.
        var total = (Int128)LoanSimulator.MaxFigureCents * 10_000 * 31;

        Assert.Equal(84_931_506_849_315, LoanSimulator.PeriodInterest(total));
    }
}
