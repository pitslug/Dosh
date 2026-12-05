namespace Budgeting.Engine.BudgetMaths;

/// <summary>
/// One whole transaction as a write found it and as it leaves it: every entry of it (an unsplit row or its lines, both legs of
/// a transfer). An empty list is a transaction that did not exist.
/// </summary>
public sealed record ChangedTransaction(IReadOnlyList<LedgerEntry> Before, IReadOnlyList<LedgerEntry> After);

/// <summary>A change to one leaf category's allocation in one month.</summary>
public sealed record AllocationShift(YearMonth Month, Guid CategoryId, Money Change);

/// <summary>
/// Past months' allocations following a category change (owner, 5 December 2026; spec 2.4 "Moving the allocations too"). For
/// every month before <c>thisMonth</c>, each changed transaction whose only change in that month is which categories, or income,
/// its money sits on moves an allocation equal to the spending moved, per category: the old category's allocation changes by the
/// money that left it and the new one's by the money that reached it, with opposite signs (activity up, allocation down). Income
/// has no allocation, so a change between a category and income moves only the category's side, and Unallocated still stays as it
/// was. A transaction that also changed its date, amount or account in that month, or whose Uncategorised or payment effect
/// changed, moves nothing for that month (no category held what the Uncategorised bucket spent). Pure: the effect of each entry is
/// the effect table's (<see cref="EntryEffects"/>), with lone legs judged among the transaction's own entries.
/// <para>
/// Every category's Available is kept in every past month. The one figure it cannot keep: where card spending leaves a category
/// that ended the month overspent, the overspending that stays is no longer card spending, so it counts as cash overspending.
/// </para>
/// </summary>
public static class CategoryChangeMoves
{
    /// <exception cref="ArgumentException">An entry names an account or category not given, or is invalid, as for <see cref="BudgetCalculator.Calculate"/>.</exception>
    public static IReadOnlyList<AllocationShift> For(IReadOnlyList<Account> accounts, IReadOnlyList<Category> categories,
        IReadOnlyList<ChangedTransaction> changes, YearMonth thisMonth)
    {
        if (thisMonth == default) throw new ArgumentException("No month given.", nameof(thisMonth));
        var model = BudgetModel.Create(new BudgetInputs(accounts, categories, [], changes.SelectMany(c => c.Before.Concat(c.After)).ToList()));
        var sums = new Dictionary<(YearMonth Month, Guid CategoryId), Money>();
        foreach (var change in changes)
        {
            var before = EffectsByMonth(change.Before, model, thisMonth);
            var after = EffectsByMonth(change.After, model, thisMonth);
            foreach (var month in before.Keys.Union(after.Keys))
            {
                var b = before.GetValueOrDefault(month) ?? new MonthEffects();
                var a = after.GetValueOrDefault(month) ?? new MonthEffects();
                if (!b.OnlyCategoriesDiffer(a)) continue;
                foreach (var category in b.Categories.Keys.Union(a.Categories.Keys))
                {
                    var shift = b.Categories.GetValueOrDefault(category) - a.Categories.GetValueOrDefault(category);
                    if (!shift.IsZero) sums[(month, category)] = sums.GetValueOrDefault((month, category)) + shift;
                }
            }
        }
        return sums.Where(s => !s.Value.IsZero)
            .OrderBy(s => s.Key.Month).ThenBy(s => s.Key.CategoryId)
            .Select(s => new AllocationShift(s.Key.Month, s.Key.CategoryId, s.Value))
            .ToList();
    }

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
            sums.Add(effect);
        }
        return byMonth;
    }

    /// <summary>One transaction's effects in one month, by what they land on.</summary>
    private sealed class MonthEffects
    {
        /// <summary>Cash and credit activity on real categories (never the Uncategorised bucket).</summary>
        public Dictionary<Guid, Money> Categories { get; } = new();
        public Dictionary<Guid, Money> Payments { get; } = new();
        public Money Income { get; private set; }
        public Money Uncategorised { get; private set; }

        public void Add(EntryEffect effect)
        {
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

        /// <summary>Whether the money only changed which categories (or income) it sits on: the same total, the rest unchanged.</summary>
        public bool OnlyCategoriesDiffer(MonthEffects other) =>
            Uncategorised == other.Uncategorised
            && CategorisedTotal == other.CategorisedTotal
            && SameNonZero(Payments, other.Payments);

        private static bool SameNonZero(Dictionary<Guid, Money> a, Dictionary<Guid, Money> b) =>
            a.Where(x => !x.Value.IsZero).OrderBy(x => x.Key).SequenceEqual(b.Where(x => !x.Value.IsZero).OrderBy(x => x.Key));
    }
}
