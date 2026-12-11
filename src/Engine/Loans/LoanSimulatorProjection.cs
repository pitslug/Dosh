namespace Budgeting.Engine.Loans;

/// <summary>A projection's state at the start, on a repayment date, or at the end.</summary>
internal readonly record struct ProjectionPoint(
    DateOnly Date,
    bool IsRepayment,
    long Balance,
    long Offset,
    long InterestToDate,
    long PaidToDate,
    long Property,
    long Split,
    long Portfolio,
    long RecycledToDate);

/// <summary>One financial year's sums and its state at the end of 30 June (or at the end of the projection).</summary>
internal readonly record struct ProjectionYear(int Fy, long Repaid, long Interest, ProjectionPoint Close);

/// <summary>
/// One projection, day by day (SPEC 4.27 "The sums"). Minimum only pays the minimum with no offset, lump sums, redraws,
/// bonus or growth; your strategy counts everything; recycling and a held-back amount are switches of their own.
/// </summary>
internal sealed class Projection
{
    private readonly SimulationPlan _p;
    private readonly bool _strategy;
    private readonly LoanSimulationRecycling? _recycling;
    private readonly long _reserve;

    public List<ProjectionPoint> Points { get; } = [];
    public List<ProjectionYear> Years { get; } = [];
    public DateOnly? PaidOff { get; private set; }
    public DateOnly? EffectivelyPaidOff { get; private set; }
    public long TotalInterest { get; private set; }
    public long TotalPaid { get; private set; }
    public long Income { get; private set; }
    public long SplitInterest { get; private set; }
    public long Refunds { get; private set; }
    public long TaxPaid { get; private set; }
    public long OutOfPocket { get; private set; }
    public long Recycled { get; private set; }
    public bool HasProperty => _p.Property is not null;
    public ProjectionPoint Last => Points[^1];
    /// <summary>The paid-off date, or the date the projection stopped.</summary>
    public DateOnly EndDate => PaidOff ?? Last.Date;

    // State.
    private long _balance, _offset, _minimum, _split;
    private int _rate;
    private long? _target;
    private long _offsetMoney;
    private long _propertyBase;
    private DateOnly _lastAnniversary;
    // The portfolio: its base at the last anniversary, what was bought since, and those purchases x days held.
    private long _portfolioBase, _boughtThisYear;
    private Int128 _boughtDays;
    private long _aboveYear, _aboveSoFar, _incomeYear, _splitInterestYear;

    private Projection(SimulationPlan plan, bool strategy, bool recycle, long reserve)
    {
        _p = plan;
        _strategy = strategy;
        _recycling = strategy && recycle ? plan.Recycling : null;
        _reserve = reserve;
    }

    public static Projection MinimumOnly(SimulationPlan plan) => Run(new Projection(plan, false, false, 0));

    public static Projection Strategy(SimulationPlan plan, bool recycle, long reserve = 0) =>
        Run(new Projection(plan, true, recycle, reserve));

    private static Projection Run(Projection projection)
    {
        projection.Go();
        return projection;
    }

    public long PropertyValue(DateOnly day) =>
        _p.Property is { } p ? Guard(_propertyBase + LoanSimulator.Ratio(_propertyBase, (long)p.GrowthBp * (day.DayNumber - _lastAnniversary.DayNumber), LoanSimulator.DayDivisor)) : 0;

    private long PortfolioValue(DateOnly day)
    {
        if (_recycling is null) return 0;
        var held = (Int128)_portfolioBase * (day.DayNumber - _lastAnniversary.DayNumber) + _boughtDays;
        return Guard(_portfolioBase + _boughtThisYear + LoanSimulator.RoundDiv(held * _recycling.GrowthBp, LoanSimulator.DayDivisor));
    }

    private static long Guard(long cents) => LoanSimulator.Guard(cents);

    private void Go()
    {
        var p = _p;
        var adv = p.Advanced && _strategy;
        _balance = p.Balance;
        _offset = _strategy ? p.Offset : 0;
        _offsetMoney = _strategy ? p.OffsetMonthly : 0;
        _rate = p.Rate;
        _minimum = p.Minimum;
        _target = _strategy ? p.Repayment ?? (adv && p.RepaymentGrowth > 0 ? p.Minimum : null) : null;
        var repaymentGrowth = adv ? p.RepaymentGrowth : 0;
        var offsetGrowth = adv ? p.OffsetGrowth : 0;
        _propertyBase = p.Property?.ValueCents ?? 0;
        _lastAnniversary = p.Start;

        // The bonus: one dated on or before the start is paid from its first anniversary after it, grown once for each passed.
        var bonus = adv ? p.Bonus : null;
        long bonusCents = 0;
        var bonusIndex = 0;
        var nextBonus = DateOnly.MaxValue;
        if (bonus is not null)
        {
            bonusCents = bonus.Cents;
            nextBonus = bonus.FirstDate;
            while (nextBonus <= p.Start)
            {
                bonusIndex++;
                nextBonus = bonus.FirstDate.AddMonths(12 * bonusIndex);
                bonusCents = Guard(LoanSimulator.Ratio(bonusCents, 10_000 + bonus.GrowthBp, 10_000));
            }
        }

        var lumps = _strategy ? p.Lumps : [];
        var redraws = adv ? p.Redraws : [];
        long redrawsToCome = 0;
        foreach (var r in redraws) redrawsToCome += r.Cents;
        int rateAt = 0, lumpAt = 0, redrawAt = 0;

        var k = 0;
        var nextRepayment = p.First;
        var offsetIndex = 1;
        var nextOffsetMoney = p.Start.AddMonths(1);
        var anniversaryIndex = 1;
        var nextAnniversary = p.Start.AddMonths(12);
        var stepIndex = 1;
        var nextStep = p.Start.AddMonths(12);

        Int128 dayInterest = 0, dayIncome = 0, daySplitInterest = 0;
        long fyRepaid = 0, fyInterest = 0;
        var fyOpen = false;

        Points.Add(Point(p.Start, false));

        for (var day = p.Start.AddDays(1); day <= p.Stop; day = day.AddDays(1))
        {
            fyOpen = true;
            if (_recycling is not null) _boughtDays += _boughtThisYear;
            var reissue = false;

            // Rate changes.
            while (rateAt < p.Rates.Length && p.Rates[rateAt].Date == day)
            {
                _rate = p.Rates[rateAt++].Rate;
                reissue = true;
            }

            // The anniversary's growth.
            if (day == nextAnniversary)
            {
                if (_target is { } target && repaymentGrowth != 0) _target = Guard(LoanSimulator.Ratio(target, 10_000 + repaymentGrowth, 10_000));
                if (offsetGrowth != 0) _offsetMoney = Guard(LoanSimulator.Ratio(_offsetMoney, 10_000 + offsetGrowth, 10_000));
                if (p.Property is { } prop) _propertyBase = Guard(LoanSimulator.Ratio(_propertyBase, 10_000 + prop.GrowthBp, 10_000));
                if (_recycling is { } rec)
                {
                    _portfolioBase = Guard(LoanSimulator.Ratio(_portfolioBase, 10_000 + rec.GrowthBp, 10_000) + _boughtThisYear
                        + LoanSimulator.RoundDiv(_boughtDays * rec.GrowthBp, LoanSimulator.DayDivisor));
                    _boughtThisYear = 0;
                    _boughtDays = 0;
                }
                _lastAnniversary = day;
                nextAnniversary = p.Start.AddMonths(12 * ++anniversaryIndex);
            }

            // Lump sums.
            if (lumpAt < lumps.Length && lumps[lumpAt].Date == day)
            {
                var amount = Math.Min(lumps[lumpAt++].Cents, _balance);
                _balance -= amount;
                Repaid(amount, ref fyRepaid);
            }

            // The bonus.
            if (day == nextBonus)
            {
                if (bonus!.To == LoanSimulationBonusTo.Offset) _offset = Guard(_offset + bonusCents);
                else
                {
                    var amount = Math.Min(bonusCents, _balance);
                    _balance -= amount;
                    Repaid(amount, ref fyRepaid);
                }
                bonusCents = Guard(LoanSimulator.Ratio(bonusCents, 10_000 + bonus.GrowthBp, 10_000));
                nextBonus = bonus.FirstDate.AddMonths(12 * ++bonusIndex);
            }

            // Offset money.
            if (day == nextOffsetMoney)
            {
                if (_offsetMoney != 0) _offset = Guard(Math.Max(0, _offset + _offsetMoney));
                nextOffsetMoney = p.Start.AddMonths(++offsetIndex);
            }

            // Redraws.
            if (redrawAt < redraws.Length && redraws[redrawAt].Date == day)
            {
                var amount = redraws[redrawAt++].Cents;
                _balance = Guard(_balance + amount);
                redrawsToCome -= amount;
                reissue = true;
            }

            // The minimum re-issued over the repayment dates from the next one to the end date.
            if (reissue) _minimum = p.Annuities.Annuity(_balance, _rate, Math.Max(1, p.Periods - k));

            // The yearly recycling step, on the first repayment date on or after each anniversary.
            if (_recycling is not null && day == nextRepayment && day >= nextStep)
            {
                Step(_recycling, day, redrawsToCome);
                nextStep = p.Start.AddMonths(12 * ++stepIndex);
            }

            // The day's interest on the balance, offset and rate as they stand after the day's events.
            var owing = _balance - _offset;
            if (owing > 0) dayInterest += (Int128)owing * _rate;
            if (_recycling is { } rc)
            {
                dayIncome += (Int128)PortfolioValue(day) * rc.YieldBp;
                daySplitInterest += (Int128)_split * (rc.RateBasisPoints ?? _rate);
            }

            if (day == nextRepayment)
            {
                var interest = Guard(LoanSimulator.PeriodInterest(dayInterest));
                dayInterest = 0;
                _balance = Guard(_balance + interest);
                TotalInterest = Guard(TotalInterest + interest);
                fyInterest += interest;

                long net = 0;
                if (_recycling is not null)
                {
                    var income = Guard(LoanSimulator.PeriodInterest(dayIncome));
                    var splitInterest = Guard(LoanSimulator.PeriodInterest(daySplitInterest));
                    dayIncome = 0;
                    daySplitInterest = 0;
                    Income = Guard(Income + income);
                    SplitInterest = Guard(SplitInterest + splitInterest);
                    _incomeYear = Guard(_incomeYear + income);
                    _splitInterestYear = Guard(_splitInterestYear + splitInterest);
                    net = income - splitInterest;
                }

                // On the end date what is due is whatever is then owing, as a lender adjusts the final instalment; a
                // minimum of nothing (re-issued on a cleared balance) leaves what is still owing to be paid too.
                var due = day == p.End || _minimum == 0 ? Math.Max(_minimum, _balance) : _minimum;
                var want = _target is { } t ? Math.Max(t, due) : due;
                if (net < 0)
                {
                    var reduced = Math.Max(want + net, due);
                    OutOfPocket = Guard(OutOfPocket - net - (want - reduced));
                    want = reduced;
                }
                var pay = Math.Min(want, _balance);
                _balance -= pay;
                TotalPaid = Guard(TotalPaid + pay);
                fyRepaid += pay;
                if (pay > due) Above(pay - due);
                if (net > 0)
                {
                    var onto = Math.Min(net, _balance);
                    _balance -= onto;
                    Above(onto);
                }

                if (EffectivelyPaidOff is null && _balance > 0 && _offset >= _balance) EffectivelyPaidOff = day;
                Points.Add(Point(day, true));
                if (_balance == 0) PaidOff = day;
                k++;
                nextRepayment = LoanSimulator.RepaymentDate(p, k);
            }

            if (day.Month == 6 && day.Day == 30)
            {
                Years.Add(new ProjectionYear(day.Year, fyRepaid, fyInterest, Point(day, false)));
                fyRepaid = 0;
                fyInterest = 0;
                fyOpen = false;
            }

            if (PaidOff is not null) break;
        }

        if (PaidOff is null && Points[^1].Date != p.Stop) Points.Add(Point(p.Stop, false));
        if (fyOpen)
        {
            var d = Points[^1].Date;
            Years.Add(new ProjectionYear(d.Month >= 7 ? d.Year + 1 : d.Year, fyRepaid, fyInterest, Points[^1]));
        }
    }

    private void Repaid(long amount, ref long fyRepaid)
    {
        TotalPaid = Guard(TotalPaid + amount);
        fyRepaid += amount;
        Above(amount);
    }

    private void Above(long amount)
    {
        _aboveYear = Guard(_aboveYear + amount);
        _aboveSoFar = Guard(_aboveSoFar + amount);
    }

    /// <summary>
    /// The yearly step: the year's tax settled first (a refund onto the home loan, tax payable paid from elsewhere), then
    /// the share of the year's paydown above the minimum plus the fixed amount redrawn as a split and invested, capped
    /// under the max LVR (leaving room for redraws to come and any amount held back) and at all paydown above the minimum
    /// so far less all recycled so far.
    /// </summary>
    private void Step(LoanSimulationRecycling rec, DateOnly day, long redrawsToCome)
    {
        var tax = LoanSimulator.Ratio(_splitInterestYear - _incomeYear, rec.TaxBp, 10_000);
        _splitInterestYear = 0;
        _incomeYear = 0;
        if (tax > 0)
        {
            var refund = Math.Min(tax, _balance);
            _balance -= refund;
            Refunds = Guard(Refunds + refund);
            Above(refund);
        }
        else TaxPaid = Guard(TaxPaid - tax);

        var wanted = LoanSimulator.Ratio(_aboveYear, rec.ShareBp, 10_000) + rec.FixedYearCents;
        var lvrCap = LoanSimulator.Ratio(PropertyValue(day), rec.MaxLvrBp ?? LoanSimulator.DefaultMaxLvrBp, 10_000)
            - _balance - _split - redrawsToCome - _reserve;
        var amount = Math.Max(0, Math.Min(wanted, Math.Min(lvrCap, _aboveSoFar - Recycled)));
        _split = Guard(_split + amount);
        _boughtThisYear = Guard(_boughtThisYear + amount);
        Recycled = Guard(Recycled + amount);
        _aboveYear = 0;
    }

    private ProjectionPoint Point(DateOnly day, bool isRepayment) =>
        new(day, isRepayment, _balance, _offset, TotalInterest, TotalPaid, PropertyValue(day), _split, PortfolioValue(day), Recycled);
}
