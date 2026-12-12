using Budgeting.Engine.BudgetMaths;

namespace Budgeting.Engine.Tests.BudgetMaths;

/// <summary>
/// Invented budgets made from a seed, for equivalence tests: a rule written a second, cheaper way must give the same figure
/// as the rule as stated on every one of them. They hold income, cash and card spending on two cards, refunds, card payments,
/// rows with no budget effect (loan interest, a tracking row, a transfer between cash accounts, a lone leg on a tracking
/// account), lone transfer legs that count as plain rows, sometimes a month whose allocations add up to zero (no data month), and
/// a run of up to four months with nothing in them. Some have a far-future month (a mistyped year) holding one allocation or one
/// purchase. Every budget runs through <see cref="Scenario.Run"/>, which checks conservation.
/// </summary>
internal static class RandomBudgets
{
    public static readonly YearMonth First = Scenario.Nov;

    /// <summary>The months a budget may use: November 2026 to June 2027, and its far-future month when it has one.</summary>
    public static IEnumerable<YearMonth> NearMonths() => Enumerable.Range(0, 8).Select(First.AddMonths);

    private static readonly Guid[] Spending = [Scenario.Groceries, Scenario.Fuel, Scenario.Power];
    private static readonly Guid[] Allocatable = [Scenario.Groceries, Scenario.Fuel, Scenario.Power, Scenario.CardAPayment, Scenario.CardBPayment];

    public static Scenario Make(int seed, YearMonth? farMonth = null)
    {
        var random = new Random(seed);
        var months = NearMonths().ToList();
        var s = new Scenario().StartingBalance(Scenario.Cash, Scenario.Nov1, 500 + random.Next(2_000));
        DateOnly Day(YearMonth m) => new(m.Year, m.Month, 1 + random.Next(28));
        Guid Pick(Guid[] from) => from[random.Next(from.Length)];
        // A run of up to four months after November with nothing in them.
        var gapStart = 1 + random.Next(6);
        var gapLength = random.Next(5);

        for (var i = 0; i < months.Count; i++)
        {
            var m = months[i];
            if (i >= gapStart && i < gapStart + gapLength) continue;
            if (random.Next(3) > 0) s.Income(Scenario.Cash, Day(m), random.Next(1_500));
            for (var k = random.Next(4); k > 0; k--) s.Allocate(m, Pick(Allocatable), random.Next(-150, 400));
            for (var k = random.Next(4); k > 0; k--)
                s.Spend(random.Next(4) switch { 0 => Scenario.CardA, 1 => Scenario.CardB, _ => Scenario.Cash }, Day(m), 1 + random.Next(300),
                    random.Next(8) == 0 ? null : Pick(Spending));
            if (random.Next(3) == 0) s.Refund(random.Next(2) == 0 ? Scenario.CardB : Scenario.Cash, Day(m), 1 + random.Next(50), Pick(Spending));
            if (random.Next(3) == 0) s.Transfer(Scenario.Cash, random.Next(2) == 0 ? Scenario.CardA : Scenario.CardB, Day(m), 1 + random.Next(200));
            // Rows with no budget effect.
            if (random.Next(3) == 0) s.Spend(Scenario.Mortgage, Day(m), 1 + random.Next(90), null);
            if (random.Next(4) == 0) s.Refund(Scenario.House, Day(m), 1 + random.Next(900), null);
            if (random.Next(4) == 0) s.Transfer(Scenario.Cash, Scenario.Savings, Day(m), 1 + random.Next(100));
            // Lone legs: one on cash counts as the plain row it is; one on a tracking account has no effect.
            if (random.Next(4) == 0)
                s.Entries.Add(new LedgerEntry(Day(m), Scenario.Cash, -Scenario.D(1 + random.Next(80)), random.Next(3) == 0 ? null : Pick(Spending), Scenario.Savings, TransferPairId: Guid.NewGuid()));
            if (random.Next(5) == 0)
                s.Entries.Add(new LedgerEntry(Day(m), Scenario.House, Scenario.D(1 + random.Next(80)), null, Scenario.Cash, TransferPairId: Guid.NewGuid()));
        }
        // Allocations that add up to zero, in a month of the empty run when there is one: no data month.
        if (random.Next(2) == 0)
        {
            var m = gapLength > 0 ? months[gapStart] : months[random.Next(months.Count)];
            var amount = 1 + random.Next(200);
            s.Allocate(m, Scenario.Power, amount).Allocate(m, Scenario.Power, -amount);
        }
        if (farMonth is { } far)
        {
            if (random.Next(2) == 0) s.Allocate(far, Pick(Allocatable), random.Next(-100, 300) is var a && a == 0 ? 1 : a);
            else s.Spend(Scenario.Cash, Day(far), 1 + random.Next(300), Pick(Spending));
        }
        return s;
    }

    /// <summary>The budget's last month with an allocation or an entry with a budget effect.</summary>
    public static YearMonth LastDataMonth(Scenario s) => DataMonths(s).Max();

    /// <summary>
    /// The months holding an allocation (allocations of one category adding up to zero are none) or an entry with a budget effect,
    /// judged on the effect table.
    /// </summary>
    public static ISet<YearMonth> DataMonths(Scenario s)
    {
        var inputs = s.Inputs();
        var model = BudgetModel.Create(inputs);
        var lone = TransferPairs.LoneFlags(inputs.Entries);
        return inputs.Allocations.GroupBy(a => (a.Month, a.CategoryId)).Where(g => g.Sum(a => a.Amount.Cents) != 0).Select(g => g.Key.Month)
            .Concat(inputs.Entries.Where((e, i) => EntryEffects.Classify(e, model, lone[i]).Kind != EffectKind.None).Select(e => YearMonth.From(e.Date)))
            .ToHashSet();
    }

    /// <summary>Asserts two results hold the same months and the same figures in each, category by category.</summary>
    public static void AssertSame(BudgetResult expected, BudgetResult actual)
    {
        Assert.Equal(expected.Months.Count, actual.Months.Count);
        for (var i = 0; i < expected.Months.Count; i++)
        {
            Assert.Equal(expected.Months[i] with { Categories = [] }, actual.Months[i] with { Categories = [] });
            Assert.Equal(expected.Months[i].Categories, actual.Months[i].Categories);
        }
    }
}
