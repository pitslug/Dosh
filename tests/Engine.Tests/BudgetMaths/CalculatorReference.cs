using Budgeting.Engine.BudgetMaths;

namespace Budgeting.Engine.Tests.BudgetMaths;

/// <summary>
/// The budget calculation as it was before a stretch of empty months was worked out once (December 2026): every month from the
/// first data month to the last month asked for or with data is worked out in turn, one row per category per month, with the
/// same steps (spec 2.4) written out in one place. The reference for equivalence tests of <see cref="BudgetCalculator"/>; never
/// changed to match it.
/// </summary>
internal static class CalculatorReference
{
    public static BudgetResult Calculate(BudgetInputs inputs, YearMonth fromMonth, YearMonth toMonth)
    {
        var model = BudgetModel.Create(inputs);
        var allocations = new Dictionary<(YearMonth, Guid), Money>();
        foreach (var allocation in inputs.Allocations)
        {
            model.CheckAllocation(allocation);
            allocations[(allocation.Month, allocation.CategoryId)] = allocations.GetValueOrDefault((allocation.Month, allocation.CategoryId)) + allocation.Amount;
        }
        // A month and category whose allocations add up to zero hold no allocation (spec 2.4, a data month holds an allocation).
        foreach (var zero in allocations.Where(x => x.Value.IsZero).Select(x => x.Key).ToList()) allocations.Remove(zero);
        var activity = new Dictionary<YearMonth, BudgetCalculator.MonthActivity>();
        var lone = TransferPairs.LoneFlags(inputs.Entries);
        for (var i = 0; i < inputs.Entries.Count; i++)
        {
            var effect = EntryEffects.Classify(inputs.Entries[i], model, lone[i]);
            if (effect.Kind == EffectKind.None) continue;
            var month = YearMonth.From(inputs.Entries[i].Date);
            if (!activity.TryGetValue(month, out var sums)) activity[month] = sums = new BudgetCalculator.MonthActivity();
            sums.Add(effect, inputs.Entries[i].Date);
        }
        var dataMonths = new SortedSet<YearMonth>(allocations.Keys.Select(k => k.Item1).Concat(activity.Keys));

        var first = dataMonths.Count == 0 ? fromMonth : (fromMonth < dataMonths.Min ? fromMonth : dataMonths.Min);
        var last = dataMonths.Count == 0 ? toMonth : (toMonth > dataMonths.Max ? toMonth : dataMonths.Max);
        var months = new List<YearMonth>();
        for (var m = first; ; m = m.Next)
        {
            months.Add(m);
            if (m == last) break;
        }

        var categoryMonths = new List<IReadOnlyList<CategoryMonth>>();
        var previous = new Dictionary<Guid, Money>();
        foreach (var month in months)
        {
            var rows = Month(model, month, activity.GetValueOrDefault(month) ?? new BudgetCalculator.MonthActivity(), allocations, previous);
            categoryMonths.Add(rows);
            previous = rows.ToDictionary(r => r.CategoryId, r => r.Available);
        }

        var income = months.Select(m => activity.GetValueOrDefault(m)?.Income ?? Money.Zero).ToList();
        var allocated = categoryMonths.Select(rows => Sum(rows, r => r.Allocated)).ToList();
        var overspent = categoryMonths.Select(rows => Sum(rows, r => r.CashOverspent)).ToList();

        var unallocated = Unallocated(months, income, allocated, overspent, dataMonths);
        var result = new List<BudgetMonth>();
        for (var i = 0; i < months.Count; i++)
        {
            if (months[i] < fromMonth || months[i] > toMonth) continue;
            result.Add(new BudgetMonth(months[i], income[i], allocated[i], overspent[i], unallocated[i].Unallocated, unallocated[i].FutureDraw, categoryMonths[i]));
        }
        return new BudgetResult(result);
    }

    private static IReadOnlyList<CategoryMonth> Month(BudgetModel model, YearMonth month, BudgetCalculator.MonthActivity activity,
        Dictionary<(YearMonth, Guid), Money> allocations, Dictionary<Guid, Money> previous)
    {
        var rows = new List<CategoryMonth>();
        var movedIn = new Dictionary<Guid, Money>();
        foreach (var id in model.SpendingCategoryIds)
        {
            var carry = previous.GetValueOrDefault(id).ClampToZero();
            var allocated = allocations.GetValueOrDefault((month, id));
            var cash = activity.Cash.GetValueOrDefault(id);
            var spendByCard = activity.CardSpendInAscendingCardOrder(id);
            var credit = -Sum(spendByCard, s => s.Spend);
            var available = carry + allocated + cash + credit;
            var over = (-available).ClampToZero();
            var creditOver = Money.Min(over, (-credit).ClampToZero());
            var unfunded = creditOver;
            var moved = Money.Zero;
            foreach (var (card, spend) in spendByCard)
            {
                Money move;
                if (spend.IsPositive)
                {
                    var share = Money.Min(unfunded, spend);
                    unfunded -= share;
                    move = spend - share;
                }
                else move = spend;
                var payment = model.PaymentCategoryOf(card);
                movedIn[payment] = movedIn.GetValueOrDefault(payment) + move;
                moved += move;
            }
            rows.Add(new CategoryMonth(id, carry, allocated, cash + credit, available, over - creditOver, creditOver, moved, Money.Zero));
        }
        foreach (var id in model.PaymentCategoryIds)
        {
            var carry = previous.GetValueOrDefault(id).ClampToZero();
            var allocated = allocations.GetValueOrDefault((month, id));
            var inFromCategories = movedIn.GetValueOrDefault(id);
            var total = activity.Cash.GetValueOrDefault(id) + inFromCategories + activity.Payment.GetValueOrDefault(id);
            var available = carry + allocated + total;
            rows.Add(new CategoryMonth(id, carry, allocated, total, available, (-available).ClampToZero(), Money.Zero, Money.Zero, inFromCategories));
        }
        rows.Sort((x, y) => x.CategoryId.CompareTo(y.CategoryId));
        return rows;
    }

    /// <summary>One pass forward and one back, as the calculator worked it out (its one-pass form is checked against the rule as stated in <see cref="OnePassTests"/>).</summary>
    private static (Money Unallocated, Money FutureDraw)[] Unallocated(List<YearMonth> months, List<Money> income, List<Money> allocated, List<Money> overspent, ISet<YearMonth> dataMonths)
    {
        var held = new Money[months.Count];
        var running = new Money[months.Count];
        Money incomeSoFar = Money.Zero, allocatedSoFar = Money.Zero, overspentBefore = Money.Zero;
        for (var i = 0; i < months.Count; i++)
        {
            incomeSoFar += income[i];
            allocatedSoFar += allocated[i];
            held[i] = incomeSoFar - allocatedSoFar - overspentBefore;
            running[i] = allocatedSoFar + overspentBefore - incomeSoFar;
            overspentBefore += overspent[i];
        }
        var result = new (Money, Money)[months.Count];
        Money? highestLater = null;
        for (var i = months.Count - 1; i >= 0; i--)
        {
            var futureDraw = highestLater is { } high ? Money.Max(Money.Zero, high - running[i] - overspent[i]) : Money.Zero;
            result[i] = (held[i] - futureDraw, futureDraw);
            if (dataMonths.Contains(months[i]) && (highestLater is not { } known || running[i] > known)) highestLater = running[i];
        }
        return result;
    }

    private static Money Sum<T>(IEnumerable<T> items, Func<T, Money> selector) => items.Aggregate(Money.Zero, (sum, item) => sum + selector(item));
}
