namespace Budgeting.Engine.BudgetMaths;

/// <summary>
/// The budget calculation of spec 2.4: per month and category, carry, allocated, activity, available and the
/// cash/credit split of any overspending, including the credit card model; per month, income, Unallocated and
/// FutureDraw. Pure and deterministic: the same inputs in any order give the same result.
/// </summary>
public static partial class BudgetCalculator
{
    /// <summary>
    /// The reserved key of the Uncategorised bucket. Uncategorised cash spending lands here and shows as cash
    /// overspending until it is categorised. No real category may use this id.
    /// </summary>
    public static readonly Guid UncategorisedId = Guid.Empty;

    /// <summary>
    /// Calculates the budget for every month from <paramref name="fromMonth"/> to <paramref name="toMonth"/>
    /// inclusive. Data outside the range still counts: months are worked through in order from the earliest data,
    /// and FutureDraw looks at every later month that has data.
    /// </summary>
    /// <param name="inputs">Accounts, categories, allocations and ledger entries.</param>
    /// <param name="fromMonth">First month to return.</param>
    /// <param name="toMonth">Last month to return.</param>
    /// <exception cref="ArgumentException">
    /// The range is invalid, or the inputs are: an unknown or duplicate id, income on a card, an allocation or entry
    /// on a category with line items, card spending on a payment category, a card without a card payment category,
    /// or a transfer between a card and a loan or tracking account.
    /// </exception>
    public static BudgetResult Calculate(BudgetInputs inputs, YearMonth fromMonth, YearMonth toMonth) =>
        Prepare(inputs).Calculate(fromMonth, toMonth);

    /// <summary>
    /// The first and last months with data: an allocation, or an entry with a budget effect (owner, 3 December 2026). A
    /// row with no effect (loan interest, a tracking row, a transfer between cash accounts, a card's starting debt) never
    /// makes a month a data month, so it never moves an earlier month's Unallocated. Both null when there is none.
    /// </summary>
    /// <exception cref="ArgumentException">The inputs are invalid, as for <see cref="Calculate"/>.</exception>
    /// <remarks>A caller that also calculates uses <see cref="Prepare"/>, so every entry is classified once.</remarks>
    public static (YearMonth? First, YearMonth? Last) DataMonths(BudgetInputs inputs) => Prepare(inputs).DataMonths;

    /// <summary>
    /// Checks the inputs and classifies every entry once, for <see cref="PreparedBudget.DataMonths"/> and any number of
    /// <see cref="PreparedBudget.Calculate"/> calls: the same figures as <see cref="DataMonths(BudgetInputs)"/> and
    /// <see cref="Calculate"/>, which call it.
    /// </summary>
    /// <exception cref="ArgumentException">The inputs are invalid, as for <see cref="Calculate"/>.</exception>
    public static PreparedBudget Prepare(BudgetInputs inputs)
    {
        var model = BudgetModel.Create(inputs);
        var allocations = SumAllocations(inputs.Allocations, model);
        var activity = ClassifyEntries(inputs.Entries, model);
        var dataMonths = new SortedSet<YearMonth>(allocations.Keys.Select(k => k.Month).Concat(activity.Keys));
        return new PreparedBudget(model, allocations, activity, dataMonths, () => inputs.Entries);
    }

    /// <summary>
    /// A budget's inputs checked and classified once (<see cref="Prepare"/>): its data months, and the calculation over any
    /// range. Its inputs and data months never change after it is made (only the cost tests' count of months worked out rises),
    /// so one preparation serves every calculation of a request.
    /// </summary>
    public sealed class PreparedBudget
    {
        private readonly BudgetModel _model;
        private readonly Dictionary<(YearMonth Month, Guid CategoryId), Money> _allocations;
        private readonly Dictionary<YearMonth, MonthActivity> _activity;
        private readonly SortedSet<YearMonth> _dataMonths;

        // The entries, for a need by a date's activity before its half-way date (SPEC 2.2): read only when one asks, so a budget
        // with no such need pays nothing for dates.
        private readonly Func<IReadOnlyList<LedgerEntry>> _entries;
        private Dictionary<YearMonth, List<(DateOnly Date, EntryEffect Effect)>>? _datedByMonth;
        private Dictionary<(Guid, DateOnly), Money>? _datedRead;

        internal PreparedBudget(BudgetModel model, Dictionary<(YearMonth, Guid), Money> allocations, Dictionary<YearMonth, MonthActivity> activity, SortedSet<YearMonth> dataMonths,
            Func<IReadOnlyList<LedgerEntry>> entries)
        {
            (_model, _allocations, _activity, _dataMonths, _entries) = (model, allocations, activity, dataMonths, entries);
            DataMonths = dataMonths.Count == 0 ? (null, null) : (dataMonths.Min, dataMonths.Max);
        }

        /// <summary>The first and last months with data, as <see cref="BudgetCalculator.DataMonths(BudgetInputs)"/> gives them.</summary>
        public (YearMonth? First, YearMonth? Last) DataMonths { get; }

        // For the trials of moving allocations with a category change (MoveTrials), which work month by month.
        internal BudgetModel Model => _model;
        internal IReadOnlyDictionary<(YearMonth Month, Guid CategoryId), Money> Allocations => _allocations;
        internal MonthActivity ActivityIn(YearMonth month) => _activity.GetValueOrDefault(month) ?? new MonthActivity();
        internal bool HasActivityIn(YearMonth month) => _activity.ContainsKey(month);
        internal SortedSet<YearMonth> DataMonthSet => _dataMonths;

        /// <summary>
        /// Calculates the budget for every month from <paramref name="fromMonth"/> to <paramref name="toMonth"/> inclusive,
        /// as <see cref="BudgetCalculator.Calculate"/> describes: data outside the range still counts, months are worked
        /// through in order from the earliest data, and FutureDraw looks at every later month that has data. A stretch of
        /// months with no data is worked out once (<see cref="Stretches"/>) and its months share one list of rows, so the cost
        /// follows the data months, never how far away the range or a far-dated row lies; the range only selects months.
        /// </summary>
        /// <exception cref="ArgumentException">The range is invalid.</exception>
        public BudgetResult Calculate(YearMonth fromMonth, YearMonth toMonth)
        {
            if (fromMonth == default) throw new ArgumentException("No first month given.", nameof(fromMonth));
            if (toMonth == default) throw new ArgumentException("No last month given.", nameof(toMonth));
            if (fromMonth > toMonth) throw new ArgumentException($"Month range {fromMonth} to {toMonth} is backwards.");

            var dataMonths = _dataMonths;
            var first = dataMonths.Count == 0 ? fromMonth : (fromMonth < dataMonths.Min ? fromMonth : dataMonths.Min);
            var last = dataMonths.Count == 0 ? toMonth : (toMonth > dataMonths.Max ? toMonth : dataMonths.Max);
            var stretches = Stretches(first, last, dataMonths);

            // One row per category per stretch: a stretch of empty months is worked out once, at its first month.
            var categoryMonths = new List<IReadOnlyList<CategoryMonth>>(stretches.Count);
            var availableAtEndOfPreviousMonth = new Dictionary<Guid, Money>();
            foreach (var (start, _) in stretches)
            {
                var rows = CalculateMonth(
                    _model,
                    start,
                    _activity.GetValueOrDefault(start) ?? new MonthActivity(),
                    _allocations,
                    availableAtEndOfPreviousMonth);
                MonthsWorked++;
                categoryMonths.Add(rows);
                availableAtEndOfPreviousMonth = rows.ToDictionary(r => r.CategoryId, r => r.Available);
            }

            var totals = stretches.Select((stretch, i) => new MonthTotals(
                stretch.Start,
                _activity.GetValueOrDefault(stretch.Start)?.Income ?? Money.Zero,
                Sum(categoryMonths[i], r => r.Allocated),
                Sum(categoryMonths[i], r => r.CashOverspent))).ToList();
            // Each stretch counts once: its months after the first add nothing and are not data months, so they change no sum.
            var unallocated = CalculateUnallocated(totals, dataMonths);

            var blocks = new List<MonthList.Block>();
            var index = 0;
            for (var i = 0; i < stretches.Count; i++)
            {
                var (start, length) = stretches[i];
                var end = start.AddMonths(length - 1);
                if (end < fromMonth || start > toMonth) continue;
                var shownFrom = start < fromMonth ? fromMonth : start;
                var shownTo = end > toMonth ? toMonth : end;
                blocks.Add(new MonthList.Block(index, shownTo - shownFrom + 1, new BudgetMonth(
                    shownFrom,
                    totals[i].Income,
                    totals[i].Allocated,
                    totals[i].CashOverspent,
                    unallocated[i].Unallocated,
                    unallocated[i].FutureDraw,
                    categoryMonths[i])));
                index += shownTo - shownFrom + 1;
            }
            return new BudgetResult(new MonthList(blocks)) { Prepared = this };
        }

        /// <summary>
        /// The category's activity (cash, credit and payment, 2.4) from entries dated in <paramref name="day"/>'s month before that
        /// day: what a need by a date's half-way date reads (SPEC 2.2). Zero for a month with no data. Money moved into a payment
        /// category is undated and not in it.
        /// </summary>
        internal Money ActivityBefore(Guid categoryId, DateOnly day)
        {
            var month = YearMonth.From(day);
            if (!_activity.ContainsKey(month)) return Money.Zero;
            _datedRead ??= new Dictionary<(Guid, DateOnly), Money>();
            if (_datedRead.TryGetValue((categoryId, day), out var known)) return known;
            if (_datedByMonth is null)
            {
                // Classified once, the first time any need asks, exactly as the preparation classified them.
                _datedByMonth = new Dictionary<YearMonth, List<(DateOnly, EntryEffect)>>();
                var entries = _entries();
                var lone = TransferPairs.LoneFlags(entries);
                for (var i = 0; i < entries.Count; i++)
                {
                    var effect = EntryEffects.Classify(entries[i], _model, lone[i]);
                    if (effect.Kind is not (EffectKind.CashActivity or EffectKind.CreditActivity or EffectKind.PaymentActivity)) continue;
                    var key = YearMonth.From(entries[i].Date);
                    if (!_datedByMonth.TryGetValue(key, out var list)) _datedByMonth[key] = list = new List<(DateOnly, EntryEffect)>();
                    list.Add((entries[i].Date, effect));
                }
            }
            var total = Money.Zero;
            if (_datedByMonth.TryGetValue(month, out var dated))
                foreach (var (date, effect) in dated)
                    if (date < day && effect.CategoryId == categoryId) total += effect.Amount;
            return _datedRead[(categoryId, day)] = total;
        }

        /// <summary>Whether any need has read dated activity from this preparation: the cost tests read it.</summary>
        internal bool DatedActivityRead => _datedByMonth is not null;

        /// <summary>How many months (a data month, or a stretch of empty months) this preparation has worked out: the cost tests read it.</summary>
        internal int MonthsWorked { get; private set; }
    }

    /// <summary>
    /// A budget prepared once without some entries and allocations, for many preparations that each add their own (moving
    /// allocations with a category change, <see cref="CategoryChangeMoves"/>): the base's entries are classified once. Each
    /// <see cref="With"/> gives exactly what <see cref="Prepare"/> gives for the base plus what it adds, net allocations of zero
    /// dropped (as a stored zero allocation is no row). Where an added entry shares a transfer pair id with a base entry, its
    /// pairing could change the base's, so that preparation classifies everything again.
    /// </summary>
    internal sealed class Partial
    {
        private readonly BudgetInputs _base;
        private readonly BudgetModel _model;
        private readonly Dictionary<YearMonth, MonthActivity> _activity;
        private readonly HashSet<Guid> _basePairIds;

        /// <param name="baseInputs">Accounts, categories, and the entries and allocations every preparation shares.</param>
        /// <param name="mayAdd">Every entry a preparation may add, checked against the model once.</param>
        internal Partial(BudgetInputs baseInputs, IEnumerable<LedgerEntry> mayAdd)
        {
            _base = baseInputs;
            _model = BudgetModel.Create(baseInputs with { Allocations = [], Entries = baseInputs.Entries.Concat(mayAdd).ToList() });
            _activity = ClassifyEntries(baseInputs.Entries, _model);
            _basePairIds = baseInputs.Entries.Select(e => e.TransferPairId).OfType<Guid>().ToHashSet();
        }

        internal PreparedBudget With(IReadOnlyList<LedgerEntry> entries, IReadOnlyList<Allocation> allocations)
        {
            var net = new Dictionary<(YearMonth, Guid), Money>();
            foreach (var a in _base.Allocations.Concat(allocations))
            {
                _model.CheckAllocation(a);
                net[(a.Month, a.CategoryId)] = net.GetValueOrDefault((a.Month, a.CategoryId)) + a.Amount;
            }
            foreach (var zero in net.Where(x => x.Value.IsZero).Select(x => x.Key).ToList()) net.Remove(zero);

            Dictionary<YearMonth, MonthActivity> activity;
            if (entries.Any(e => e.TransferPairId is Guid pair && _basePairIds.Contains(pair)))
                activity = ClassifyEntries(_base.Entries.Concat(entries).ToList(), _model);
            else
            {
                activity = _activity.ToDictionary(x => x.Key, x => x.Value.Clone());
                var lone = TransferPairs.LoneFlags(entries);
                for (var i = 0; i < entries.Count; i++)
                {
                    var effect = EntryEffects.Classify(entries[i], _model, lone[i]);
                    if (effect.Kind == EffectKind.None) continue;
                    var month = YearMonth.From(entries[i].Date);
                    if (!activity.TryGetValue(month, out var sums)) activity[month] = sums = new MonthActivity();
                    sums.Add(effect);
                }
            }
            var dataMonths = new SortedSet<YearMonth>(net.Keys.Select(k => k.Item1).Concat(activity.Keys));
            var baseEntries = _base.Entries;
            return new PreparedBudget(_model, net, activity, dataMonths, () => baseEntries.Concat(entries).ToList());
        }
    }

    // ---- Inputs into per-month sums -------------------------------------------------------------------------

    /// <summary>
    /// Each month and category's allocations added up. A sum of zero is no allocation (a stored zero row, which imports before
    /// December 2026 wrote, or rows that cancel out): it is dropped, so it makes no data month, as <see cref="Partial"/> drops one.
    /// </summary>
    private static Dictionary<(YearMonth Month, Guid CategoryId), Money> SumAllocations(
        IReadOnlyList<Allocation> allocations, BudgetModel model)
    {
        var sums = new Dictionary<(YearMonth, Guid), Money>();
        foreach (var allocation in allocations)
        {
            model.CheckAllocation(allocation);
            var key = (allocation.Month, allocation.CategoryId);
            sums[key] = sums.GetValueOrDefault(key) + allocation.Amount;
        }
        foreach (var zero in sums.Where(x => x.Value.IsZero).Select(x => x.Key).ToList()) sums.Remove(zero);
        return sums;
    }

    /// <summary>
    /// Applies the effect table to every entry and sums the effects by month. Only a month with an entry that has an effect
    /// gets a key, so the keys are the entries' data months.
    /// </summary>
    private static Dictionary<YearMonth, MonthActivity> ClassifyEntries(IReadOnlyList<LedgerEntry> entries, BudgetModel model)
    {
        var byMonth = new Dictionary<YearMonth, MonthActivity>();
        var lone = TransferPairs.LoneFlags(entries);
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var effect = EntryEffects.Classify(entry, model, lone[i]);
            if (effect.Kind == EffectKind.None) continue;
            var month = YearMonth.From(entry.Date);
            if (!byMonth.TryGetValue(month, out var sums)) byMonth[month] = sums = new MonthActivity();
            sums.Add(effect);
        }
        return byMonth;
    }

    // ---- One month of categories (spec 2.4 steps 1 to 4) ----------------------------------------------------

    private static IReadOnlyList<CategoryMonth> CalculateMonth(
        BudgetModel model,
        YearMonth month,
        MonthActivity activity,
        IReadOnlyDictionary<(YearMonth, Guid), Money> allocations,
        Dictionary<Guid, Money> previousAvailable)
    {
        var rows = new List<CategoryMonth>();
        var movedIntoPaymentCategory = new Dictionary<Guid, Money>();

        // Spending categories first: their card spending decides what moves into the payment categories.
        foreach (var id in model.SpendingCategoryIds)
        {
            var carry = Step1Carry(previousAvailable.GetValueOrDefault(id));
            var allocated = allocations.GetValueOrDefault((month, id));
            var cashActivity = activity.Cash.GetValueOrDefault(id);
            var spendByCard = activity.CardSpendInAscendingCardOrder(id);
            var creditActivity = -Sum(spendByCard, s => s.Spend);

            var available = Step2Available(carry, allocated, cashActivity + creditActivity);
            var (cashOverspent, creditOverspent) = Step3SplitOverspending(available, creditActivity);
            var moves = Step4MovesToPaymentCategories(spendByCard, creditOverspent);

            foreach (var (cardId, moved) in moves)
            {
                var paymentCategory = model.PaymentCategoryOf(cardId);
                movedIntoPaymentCategory[paymentCategory] = movedIntoPaymentCategory.GetValueOrDefault(paymentCategory) + moved;
            }

            rows.Add(new CategoryMonth(
                id, carry, allocated, cashActivity + creditActivity, available, cashOverspent, creditOverspent,
                MovedToPayments: Sum(moves, m => m.Moved), MovedFromCategories: Money.Zero));
        }

        // Payment categories: available = carry + allocated + moved in + payment activity (+ any cash activity,
        // such as a loan repayment categorised to the loan's payment category). There is no card spending in a
        // payment category, so any overspending is all cash overspending.
        foreach (var id in model.PaymentCategoryIds)
        {
            var carry = Step1Carry(previousAvailable.GetValueOrDefault(id));
            var allocated = allocations.GetValueOrDefault((month, id));
            var movedIn = movedIntoPaymentCategory.GetValueOrDefault(id);
            var activityTotal = activity.Cash.GetValueOrDefault(id) + movedIn + activity.Payment.GetValueOrDefault(id);

            var available = Step2Available(carry, allocated, activityTotal);
            var (cashOverspent, creditOverspent) = Step3SplitOverspending(available, creditActivity: Money.Zero);

            rows.Add(new CategoryMonth(
                id, carry, allocated, activityTotal, available, cashOverspent, creditOverspent,
                MovedToPayments: Money.Zero, MovedFromCategories: movedIn));
        }

        rows.Sort((a, b) => a.CategoryId.CompareTo(b.CategoryId));
        return rows;
    }

    /// <summary>Step 1: <c>carry = max(0, available(m-1))</c>. A negative balance never carries.</summary>
    private static Money Step1Carry(Money previousAvailable) => previousAvailable.ClampToZero();

    /// <summary>Step 2: <c>available = carry + allocated + activity</c>.</summary>
    private static Money Step2Available(Money carry, Money allocated, Money activity) => carry + allocated + activity;

    /// <summary>
    /// Step 3: <c>overspent = max(0, -available)</c>; <c>creditSpend = max(0, -creditActivity)</c>;
    /// <c>creditOverspent = min(overspent, creditSpend)</c>; <c>cashOverspent = overspent - creditOverspent</c>.
    /// </summary>
    private static (Money CashOverspent, Money CreditOverspent) Step3SplitOverspending(Money available, Money creditActivity)
    {
        var overspent = (-available).ClampToZero();
        var creditSpend = (-creditActivity).ClampToZero();
        var creditOverspent = Money.Min(overspent, creditSpend);
        return (overspent - creditOverspent, creditOverspent);
    }

    /// <summary>
    /// Step 4: each card moves its spend in the category to its payment category, less its share of
    /// <paramref name="creditOverspent"/>. The unfunded part is taken from cards with positive spend in ascending
    /// account-id order, never more than that card's spend. A card with net refunds is given no share and takes
    /// the whole refund back out of its payment category (the take-back is deliberately uncapped).
    /// </summary>
    private static IReadOnlyList<(Guid CardId, Money Moved)> Step4MovesToPaymentCategories(
        IReadOnlyList<(Guid CardId, Money Spend)> spendByCardAscending, Money creditOverspent)
    {
        var unfundedLeft = creditOverspent;
        var moves = new List<(Guid, Money)>();
        foreach (var (cardId, spend) in spendByCardAscending)
        {
            if (spend.IsPositive)
            {
                var share = Money.Min(unfundedLeft, spend);
                unfundedLeft -= share;
                moves.Add((cardId, spend - share));
            }
            else
            {
                moves.Add((cardId, spend));
            }
        }

        // Credit overspending never exceeds net card spend, which never exceeds the sum of positive spends, and every Money
        // operator is checked (an overflow throws before this step), so this cannot happen: if it does it is an engine bug,
        // which callers leave to the error path rather than word as stored data.
        if (!unfundedLeft.IsZero)
            throw new InvalidOperationException("Credit overspending could not be shared among the cards: this is an engine bug.");
        return moves;
    }

    // ---- Unallocated and FutureDraw ---------------------------------------------------------------------------

    /// <summary>
    /// <c>Unallocated(m) = I(&lt;=m) - A(&lt;=m) - O(&lt;m) - FutureDraw(m)</c>, where
    /// <c>FutureDraw(m) = max(0, max over data months n &gt; m of [A(m+1..n) + O(m+1..n-1) - I(m+1..n)])</c>.
    /// Overspending in month m itself is not in FutureDraw(m); it reduces Unallocated from the next month.
    /// </summary>
    /// <remarks>
    /// One pass forward and one back. With running totals <c>D(k) = A(&lt;=k) + O(&lt;k) - I(&lt;=k)</c>, the bracket for
    /// months m and n is <c>D(n) - D(m) - O(m)</c>, so FutureDraw(m) = max(0, (the highest D(n) over data months n &gt; m)
    /// - D(m) - O(m)): the same figure as summing each range, without walking every later month for each month, so a
    /// far-future data month costs one step per month, not one per pair of months.
    /// </remarks>
    private static (Money Unallocated, Money FutureDraw)[] CalculateUnallocated(
        IReadOnlyList<MonthTotals> months, ISet<YearMonth> dataMonths)
    {
        var held = new Money[months.Count];    // I(<=m) - A(<=m) - O(<m)
        var running = new Money[months.Count]; // D(m)
        var incomeSoFar = Money.Zero;
        var allocatedSoFar = Money.Zero;
        var overspentBefore = Money.Zero;
        for (var i = 0; i < months.Count; i++)
        {
            incomeSoFar += months[i].Income;
            allocatedSoFar += months[i].Allocated;
            held[i] = incomeSoFar - allocatedSoFar - overspentBefore;
            running[i] = allocatedSoFar + overspentBefore - incomeSoFar;
            overspentBefore += months[i].CashOverspent;
        }

        var result = new (Money, Money)[months.Count];
        Money? highestLater = null; // the highest D(n) over data months after month i
        for (var i = months.Count - 1; i >= 0; i--)
        {
            var futureDraw = highestLater is { } high ? Money.Max(Money.Zero, high - running[i] - months[i].CashOverspent) : Money.Zero;
            result[i] = (held[i] - futureDraw, futureDraw);
            if (dataMonths.Contains(months[i].Month) && (highestLater is not { } known || running[i] > known)) highestLater = running[i];
        }
        return result;
    }

    // ---- Small helpers ----------------------------------------------------------------------------------------

    /// <summary>
    /// The months from <paramref name="first"/> to <paramref name="last"/> as stretches: each data month alone, and each run of
    /// months between them with no data as one stretch. Every month of an empty stretch has the same figures as its first: with
    /// nothing allocated or spent, a category's Available is its carry, never below zero, so the next month carries exactly it
    /// (spec 2.4 step 1), and income, allocations and overspending are all zero. Working a stretch out once makes the cost
    /// follow the data months, never the distance between them or to the month asked for.
    /// </summary>
    private static List<(YearMonth Start, int Length)> Stretches(YearMonth first, YearMonth last, SortedSet<YearMonth> dataMonths)
    {
        var stretches = new List<(YearMonth, int)>();
        var next = first; // the first month not yet in a stretch
        var done = false;
        foreach (var month in dataMonths) // every data month lies between first and last
        {
            if (month > next) stretches.Add((next, month - next));
            stretches.Add((month, 1));
            if (month == last)
            {
                done = true; // stop before Next, which would throw past December 9999
                break;
            }
            next = month.Next;
        }
        if (!done) stretches.Add((next, last - next + 1));
        return stretches;
    }

    private static Money Sum<T>(IEnumerable<T> items, Func<T, Money> selector) =>
        items.Aggregate(Money.Zero, (sum, item) => sum + selector(item));

    private sealed record MonthTotals(YearMonth Month, Money Income, Money Allocated, Money CashOverspent);

    /// <summary>One month's entry effects, summed.</summary>
    internal sealed class MonthActivity
    {
        public Money Income { get; private set; }
        public Dictionary<Guid, Money> Cash { get; } = new();
        public Dictionary<Guid, Money> Payment { get; } = new();
        private readonly Dictionary<Guid, Dictionary<Guid, Money>> _creditByCategoryThenCard = new();

        public void Add(EntryEffect effect)
        {
            switch (effect.Kind)
            {
                case EffectKind.Income:
                    Income += effect.Amount;
                    break;
                case EffectKind.CashActivity:
                    Cash[effect.CategoryId] = Cash.GetValueOrDefault(effect.CategoryId) + effect.Amount;
                    break;
                case EffectKind.PaymentActivity:
                    Payment[effect.CategoryId] = Payment.GetValueOrDefault(effect.CategoryId) + effect.Amount;
                    break;
                case EffectKind.CreditActivity:
                    if (!_creditByCategoryThenCard.TryGetValue(effect.CategoryId, out var byCard))
                        _creditByCategoryThenCard[effect.CategoryId] = byCard = new Dictionary<Guid, Money>();
                    byCard[effect.CardId] = byCard.GetValueOrDefault(effect.CardId) + effect.Amount;
                    break;
            }
        }

        /// <summary>A copy that adding to never changes this one.</summary>
        public MonthActivity Clone()
        {
            var copy = new MonthActivity { Income = Income };
            foreach (var (k, v) in Cash) copy.Cash[k] = v;
            foreach (var (k, v) in Payment) copy.Payment[k] = v;
            foreach (var (category, byCard) in _creditByCategoryThenCard) copy._creditByCategoryThenCard[category] = new Dictionary<Guid, Money>(byCard);
            return copy;
        }

        /// <summary>Each card's spend in the category (spending positive, refunds negative), ascending by card id.</summary>
        public IReadOnlyList<(Guid CardId, Money Spend)> CardSpendInAscendingCardOrder(Guid categoryId) =>
            _creditByCategoryThenCard.TryGetValue(categoryId, out var byCard)
                ? byCard.OrderBy(kv => kv.Key).Select(kv => (kv.Key, -kv.Value)).ToList()
                : Array.Empty<(Guid, Money)>();
    }
}
