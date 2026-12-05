using Budgeting.Engine.BudgetMaths;

namespace Budgeting.Engine.Tests.BudgetMaths;

/// <summary>
/// Invented budgets made from a seed, for equivalence tests: a rule written a second, cheaper way must give the same figure
/// as the rule as stated on every one of them. Every entry has a budget effect (income, cash or card spending, a card
/// payment), so the data months are exactly the months of the allocations and entries. Some budgets have a far-future
/// month (a mistyped year) holding one allocation or one purchase. Every budget runs through <see cref="Scenario.Run"/>,
/// which checks conservation.
/// </summary>
internal static class RandomBudgets
{
    public static readonly YearMonth First = Scenario.Nov;

    /// <summary>The months a budget may use: November 2026 to June 2027, and its far-future month when it has one.</summary>
    public static IEnumerable<YearMonth> NearMonths() => Enumerable.Range(0, 8).Select(First.AddMonths);

    private static readonly Guid[] Spending = [Scenario.Groceries, Scenario.Fuel, Scenario.Power];
    private static readonly Guid[] Allocatable = [Scenario.Groceries, Scenario.Fuel, Scenario.Power, Scenario.CardAPayment];

    public static Scenario Make(int seed, YearMonth? farMonth = null)
    {
        var random = new Random(seed);
        var months = NearMonths().ToList();
        var s = new Scenario().StartingBalance(Scenario.Cash, Scenario.Nov1, 500 + random.Next(2_000));
        DateOnly Day(YearMonth m) => new(m.Year, m.Month, 1 + random.Next(28));
        Guid Pick(Guid[] from) => from[random.Next(from.Length)];

        foreach (var m in months)
        {
            if (random.Next(3) > 0) s.Income(Scenario.Cash, Day(m), random.Next(1_500));
            for (var k = random.Next(4); k > 0; k--) s.Allocate(m, Pick(Allocatable), random.Next(-150, 400));
            for (var k = random.Next(4); k > 0; k--)
                s.Spend(random.Next(3) == 0 ? Scenario.CardA : Scenario.Cash, Day(m), 1 + random.Next(300), random.Next(8) == 0 ? null : Pick(Spending));
            if (random.Next(3) == 0) s.Refund(Scenario.Cash, Day(m), 1 + random.Next(50), Pick(Spending));
            if (random.Next(3) == 0) s.Transfer(Scenario.Cash, Scenario.CardA, Day(m), 1 + random.Next(200));
        }
        if (farMonth is { } far)
        {
            if (random.Next(2) == 0) s.Allocate(far, Pick(Allocatable), random.Next(-100, 300));
            else s.Spend(Scenario.Cash, Day(far), 1 + random.Next(300), Pick(Spending));
        }
        return s;
    }

    /// <summary>The budget's last month with an allocation or an entry.</summary>
    public static YearMonth LastDataMonth(Scenario s) =>
        s.Allocations.Select(a => a.Month).Concat(s.Entries.Select(e => YearMonth.From(e.Date))).Max();

    /// <summary>The months holding an allocation or an entry (every entry here has a budget effect).</summary>
    public static ISet<YearMonth> DataMonths(Scenario s) =>
        s.Allocations.Select(a => a.Month).Concat(s.Entries.Select(e => YearMonth.From(e.Date))).ToHashSet();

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
