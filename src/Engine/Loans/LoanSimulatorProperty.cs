namespace Budgeting.Engine.Loans;

/// <summary>Property, the borrowing headroom finder and debt recycling's answer (SPEC 4.27, Advanced).</summary>
public static partial class LoanSimulator
{
    private const int UsableLvrBp = 8000;

    private static LoanSimulationPropertyResult PropertyOf(SimulationPlan plan, Projection strategy)
    {
        var start = strategy.Points[0];
        var fiveOn = plan.Start.AddMonths(60);
        var in5 = strategy.Points.FirstOrDefault(p => p.IsRepayment && p.Date >= fiveOn);
        if (!in5.IsRepayment) in5 = strategy.Last;
        return new LoanSimulationPropertyResult(At(start), At(in5), At(strategy.Last), Usable(start), Usable(in5));

        static LoanSimulationPropertyAt At(ProjectionPoint p) =>
            new(p.Date, p.Property, LvrOf(p.Balance + p.Split, p.Property) ?? 0, p.Property - p.Balance - p.Split);

        static long Usable(ProjectionPoint p) => Math.Max(0, Ratio(p.Property, UsableLvrBp, 10_000) - p.Balance - p.Split);
    }

    /// <summary>
    /// The finder: the first of the start and the repayment dates on which the headroom (max LVR x value, less the home
    /// loan and the split) reaches the amount, the most headroom and its date, and the headroom on a date of the person's.
    /// </summary>
    private static LoanSimulationHeadroomResult HeadroomOf(SimulationPlan plan, Projection source)
    {
        long Room(ProjectionPoint p) => Ratio(p.Property, plan.HeadroomMaxLvr, 10_000) - p.Balance - p.Split;
        var candidates = source.Points.Where(p => p.IsRepayment || p.Date == plan.Start).ToList();

        DateOnly? fitsOn = null;
        LoanSimulationDuration? fitsIn = null;
        long? then = null;
        int? lvrAfter = null;
        if (plan.HeadroomCents > 0)
        {
            foreach (var p in candidates)
            {
                if (Room(p) < plan.HeadroomCents) continue;
                fitsOn = p.Date;
                fitsIn = DurationBetween(plan.Start, p.Date);
                then = Room(p);
                lvrAfter = LvrOf(p.Balance + p.Split + plan.HeadroomCents, p.Property);
                break;
            }
        }

        var best = candidates[0];
        foreach (var p in candidates) if (Room(p) > Room(best)) best = p;

        DateOnly? byDate = null;
        long? byCents = null, byValue = null, byDebt = null;
        int? byLvr = null;
        if (plan.HeadroomByDate is { } wanted)
        {
            var at = candidates.FirstOrDefault(p => p.Date >= wanted);
            if (at.Date == default) at = candidates[^1];
            byDate = at.Date;
            byCents = Math.Max(0, Room(at));
            byValue = at.Property;
            byDebt = at.Balance + at.Split;
            byLvr = LvrOf(at.Balance + at.Split, at.Property);
        }

        return new LoanSimulationHeadroomResult(
            fitsOn, fitsIn, then, lvrAfter,
            Math.Max(0, Room(best)), best.Date,
            byDate, byCents, byValue, byDebt, byLvr,
            SampledPoints(source).Select(p => new LoanSimulationHeadroomPoint(p.Date, Math.Max(0, Room(p)))).ToList());
    }

    /// <summary>Debt recycling against your strategy without it, as the owner's simulator compares them.</summary>
    private static LoanSimulationRecyclingResult RecyclingOf(SimulationPlan plan, Projection rec, Projection without)
    {
        var tax = plan.Recycling!.TaxBp;
        var recEnd = rec.EndDate;
        var withoutEnd = without.EndDate;
        var later = recEnd > withoutEnd;
        var change = later ? DurationBetween(withoutEnd, recEnd) : DurationBetween(recEnd, withoutEnd);

        var last = rec.Last;
        var withPosition = last.Property + last.Portfolio + last.Offset - last.Split - last.Balance;
        var then = without.Points.Last(p => p.Date <= recEnd);
        var withoutPosition = then.Property + then.Offset - then.Balance;

        LoanSimulationSellDown? sellDown = null;
        foreach (var p in rec.Points)
        {
            if (!p.IsRepayment || p.Portfolio <= 0) continue;
            var cgt = Ratio(Math.Max(0, p.Portfolio - p.RecycledToDate), tax, 20_000);
            if (p.Portfolio - cgt < p.Split + p.Balance - p.Offset) continue;
            var comparedWith = without.EffectivelyPaidOff ?? withoutEnd;
            var earlier = p.Date < comparedWith;
            var between = earlier ? DurationBetween(p.Date, comparedWith) : DurationBetween(comparedWith, p.Date);
            sellDown = new LoanSimulationSellDown(
                p.Date,
                DurationBetween(plan.Start, p.Date),
                p.Portfolio,
                cgt,
                p.Split,
                Math.Max(0, p.Balance - p.Offset),
                comparedWith,
                new LoanSimulationSellDownChange(between.Years, between.Months, earlier));
            break;
        }

        return new LoanSimulationRecyclingResult(
            without.PaidOff,
            new LoanSimulationPaidOffChange(change.Years, change.Months, later),
            last.Portfolio,
            rec.Recycled,
            rec.Income,
            last.Split,
            rec.SplitInterest,
            rec.Refunds,
            rec.TaxPaid,
            rec.OutOfPocket,
            withPosition - withoutPosition,
            sellDown);
    }
}
