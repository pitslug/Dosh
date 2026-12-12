namespace Budgeting.Engine.Loans;

/// <summary>
/// The loan simulator (SPEC 4.27): a projection of a loan, minimum repayments alone against the person's own strategy.
/// Pure and deterministic, integer cents and basis points only: a period's interest is accumulated day by day in 128 bits
/// and divided once, every other product goes through <see cref="Money.MultiplyRatio"/>, and the annuity's power is
/// worked exactly. Any figure passing 10^15 cents stops the run with words, never an overflow.
/// </summary>
public static partial class LoanSimulator
{
    /// <summary>The largest amount an input may hold (the importer's bound, <c>ImportPlanner.MaxCents</c>).</summary>
    public const long MaxCents = 1_000_000_000_000;

    /// <summary>No figure in a projection may pass this many cents either way.</summary>
    public const long MaxFigureCents = 1_000_000_000_000_000;

    /// <summary>The most entries a list (lump sums, rate changes, redraws) may hold.</summary>
    public const int MaxEntries = 50;

    /// <summary>
    /// Runs the simulation. Throws <see cref="LoanSimulationRefusedException"/> with the words of <see cref="Check"/>, or
    /// with "These figures grow too large to project." when a figure passes 10^15 cents.
    /// </summary>
    public static LoanSimulationResult Run(LoanSimulationInputs inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        if (SafePlan(inputs, out var plan) is { } words) throw new LoanSimulationRefusedException(words);
        try
        {
            return Answer(plan!);
        }
        catch (OverflowException)
        {
            // Every figure is guarded below 10^15 cents; this only catches an intermediate the guards did not foresee.
            throw TooLarge();
        }
    }

    private static LoanSimulationResult Answer(SimulationPlan plan)
    {
        var recyclingOn = plan.Recycling is not null;
        var minimum = Projection.MinimumOnly(plan);
        var strategy = Projection.Strategy(plan, recycle: recyclingOn);
        var without = recyclingOn ? Projection.Strategy(plan, recycle: false) : null;
        var holding = recyclingOn && plan.HeadroomCents > 0 ? Projection.Strategy(plan, recycle: true, reserve: plan.HeadroomCents) : null;

        var repaymentNow = Math.Max(plan.Repayment ?? plan.Minimum, plan.Minimum);
        var timeSaved = new LoanSimulationDuration(0, 0);
        if (strategy.PaidOff is { } paidOff && minimum.EndDate > paidOff) timeSaved = DurationBetween(paidOff, minimum.EndDate);
        var tiles = new LoanSimulationTiles(
            strategy.PaidOff,
            strategy.PaidOff is { } d ? DurationBetween(plan.Start, d) : null,
            strategy.EffectivelyPaidOff,
            minimum.PaidOff,
            strategy.PaidOff is not null,
            timeSaved,
            strategy.TotalInterest,
            minimum.TotalInterest,
            minimum.TotalInterest - strategy.TotalInterest,
            repaymentNow,
            plan.Minimum,
            repaymentNow - plan.Minimum);

        return new LoanSimulationResult(
            new LoanSimulationTerm(plan.Periods, plan.End, plan.Minimum),
            tiles,
            new LoanSimulationSeries(Sampled(minimum), Sampled(strategy), without is null ? null : Sampled(without), holding is null ? null : Sampled(holding)),
            Milestones(plan, strategy),
            strategy.Years.Select(y => YearOf(y, strategy.HasProperty)).ToList(),
            plan.Property is null ? null : PropertyOf(plan, strategy),
            plan.Property is null ? null : HeadroomOf(plan, holding ?? strategy),
            without is null ? null : RecyclingOf(plan, strategy, without),
            plan.Ignored);
    }

    /// <summary>The start, the last repayment of each calendar month, and the end.</summary>
    private static List<ProjectionPoint> SampledPoints(Projection projection)
    {
        var points = projection.Points;
        var kept = new List<ProjectionPoint>(points.Count / 2 + 2) { points[0] };
        for (var i = 1; i < points.Count; i++)
        {
            var point = points[i];
            if (!point.IsRepayment) { kept.Add(point); continue; }
            var next = i + 1 < points.Count && points[i + 1].IsRepayment ? points[i + 1] : (ProjectionPoint?)null;
            if (next is null || next.Value.Date.Month != point.Date.Month || next.Value.Date.Year != point.Date.Year) kept.Add(point);
        }
        return kept;
    }

    private static List<LoanSimulationPoint> Sampled(Projection projection) =>
        SampledPoints(projection).Select(p => PointOf(p, projection.HasProperty)).ToList();

    private static LoanSimulationPoint PointOf(ProjectionPoint p, bool hasProperty) => new(
        p.Date,
        p.Balance,
        p.Offset,
        Math.Max(0, p.Balance - p.Offset),
        p.InterestToDate,
        p.PaidToDate,
        p.Property,
        p.Split,
        p.Portfolio,
        hasProperty ? LvrOf(p.Balance + p.Split, p.Property) : null);

    /// <summary>Debt over value in basis points, half away from zero; null without a value.</summary>
    internal static int? LvrOf(long debt, long value)
    {
        if (value <= 0) return null;
        var bp = RoundDiv((Int128)debt * 10_000, value);
        return bp > int.MaxValue ? int.MaxValue : (int)bp;
    }

    private static LoanSimulationMilestones Milestones(SimulationPlan plan, Projection strategy)
    {
        var repayments = strategy.Points.Where(p => p.IsRepayment).ToList();
        DateOnly? Below(int percent) =>
            repayments.FirstOrDefault(p => (Int128)p.Balance * 100 <= (Int128)plan.Balance * percent) is { IsRepayment: true } hit ? hit.Date : null;
        var offsetHalf = repayments.FirstOrDefault(p => p.Balance > 0 && (Int128)p.Offset * 2 >= p.Balance);
        var share = strategy.TotalPaid > 0 ? RoundDiv((Int128)strategy.TotalInterest * 10_000, strategy.TotalPaid) : 0;
        return new LoanSimulationMilestones(
            strategy.EffectivelyPaidOff,
            strategy.PaidOff,
            Below(75),
            Below(50),
            Below(25),
            offsetHalf.IsRepayment ? offsetHalf.Date : null,
            strategy.TotalPaid,
            share > int.MaxValue ? int.MaxValue : (int)share);
    }

    private static LoanSimulationYear YearOf(ProjectionYear y, bool hasProperty)
    {
        var c = y.Close;
        return new LoanSimulationYear(
            y.Fy,
            y.Repaid,
            y.Interest,
            y.Repaid - y.Interest,
            c.Balance,
            c.Offset,
            Math.Max(0, c.Balance - c.Offset),
            c.Property,
            hasProperty ? LvrOf(c.Balance + c.Split, c.Property) : null,
            c.Split,
            c.Portfolio);
    }
}
