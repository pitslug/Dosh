namespace Budgeting.Engine.Loans;

/// <summary>
/// The inputs as the sums count them: Advanced parts left out in Simple, dated inputs on or before the start left out,
/// same-day amounts added together, and the term worked out.
/// </summary>
internal sealed class SimulationPlan
{
    public required long Balance { get; init; }
    public required int Rate { get; init; }
    public required LoanSimulationFrequency Frequency { get; init; }
    public required int PeriodsPerYear { get; init; }
    public required DateOnly Start { get; init; }
    public required DateOnly First { get; init; }
    /// <summary>Repayment k (0 the first) is <see cref="Anchor"/> plus k + <see cref="AnchorOffset"/> periods.</summary>
    public required DateOnly Anchor { get; init; }
    public required int AnchorOffset { get; init; }
    public required int Periods { get; init; }
    public required DateOnly End { get; init; }
    public required DateOnly Stop { get; init; }
    public required long Minimum { get; init; }
    public required long Offset { get; init; }
    public required long OffsetMonthly { get; init; }
    public required long? Repayment { get; init; }
    public required (DateOnly Date, int Rate)[] Rates { get; init; }
    public required (DateOnly Date, long Cents)[] Lumps { get; init; }
    public required bool Advanced { get; init; }
    public required int RepaymentGrowth { get; init; }
    public required int OffsetGrowth { get; init; }
    public required LoanSimulationBonus? Bonus { get; init; }
    public required (DateOnly Date, long Cents)[] Redraws { get; init; }
    public required LoanSimulationProperty? Property { get; init; }
    public required int HeadroomMaxLvr { get; init; }
    public required long HeadroomCents { get; init; }
    public required DateOnly? HeadroomByDate { get; init; }
    public required LoanSimulationRecycling? Recycling { get; init; }
    public required IReadOnlyList<LoanSimulationIgnored> Ignored { get; init; }
    public required AnnuityTable Annuities { get; init; }
}

public static partial class LoanSimulator
{
    public static readonly DateOnly MinDate = new(1900, 1, 1);
    public static readonly DateOnly MaxDate = new(2999, 12, 31);

    internal const int DefaultMaxLvrBp = 8000;

    /// <summary>
    /// The plain words refusing these inputs, naming the box, or null when they may be run. In Simple no Advanced input
    /// is checked. Figures that grow too large are found only by <see cref="Run"/>.
    /// </summary>
    public static string? Check(LoanSimulationInputs inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        return SafePlan(inputs, out _);
    }

    /// <summary><see cref="Plan"/>, with anything it finds too large given as words rather than thrown.</summary>
    internal static string? SafePlan(LoanSimulationInputs inputs, out SimulationPlan? plan)
    {
        plan = null;
        try
        {
            return Plan(inputs, out plan);
        }
        catch (LoanSimulationRefusedException refused)
        {
            return refused.Words;
        }
        catch (OverflowException)
        {
            return TooLargeWords;
        }
    }

    /// <summary>The kth repayment date of a plan (0 is the first).</summary>
    internal static DateOnly RepaymentDate(SimulationPlan plan, int k) =>
        RepaymentDate(plan.Anchor, plan.Frequency, k + plan.AnchorOffset);

    /// <summary>Checks the inputs and, when they may be run, gives the plan the sums use.</summary>
    internal static string? Plan(LoanSimulationInputs i, out SimulationPlan? plan)
    {
        plan = null;
        var lumps = i.LumpSums ?? [];
        var rates = i.RateChanges ?? [];
        var adv = i.Advanced;
        var redraws = adv ? i.Redraws ?? [] : [];

        var words =
            Positive(i.BalanceCents, "The balance owing")
            ?? Between(i.RateBasisPoints, 0, 10_000, "The interest rate")
            ?? InBounds(i.StartDate, "The start date")
            ?? (Enum.IsDefined(i.Frequency) ? null : "How often must be weekly, fortnightly or monthly.");
        if (words is not null) return words;

        var oneOn = LatestFirstRepayment(i.StartDate, i.Frequency);
        var first = i.FirstRepayment ?? oneOn;
        if (first <= i.StartDate || first > oneOn)
            return $"The first repayment must be after the start date and no more than a {PeriodWords(i.Frequency)} after it.";

        if (i.TermMonths is null && i.MinimumCents is null) return "Enter the remaining term or the minimum repayment.";
        if (i.TermMonths is not null && i.MinimumCents is not null) return "Enter the remaining term or the minimum repayment, not both.";
        if (i.TermMonths is { } t && (t < 1 || t > 600)) return "The remaining term must be between 1 month and 50 years.";

        words =
            (i.MinimumCents is { } m ? Positive(m, "The minimum repayment") : null)
            ?? NotBelowZero(i.OffsetCents, "The offset balance")
            ?? (i.OffsetMonthlyCents < -MaxCents || i.OffsetMonthlyCents > MaxCents
                ? $"The offset money each month must be between {MoneyWords(-MaxCents)} and {MoneyWords(MaxCents)}."
                : null)
            ?? (i.RepaymentCents is { } r && (r <= 0 || r > MaxCents)
                ? r <= 0 ? "Your repayment must be more than $0.00, or empty to pay the minimum." : TooMuch("Your repayment")
                : null)
            ?? Entries(lumps.Count, "lump sums")
            ?? lumps.Select(e => e is null ? "Each lump sum needs a date and an amount." : InBounds(e.Date, "A lump sum's date") ?? Positive(e.Cents, "A lump sum")).FirstOrDefault(w => w is not null)
            ?? Entries(rates.Count, "rate changes")
            ?? rates.Select(e => e is null ? "Each rate change needs a date and a rate." : InBounds(e.Date, "A rate change's date") ?? Between(e.RateBasisPoints, 0, 10_000, "A rate change")).FirstOrDefault(w => w is not null)
            ?? rates.Where(e => e.Date > i.StartDate).GroupBy(e => e.Date).Where(g => g.Count() > 1).Select(g => $"Two rate changes are on {DateWords(g.Key)}.").FirstOrDefault();
        if (words is not null) return words;

        LoanSimulationProperty? property = null;
        LoanSimulationRecycling? recycling = null;
        var headroomLvr = DefaultMaxLvrBp;
        long headroomCents = 0;
        DateOnly? headroomBy = null;
        if (adv)
        {
            words =
                Between(i.RepaymentGrowthBp, 0, 2_000, "The repayment growth")
                ?? Between(i.OffsetGrowthBp, 0, 2_000, "The offset money growth")
                ?? (i.Bonus is { } b
                    ? Positive(b.Cents, "The bonus")
                      ?? InBounds(b.FirstDate, "The date the bonus is first paid")
                      ?? Between(b.GrowthBp, 0, 2_000, "The bonus growth")
                      ?? (Enum.IsDefined(b.To) ? null : "The bonus goes to the loan or the offset account.")
                    : null)
                ?? Entries(redraws.Count, "redraws")
                ?? redraws.Select(e => e is null ? "Each redraw needs a date and an amount." : InBounds(e.Date, "A redraw's date") ?? Positive(e.Cents, "A redraw")).FirstOrDefault(w => w is not null)
                ?? (i.Property is { } p
                    ? Positive(p.ValueCents, "The property value") ?? Between(p.GrowthBp, -2_000, 2_000, "The property growth")
                    : null);
            if (words is not null) return words;
            property = i.Property;

            if (property is not null && i.Headroom is { } h)
            {
                words =
                    (h.Cents is { } c ? NotBelowZero(c, "The amount to take out") : null)
                    ?? (h.MaxLvrBp is { } l ? Between(l, 1, 10_000, "The max LVR") : null)
                    ?? (h.ByDate is { } d ? InBounds(d, "The headroom date") : null);
                if (words is not null) return words;
                headroomLvr = h.MaxLvrBp ?? DefaultMaxLvrBp;
                headroomCents = h.Cents ?? 0;
                headroomBy = h.ByDate;
            }

            if (i.Recycling is { On: true } rc)
            {
                if (property is null) return "Debt recycling needs a property value.";
                words =
                    Between(rc.ShareBp, 0, 10_000, "The share recycled")
                    ?? NotBelowZero(rc.FixedYearCents, "The amount recycled each year")
                    ?? (rc.MaxLvrBp is { } l ? Between(l, 1, 10_000, "The recycling max LVR") : null)
                    ?? (rc.RateBasisPoints is { } rr ? Between(rr, 0, 10_000, "The investment split rate") : null)
                    ?? Between(rc.YieldBp, 0, 10_000, "The income yield")
                    ?? Between(rc.GrowthBp, -2_000, 2_000, "The portfolio growth")
                    ?? Between(rc.TaxBp, 0, 6_000, "The tax rate");
                if (words is not null) return words;
                recycling = rc;
            }
        }

        // The term.
        var ppy = PeriodsPerYear(i.Frequency);
        var annuities = new AnnuityTable(ppy);
        int periods;
        long minimum;
        if (i.TermMonths is { } months)
        {
            periods = (months * ppy + 11) / 12;
            minimum = annuities.Annuity(i.BalanceCents, i.RateBasisPoints, periods);
        }
        else
        {
            minimum = i.MinimumCents!.Value;
            int lo = 1, hi = 50 * ppy;
            if (annuities.Annuity(i.BalanceCents, i.RateBasisPoints, hi) > minimum)
                return $"At {RateWords(i.RateBasisPoints)} a repayment of {MoneyWords(minimum)} a {PeriodWords(i.Frequency)} never pays off {MoneyWords(i.BalanceCents)}.";
            while (lo < hi)
            {
                var mid = (lo + hi) / 2;
                if (annuities.Annuity(i.BalanceCents, i.RateBasisPoints, mid) <= minimum) hi = mid;
                else lo = mid + 1;
            }
            periods = lo;
        }

        var anchor = i.FirstRepayment is null ? i.StartDate : first;
        var anchorOffset = i.FirstRepayment is null ? 1 : 0;
        var end = RepaymentDate(anchor, i.Frequency, periods - 1 + anchorOffset);
        if (end.AddMonths(120) > MaxDate) return $"The start date is too late: the projection would run past {DateWords(MaxDate)}.";

        var ignored = new List<(LoanSimulationIgnored Item, int Order)>();
        ignored.AddRange(lumps.Where(e => e.Date <= i.StartDate).Select(e => (new LoanSimulationIgnored("lumpSum", e.Date), 0)));
        ignored.AddRange(redraws.Where(e => e.Date <= i.StartDate).Select(e => (new LoanSimulationIgnored("redraw", e.Date), 1)));
        ignored.AddRange(rates.Where(e => e.Date <= i.StartDate).Select(e => (new LoanSimulationIgnored("rateChange", e.Date), 2)));

        plan = new SimulationPlan
        {
            Balance = i.BalanceCents,
            Rate = i.RateBasisPoints,
            Frequency = i.Frequency,
            PeriodsPerYear = ppy,
            Start = i.StartDate,
            First = first,
            Anchor = anchor,
            AnchorOffset = anchorOffset,
            Periods = periods,
            End = end,
            Stop = end.AddMonths(120),
            Minimum = minimum,
            Offset = i.OffsetCents,
            OffsetMonthly = i.OffsetMonthlyCents,
            Repayment = i.RepaymentCents,
            Rates = rates.Where(e => e.Date > i.StartDate).OrderBy(e => e.Date).Select(e => (e.Date, e.RateBasisPoints)).ToArray(),
            Lumps = Merged(lumps, i.StartDate),
            Advanced = adv,
            RepaymentGrowth = adv ? i.RepaymentGrowthBp : 0,
            OffsetGrowth = adv ? i.OffsetGrowthBp : 0,
            Bonus = adv ? i.Bonus : null,
            Redraws = Merged(redraws, i.StartDate),
            Property = property,
            HeadroomMaxLvr = headroomLvr,
            HeadroomCents = headroomCents,
            HeadroomByDate = headroomBy,
            Recycling = recycling,
            Ignored = ignored.OrderBy(x => x.Item.Date).ThenBy(x => x.Order).Select(x => x.Item).ToList(),
            Annuities = annuities,
        };
        return null;
    }

    private static (DateOnly Date, long Cents)[] Merged(IReadOnlyList<LoanSimulationDatedAmount> entries, DateOnly start) =>
        entries.Where(e => e.Date > start).GroupBy(e => e.Date).OrderBy(g => g.Key).Select(g => (g.Key, g.Sum(e => e.Cents))).ToArray();

    private static string? Between(int value, int lo, int hi, string subject) =>
        value < lo || value > hi ? $"{subject} must be between {BoundWords(lo)} and {BoundWords(hi)}." : null;

    private static string? Positive(long cents, string subject) =>
        cents <= 0 ? $"{subject} must be more than $0.00." : cents > MaxCents ? TooMuch(subject) : null;

    private static string? NotBelowZero(long cents, string subject) =>
        cents < 0 ? $"{subject} cannot be below $0.00." : cents > MaxCents ? TooMuch(subject) : null;

    private static string TooMuch(string subject) => $"{subject} must be no more than {MoneyWords(MaxCents)}.";

    private static string? InBounds(DateOnly date, string subject) =>
        date < MinDate || date > MaxDate ? $"{subject} must be between {DateWords(MinDate)} and {DateWords(MaxDate)}." : null;

    private static string? Entries(int count, string what) => count > MaxEntries ? $"Enter at most {MaxEntries} {what}." : null;
}
