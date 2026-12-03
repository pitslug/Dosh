namespace Budgeting.Engine.BudgetMaths;

/// <summary>
/// The budget calculation of spec 2.4: per month and category, carry, allocated, activity, available and the
/// cash/credit split of any overspending, including the credit card model; per month, income, Unallocated and
/// FutureDraw. Pure and deterministic: the same inputs in any order give the same result.
/// </summary>
public static class BudgetCalculator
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
    public static BudgetResult Calculate(BudgetInputs inputs, YearMonth fromMonth, YearMonth toMonth)
    {
        if (fromMonth == default) throw new ArgumentException("No first month given.", nameof(fromMonth));
        if (toMonth == default) throw new ArgumentException("No last month given.", nameof(toMonth));
        if (fromMonth > toMonth) throw new ArgumentException($"Month range {fromMonth} to {toMonth} is backwards.");

        var model = BudgetModel.Create(inputs);
        var allocations = SumAllocations(inputs.Allocations, model);
        var activity = ClassifyEntries(inputs.Entries, model);

        var dataMonths = new SortedSet<YearMonth>(allocations.Keys.Select(k => k.Month).Concat(activity.Keys));
        var first = dataMonths.Count == 0 ? fromMonth : (fromMonth < dataMonths.Min ? fromMonth : dataMonths.Min);
        var last = dataMonths.Count == 0 ? toMonth : (toMonth > dataMonths.Max ? toMonth : dataMonths.Max);
        var months = MonthsFrom(first, last);

        var categoryMonths = new List<IReadOnlyList<CategoryMonth>>();
        var availableAtEndOfPreviousMonth = new Dictionary<Guid, Money>();
        foreach (var month in months)
        {
            var rows = CalculateMonth(
                model,
                month,
                activity.GetValueOrDefault(month) ?? new MonthActivity(),
                allocations,
                availableAtEndOfPreviousMonth);
            categoryMonths.Add(rows);
            availableAtEndOfPreviousMonth = rows.ToDictionary(r => r.CategoryId, r => r.Available);
        }

        var totals = months.Select((month, i) => new MonthTotals(
            month,
            activity.GetValueOrDefault(month)?.Income ?? Money.Zero,
            Sum(categoryMonths[i], r => r.Allocated),
            Sum(categoryMonths[i], r => r.CashOverspent))).ToList();
        var unallocated = CalculateUnallocated(totals, dataMonths);

        var result = new List<BudgetMonth>();
        for (var i = 0; i < months.Count; i++)
        {
            if (months[i] < fromMonth || months[i] > toMonth) continue;
            result.Add(new BudgetMonth(
                months[i],
                totals[i].Income,
                totals[i].Allocated,
                totals[i].CashOverspent,
                unallocated[i].Unallocated,
                unallocated[i].FutureDraw,
                categoryMonths[i]));
        }
        return new BudgetResult(result);
    }

    /// <summary>
    /// The first and last months with data: an allocation, or an entry with a budget effect (owner, 3 December 2026). A
    /// row with no effect (loan interest, a tracking row, a transfer between cash accounts, a card's starting debt) never
    /// makes a month a data month, so it never moves an earlier month's Unallocated. Both null when there is none.
    /// </summary>
    /// <exception cref="ArgumentException">The inputs are invalid, as for <see cref="Calculate"/>.</exception>
    /// <remarks>It classifies every entry, as <see cref="Calculate"/> does again; a caller running both pays for that twice.</remarks>
    public static (YearMonth? First, YearMonth? Last) DataMonths(BudgetInputs inputs)
    {
        var model = BudgetModel.Create(inputs);
        var months = SumAllocations(inputs.Allocations, model).Keys.Select(k => k.Month)
            .Concat(ClassifyEntries(inputs.Entries, model).Keys).ToList();
        return months.Count == 0 ? (null, null) : (months.Min(), months.Max());
    }

    // ---- Inputs into per-month sums -------------------------------------------------------------------------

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
        return sums;
    }

    /// <summary>
    /// Applies the effect table to every entry and sums the effects by month. Only a month with an entry that has an effect
    /// gets a key, so the keys are the entries' data months.
    /// </summary>
    private static Dictionary<YearMonth, MonthActivity> ClassifyEntries(IReadOnlyList<LedgerEntry> entries, BudgetModel model)
    {
        var byMonth = new Dictionary<YearMonth, MonthActivity>();
        var pairing = new TransferPairing(entries);
        foreach (var entry in entries)
        {
            var effect = EntryEffects.Classify(entry, model, pairing.TakeLone(entry));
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
        Dictionary<(YearMonth, Guid), Money> allocations,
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

        // Credit overspending never exceeds net card spend, which never exceeds the sum of positive spends.
        if (!unfundedLeft.IsZero)
            throw new InvalidOperationException("Credit overspending could not be shared among the cards; this is an engine bug.");
        return moves;
    }

    // ---- Unallocated and FutureDraw ---------------------------------------------------------------------------

    /// <summary>
    /// <c>Unallocated(m) = I(&lt;=m) - A(&lt;=m) - O(&lt;m) - FutureDraw(m)</c>, where
    /// <c>FutureDraw(m) = max(0, max over data months n &gt; m of [A(m+1..n) + O(m+1..n-1) - I(m+1..n)])</c>.
    /// Overspending in month m itself is not in FutureDraw(m); it reduces Unallocated from the next month.
    /// </summary>
    private static (Money Unallocated, Money FutureDraw)[] CalculateUnallocated(
        IReadOnlyList<MonthTotals> months, ISet<YearMonth> dataMonths)
    {
        var result = new (Money, Money)[months.Count];
        var incomeSoFar = Money.Zero;
        var allocatedSoFar = Money.Zero;
        var overspentBefore = Money.Zero;

        for (var i = 0; i < months.Count; i++)
        {
            incomeSoFar += months[i].Income;
            allocatedSoFar += months[i].Allocated;

            var futureDraw = FutureDraw(months, i, dataMonths);
            result[i] = (incomeSoFar - allocatedSoFar - overspentBefore - futureDraw, futureDraw);

            overspentBefore += months[i].CashOverspent;
        }
        return result;
    }

    private static Money FutureDraw(IReadOnlyList<MonthTotals> months, int index, ISet<YearMonth> dataMonths)
    {
        var worst = Money.Zero;
        var allocated = Money.Zero;   // A(m+1..n)
        var income = Money.Zero;      // I(m+1..n)
        var overspent = Money.Zero;   // O(m+1..n-1)
        for (var n = index + 1; n < months.Count; n++)
        {
            allocated += months[n].Allocated;
            income += months[n].Income;
            if (dataMonths.Contains(months[n].Month))
                worst = Money.Max(worst, allocated + overspent - income);
            overspent += months[n].CashOverspent;
        }
        return worst;
    }

    // ---- Small helpers ----------------------------------------------------------------------------------------

    private static List<YearMonth> MonthsFrom(YearMonth first, YearMonth last)
    {
        var months = new List<YearMonth>();
        for (var m = first; ; m = m.Next)
        {
            months.Add(m);
            if (m == last) break; // stop before Next, which would throw past December 9999
        }
        return months;
    }

    private static Money Sum<T>(IEnumerable<T> items, Func<T, Money> selector) =>
        items.Aggregate(Money.Zero, (sum, item) => sum + selector(item));

    private sealed record MonthTotals(YearMonth Month, Money Income, Money Allocated, Money CashOverspent);

    /// <summary>One month's entry effects, summed.</summary>
    private sealed class MonthActivity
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

        /// <summary>Each card's spend in the category (spending positive, refunds negative), ascending by card id.</summary>
        public IReadOnlyList<(Guid CardId, Money Spend)> CardSpendInAscendingCardOrder(Guid categoryId) =>
            _creditByCategoryThenCard.TryGetValue(categoryId, out var byCard)
                ? byCard.OrderBy(kv => kv.Key).Select(kv => (kv.Key, -kv.Value)).ToList()
                : Array.Empty<(Guid, Money)>();
    }
}
