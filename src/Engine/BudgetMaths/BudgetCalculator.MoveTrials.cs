namespace Budgeting.Engine.BudgetMaths;

public static partial class BudgetCalculator
{
    /// <summary>
    /// The one-at-a-time trials of moving allocations with a category change (<see cref="CategoryChangeMoves"/>), worked out month
    /// by month in one pass instead of two whole calculations per month tried. Each trial gives exactly the answer two whole
    /// calculations give: whether moving the allocations of the months kept so far and month m, with every change made, has the
    /// figures of every change made except those months' proposing rows, with nothing moved.
    /// <para>
    /// Why it holds. Call the moved run of the months kept so far (K) R: every month's Available in it equals the unchanged run of
    /// K's (keeping K proved it). Before month m the two runs of trial K + m have R's inputs, or the unchanged run of K's (an
    /// entry's effect depends only on entries of its own month, which the caller checks; otherwise it uses whole calculations), so
    /// both reach month m with R's Availables, and month m's rows are worked out from them. If an Available differs there, the
    /// trial fails. If none does, both carry the same Availables into month m + 1 and have the same inputs from there on, so every
    /// later row agrees and only Unallocated is left. With B the money held at month m less its cash overspending, a later month's
    /// Unallocated is B plus figures both runs share, so later months agree exactly when B does; a month up to m reads the later
    /// months only through the highest draw after m, which is the same in both runs once B agrees, so it agrees when its own
    /// figures do. A month up to m whose own figures differ while later months hold data is left to the whole calculations (the
    /// caller's); no proposal <see cref="CategoryChangeMoves.Propose"/> makes reaches it (a month kept holds what it held, or its
    /// Unallocated would differ). R is worked out as far as the next month tried, once, so the trials cost about one calculation
    /// between them.
    /// </para>
    /// </summary>
    internal sealed class MoveTrials
    {
        private readonly BudgetModel _model;
        private readonly PreparedBudget _after;
        private readonly PreparedBudget _before;
        private readonly IReadOnlyDictionary<YearMonth, Dictionary<Guid, Money>> _shifts;
        private readonly List<(YearMonth Start, int Length)> _stretches;
        private readonly Dictionary<YearMonth, int> _stretchOf = new();
        private readonly Guid[] _ids; // every category a month's rows hold, in their order (ascending id)
        private readonly Dictionary<YearMonth, Dictionary<Guid, Money>> _baseByMonth = new();
        private readonly bool[] _dataAfter; // whether each stretch is a data month with nothing moved
        private readonly int?[] _nextData;  // the first stretch after each that is a data month with nothing moved

        // R, the moved run of the months kept so far, worked out for the stretches before _known.
        private readonly Money[][] _available;
        private readonly Money[] _income;
        private readonly Money[] _allocated;
        private readonly Money[] _overspent;
        private readonly bool[] _data;
        private int _known;
        // Where the unchanged run of the months kept differs from R: those months themselves.
        private readonly Dictionary<int, Totals> _unchangedKept = new();

        /// <param name="after">Every change made and nothing moved (the moved run of no month).</param>
        /// <param name="before">Every change made except the proposing rows of every proposed month: read only in those months.</param>
        /// <param name="shifts">The moves proposed, by month.</param>
        internal MoveTrials(PreparedBudget after, PreparedBudget before, IReadOnlyDictionary<YearMonth, Dictionary<Guid, Money>> shifts)
        {
            (_model, _after, _before, _shifts) = (after.Model, after, before, shifts);
            // Every month any trial's run may hold data in stands alone; the months between have no data in any of them.
            var candidates = new SortedSet<YearMonth>(after.DataMonthSet.Concat(before.DataMonthSet).Concat(shifts.Keys));
            _stretches = Stretches(candidates.Min, candidates.Max, candidates);
            for (var i = 0; i < _stretches.Count; i++) _stretchOf[_stretches[i].Start] = i;
            _ids = _model.SpendingCategoryIds.Concat(_model.PaymentCategoryIds).OrderBy(id => id).ToArray();
            foreach (var ((month, category), amount) in after.Allocations)
            {
                if (!_baseByMonth.TryGetValue(month, out var byCategory)) _baseByMonth[month] = byCategory = new Dictionary<Guid, Money>();
                byCategory[category] = amount;
            }
            var n = _stretches.Count;
            _dataAfter = _stretches.Select(x => after.DataMonthSet.Contains(x.Start)).ToArray();
            _nextData = new int?[n];
            for (var t = n - 2; t >= 0; t--) _nextData[t] = _dataAfter[t + 1] ? t + 1 : _nextData[t + 1];
            (_available, _income, _allocated, _overspent, _data) = (new Money[n][], new Money[n], new Money[n], new Money[n], new bool[n]);
        }

        /// <summary>Months worked out for every category.</summary>
        internal int MonthsWorked { get; private set; }

        /// <summary>Trials left to the whole calculations.</summary>
        internal int WholeTrials { get; private set; }

        /// <summary>
        /// Tries month <paramref name="month"/> with the months kept so far; months are tried oldest first. True, and kept, when
        /// moving their allocations changes no figure; false, and nothing is moved for it, otherwise. <paramref name="whole"/>
        /// answers the same question by two whole calculations, for a trial these figures cannot settle.
        /// </summary>
        internal bool TryKeep(YearMonth month, Func<bool> whole)
        {
            var s = _stretchOf[month];
            WorkOutTo(s);
            var previous = AvailablesAt(s - 1);
            var movedAllocations = new Dictionary<(YearMonth, Guid), Money>();
            foreach (var (category, amount) in _baseByMonth.GetValueOrDefault(month) ?? new Dictionary<Guid, Money>()) movedAllocations[(month, category)] = amount;
            foreach (var (category, change) in _shifts[month])
                movedAllocations[(month, category)] = movedAllocations.GetValueOrDefault((month, category)) + change;
            var moved = CalculateMonth(_model, month, _after.ActivityIn(month), movedAllocations, previous);
            var unchanged = CalculateMonth(_model, month, _before.ActivityIn(month), _after.Allocations, previous);
            MonthsWorked += 2;

            var movedData = _after.HasActivityIn(month) || movedAllocations.Values.Any(v => !v.IsZero);
            var unchangedData = _before.HasActivityIn(month) || _baseByMonth.ContainsKey(month);
            var movedTotals = new Totals(_after.ActivityIn(month).Income, Sum(moved, r => r.Allocated), Sum(moved, r => r.CashOverspent), movedData);
            var unchangedTotals = new Totals(_before.ActivityIn(month).Income, Sum(unchanged, r => r.Allocated), Sum(unchanged, r => r.CashOverspent), unchangedData);

            var neutral = Enumerable.Range(0, _ids.Length).All(i => moved[i].Available == unchanged[i].Available)
                && (SameUnallocated(s, movedTotals, unchangedTotals) ?? WholeTrial(whole));
            if (neutral)
            {
                Store(s, moved, movedData);
                _unchangedKept[s] = unchangedTotals;
            }
            else
            {
                // Left out: its rows change and nothing moves for it, which is R with no move there.
                Store(s, CalculateMonth(_model, month, _after.ActivityIn(month), _after.Allocations, previous), _dataAfter[s]);
                MonthsWorked++;
            }
            _known = s + 1;
            return neutral;
        }

        private bool WholeTrial(Func<bool> whole)
        {
            WholeTrials++;
            return whole();
        }

        /// <summary>One month's income, allocations and cash overspending added up, and whether it is a data month.</summary>
        private readonly record struct Totals(Money Income, Money Allocated, Money Overspent, bool Data);

        /// <summary>
        /// Whether both runs of the trial at stretch <paramref name="s"/> have the same Unallocated in every month from the first
        /// month with data in either to the last, given that their Availables agree from month m on; null when that depends on the
        /// months after m.
        /// </summary>
        private bool? SameUnallocated(int s, Totals movedTotals, Totals unchangedTotals)
        {
            // Each run's months up to s: R's before it (the unchanged run's own in the months kept), then month m's. Held is
            // I(<=t) - A(<=t) - O(<t); the draw D(t) is minus held.
            var m = new (Money Held, Money Overspent, bool Data)[s + 1];
            var u = new (Money Held, Money Overspent, bool Data)[s + 1];
            Money heldM = Money.Zero, heldU = Money.Zero, overspentBeforeM = Money.Zero, overspentBeforeU = Money.Zero;
            for (var t = 0; t <= s; t++)
            {
                var tm = t < s ? new Totals(_income[t], _allocated[t], _overspent[t], _data[t]) : movedTotals;
                var tu = t < s ? (_unchangedKept.TryGetValue(t, out var kept) ? kept : tm) : unchangedTotals;
                heldM += tm.Income - tm.Allocated;
                heldU += tu.Income - tu.Allocated;
                m[t] = (heldM - overspentBeforeM, tm.Overspent, tm.Data);
                u[t] = (heldU - overspentBeforeU, tu.Overspent, tu.Data);
                overspentBeforeM += tm.Overspent;
                overspentBeforeU += tu.Overspent;
            }

            // The months compared: the first data month of either run to the last. After s both runs' data months are R's.
            int? first = null, last = null;
            for (var t = 0; t <= s; t++)
                if (m[t].Data || u[t].Data)
                {
                    first ??= t;
                    last = t;
                }
            var later = _nextData[s] is not null;
            if (later)
            {
                first ??= _nextData[s];
                var end = _stretches.Count - 1;
                while (!_dataAfter[end]) end--;
                last = end;
            }
            if (first is not { } from || last is not { } to) return true;

            // A month after s: B plus figures both runs share, less a FutureDraw both share. Equal exactly when B is.
            var bM = m[s].Held - m[s].Overspent;
            var bU = u[s].Held - u[s].Overspent;
            if (later && bM != bU) return false;

            // A month up to s reads its own figures, the highest draw over data months after it up to s, and the highest draw after
            // s, which is the same in both runs now (minus B plus a figure both share): it agrees when its own figures do.
            Money? midM = null, midU = null;
            var differ = new List<(Money HeldM, Money OverM, Money? MidM, Money HeldU, Money OverU, Money? MidU)>();
            for (var t = s; t >= from; t--)
            {
                if (t <= to && !(m[t].Held == u[t].Held && m[t].Overspent == u[t].Overspent && midM == midU))
                    differ.Add((m[t].Held, m[t].Overspent, midM, u[t].Held, u[t].Overspent, midU));
                if (m[t].Data && (midM is not { } a || -m[t].Held > a)) midM = -m[t].Held;
                if (u[t].Data && (midU is not { } b || -u[t].Held > b)) midU = -u[t].Held;
            }
            if (differ.Count == 0) return true;
            if (later) return null;
            return differ.All(x => Unallocated(x.HeldM, x.OverM, x.MidM) == Unallocated(x.HeldU, x.OverU, x.MidU));
        }

        /// <summary>Unallocated = held - FutureDraw, FutureDraw = max(0, highest later D - D - O) with D = -held (spec 2.4).</summary>
        private static Money Unallocated(Money held, Money overspent, Money? highestLater) =>
            highestLater is { } h ? held - Money.Max(Money.Zero, h + held - overspent) : held;

        /// <summary>Works R out for every stretch before <paramref name="end"/>, from where it stands, with nothing moved there.</summary>
        private void WorkOutTo(int end)
        {
            for (var t = _known; t < end; t++)
            {
                var start = _stretches[t].Start;
                Store(t, CalculateMonth(_model, start, _after.ActivityIn(start), _after.Allocations, AvailablesAt(t - 1)), _dataAfter[t]);
                MonthsWorked++;
            }
            if (end > _known) _known = end;
        }

        private Dictionary<Guid, Money> AvailablesAt(int t)
        {
            var available = new Dictionary<Guid, Money>();
            if (t >= 0)
                for (var i = 0; i < _ids.Length; i++) available[_ids[i]] = _available[t][i];
            return available;
        }

        private void Store(int t, IReadOnlyList<CategoryMonth> rows, bool data)
        {
            _available[t] = rows.Select(r => r.Available).ToArray();
            _income[t] = _after.ActivityIn(_stretches[t].Start).Income;
            _allocated[t] = Sum(rows, r => r.Allocated);
            _overspent[t] = Sum(rows, r => r.CashOverspent);
            _data[t] = data;
        }
    }
}
