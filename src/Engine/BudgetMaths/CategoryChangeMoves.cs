namespace Budgeting.Engine.BudgetMaths;

/// <summary>
/// One whole transaction as a write found it and as it leaves it: every entry of it (an unsplit row or its lines, both legs of
/// a transfer). An empty list is a transaction that did not exist.
/// </summary>
public sealed record ChangedTransaction(IReadOnlyList<LedgerEntry> Before, IReadOnlyList<LedgerEntry> After);

/// <summary>A change to one leaf category's allocation in one month.</summary>
public sealed record AllocationShift(YearMonth Month, Guid CategoryId, Money Change);

/// <summary>
/// What a category change moves of past months' allocations: the <see cref="Shifts"/> kept, and the past months whose moves were
/// <see cref="LeftOut"/> because the calculation showed they would change a figure. Both in month order.
/// </summary>
public sealed record MovesPlan(IReadOnlyList<AllocationShift> Shifts, IReadOnlyList<YearMonth> LeftOut);

/// <summary>
/// Past months' allocations following a category change (owner, 5 December 2026; spec 2.4 "Moving the allocations too").
/// <para>
/// Proposal: for every month before <c>thisMonth</c>, each changed transaction whose only change in that month is which categories,
/// or income, its money sits on proposes an allocation equal to the spending moved, per category: the old category's allocation
/// changes by the money that left it and the new one's by the money that reached it, with opposite signs. Only the same row
/// counts: in that month its entries keep their accounts and their amount per account, the total on categories and income is the
/// same, and its Uncategorised and payment effects are unchanged. Income has no allocation, so a change between a category and
/// income proposes only the category's side.
/// </para>
/// <para>
/// Verification: a month's proposal is kept only when the calculation proves it neutral. With the months kept so far and this one,
/// every month's Unallocated and every category's Available (payment categories and the Uncategorised bucket included), over the
/// whole run, must be exactly what they are with those months' proposing rows left as they were and nothing moved. Months are
/// tried oldest first; a month that would change any figure is left out (its rows still change, with nothing moved). The engine
/// is non-linear where card spending meets an overspent category (how overspending splits between cash and the card, and what
/// reaches the card's payment category), so neutrality is proven, never predicted. Pure.
/// </para>
/// </summary>
public static class CategoryChangeMoves
{
    /// <param name="untouched">Accounts, categories, allocations as stored, and every entry the write leaves alone.</param>
    /// <param name="changes">Every whole transaction the write changed, before and after.</param>
    /// <param name="thisMonth">Today's month: only months before it move.</param>
    /// <exception cref="ArgumentException">An entry names an account or category not given, or is invalid, as for <see cref="BudgetCalculator.Calculate"/>.</exception>
    public static MovesPlan Plan(BudgetInputs untouched, IReadOnlyList<ChangedTransaction> changes, YearMonth thisMonth)
    {
        if (thisMonth == default) throw new ArgumentException("No month given.", nameof(thisMonth));
        var model = BudgetModel.Create(untouched with { Allocations = [], Entries = changes.SelectMany(c => c.Before.Concat(c.After)).ToList() });

        // Proposals: per month, the shifts and which transactions propose them.
        var shifts = new SortedDictionary<YearMonth, Dictionary<Guid, Money>>();
        var proposing = new HashSet<(int Change, YearMonth Month)>();
        for (var i = 0; i < changes.Count; i++)
        {
            var before = EffectsByMonth(changes[i].Before, model, thisMonth);
            var after = EffectsByMonth(changes[i].After, model, thisMonth);
            foreach (var month in before.Keys.Union(after.Keys))
            {
                var b = before.GetValueOrDefault(month) ?? new MonthEffects();
                var a = after.GetValueOrDefault(month) ?? new MonthEffects();
                if (!b.SameRowWithOnlyCategoriesChanged(a)) continue;
                var any = false;
                foreach (var category in b.Categories.Keys.Union(a.Categories.Keys))
                {
                    var shift = b.Categories.GetValueOrDefault(category) - a.Categories.GetValueOrDefault(category);
                    if (shift.IsZero) continue;
                    if (!shifts.TryGetValue(month, out var byCategory)) shifts[month] = byCategory = new Dictionary<Guid, Money>();
                    byCategory[category] = byCategory.GetValueOrDefault(category) + shift;
                    any = true;
                }
                if (any) proposing.Add((i, month));
            }
        }
        foreach (var month in shifts.Keys.ToList())
        {
            foreach (var zero in shifts[month].Where(x => x.Value.IsZero).Select(x => x.Key).ToList()) shifts[month].Remove(zero);
            if (shifts[month].Count == 0) shifts.Remove(month);
        }
        if (shifts.Count == 0) return new MovesPlan([], []);

        // Verification, oldest month first.
        var kept = new List<YearMonth>();
        var leftOut = new List<YearMonth>();
        foreach (var month in shifts.Keys)
        {
            var trial = kept.Append(month).ToHashSet();
            if (Neutral(untouched, changes, proposing, shifts, trial)) kept.Add(month);
            else leftOut.Add(month);
        }
        return new MovesPlan(
            kept.SelectMany(m => shifts[m].OrderBy(x => x.Key).Select(x => new AllocationShift(m, x.Key, x.Value))).ToList(),
            leftOut);
    }

    /// <summary>
    /// Whether moving the allocations of <paramref name="months"/> together with every change made gives exactly the figures of
    /// every change made except those months' proposing rows, with nothing moved.
    /// </summary>
    private static bool Neutral(BudgetInputs untouched, IReadOnlyList<ChangedTransaction> changes, HashSet<(int, YearMonth)> proposing,
        SortedDictionary<YearMonth, Dictionary<Guid, Money>> shifts, HashSet<YearMonth> months)
    {
        var moved = untouched with
        {
            Entries = Entries(untouched, changes, proposing, reverted: new HashSet<YearMonth>()),
            Allocations = untouched.Allocations
                .Concat(months.SelectMany(m => shifts[m].Select(x => new Allocation(m, x.Key, x.Value)))).ToList(),
        };
        var asIfUnchanged = untouched with { Entries = Entries(untouched, changes, proposing, reverted: months) };
        var (a, b) = Figures(moved, asIfUnchanged);
        return a == b;
    }

    /// <summary>
    /// The entries left alone, and each changed transaction as it leaves them, except that in a month of <paramref name="reverted"/>
    /// a transaction proposing a move there keeps its entries of that month as they were.
    /// </summary>
    private static List<LedgerEntry> Entries(BudgetInputs untouched, IReadOnlyList<ChangedTransaction> changes, HashSet<(int, YearMonth)> proposing,
        IReadOnlySet<YearMonth> reverted)
    {
        var entries = untouched.Entries.ToList();
        for (var i = 0; i < changes.Count; i++)
        {
            bool Reverted(LedgerEntry e) => reverted.Contains(YearMonth.From(e.Date)) && proposing.Contains((i, YearMonth.From(e.Date)));
            entries.AddRange(changes[i].After.Where(e => !Reverted(e)));
            entries.AddRange(changes[i].Before.Where(Reverted));
        }
        return entries;
    }

    /// <summary>
    /// Both budgets' figures over one range, from the earliest data month of either to the latest: every month's Unallocated and
    /// every category's Available.
    /// </summary>
    private static (string, string) Figures(BudgetInputs one, BudgetInputs other)
    {
        var a = BudgetCalculator.Prepare(one);
        var b = BudgetCalculator.Prepare(other);
        var firsts = new[] { a.DataMonths.First, b.DataMonths.First }.OfType<YearMonth>().ToList();
        var lasts = new[] { a.DataMonths.Last, b.DataMonths.Last }.OfType<YearMonth>().ToList();
        if (firsts.Count == 0) return ("", "");
        var (from, to) = (firsts.Min(), lasts.Max());
        return (Render(a.Calculate(from, to)), Render(b.Calculate(from, to)));
    }

    private static string Render(BudgetResult result) => string.Join("\n", result.Months.Select(m =>
        $"{m.Month} {m.Unallocated.Cents} " + string.Join(" ", m.Categories.OrderBy(c => c.CategoryId).Select(c => $"{c.CategoryId}:{c.Available.Cents}"))));

    /// <summary>The effects of one transaction's entries in each month before <paramref name="thisMonth"/>.</summary>
    private static Dictionary<YearMonth, MonthEffects> EffectsByMonth(IReadOnlyList<LedgerEntry> entries, BudgetModel model, YearMonth thisMonth)
    {
        var byMonth = new Dictionary<YearMonth, MonthEffects>();
        var lone = TransferPairs.LoneFlags(entries);
        for (var i = 0; i < entries.Count; i++)
        {
            var month = YearMonth.From(entries[i].Date);
            if (month >= thisMonth) continue;
            var effect = EntryEffects.Classify(entries[i], model, lone[i]);
            if (!byMonth.TryGetValue(month, out var sums)) byMonth[month] = sums = new MonthEffects();
            sums.Add(entries[i], effect);
        }
        return byMonth;
    }

    /// <summary>One transaction's entries and effects in one month.</summary>
    private sealed class MonthEffects
    {
        /// <summary>Cash and credit activity on real categories (never the Uncategorised bucket).</summary>
        public Dictionary<Guid, Money> Categories { get; } = new();
        private Dictionary<Guid, Money> Payments { get; } = new();
        /// <summary>The amount per account and transfer account: the same row keeps them.</summary>
        private Dictionary<(Guid Account, Guid? Transfer), Money> Accounts { get; } = new();
        private Money Income { get; set; }
        private Money Uncategorised { get; set; }

        public void Add(LedgerEntry entry, EntryEffect effect)
        {
            var key = (entry.AccountId, entry.TransferAccountId);
            Accounts[key] = Accounts.GetValueOrDefault(key) + entry.Amount;
            switch (effect.Kind)
            {
                case EffectKind.Income:
                    Income += effect.Amount;
                    break;
                case EffectKind.CashActivity or EffectKind.CreditActivity when effect.CategoryId == BudgetCalculator.UncategorisedId:
                    Uncategorised += effect.Amount;
                    break;
                case EffectKind.CashActivity or EffectKind.CreditActivity:
                    Categories[effect.CategoryId] = Categories.GetValueOrDefault(effect.CategoryId) + effect.Amount;
                    break;
                case EffectKind.PaymentActivity:
                    Payments[effect.CategoryId] = Payments.GetValueOrDefault(effect.CategoryId) + effect.Amount;
                    break;
            }
        }

        private Money CategorisedTotal => Categories.Values.Aggregate(Income, (sum, m) => sum + m);

        /// <summary>
        /// Whether this is the same row with only its categories (or income) changed: the same amount on each account, the same
        /// total on categories and income, and the same Uncategorised and payment effects.
        /// </summary>
        public bool SameRowWithOnlyCategoriesChanged(MonthEffects other) =>
            SameNonZero(Accounts, other.Accounts)
            && Uncategorised == other.Uncategorised
            && CategorisedTotal == other.CategorisedTotal
            && SameNonZero(Payments, other.Payments);

        private static bool SameNonZero<TKey>(Dictionary<TKey, Money> a, Dictionary<TKey, Money> b) where TKey : notnull =>
            a.Where(x => !x.Value.IsZero).OrderBy(x => x.Key.ToString(), StringComparer.Ordinal)
                .SequenceEqual(b.Where(x => !x.Value.IsZero).OrderBy(x => x.Key.ToString(), StringComparer.Ordinal));
    }
}
