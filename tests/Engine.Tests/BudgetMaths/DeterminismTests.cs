using Budgeting.Engine.BudgetMaths;
using static Budgeting.Engine.Tests.BudgetMaths.Scenario;

namespace Budgeting.Engine.Tests.BudgetMaths;

/// <summary>Same inputs give the same outputs, whatever order the inputs arrive in.</summary>
public class DeterminismTests
{
    private static Scenario Busy() => new Scenario()
        .StartingBalance(Cash, Nov1, 2000)
        .StartingBalance(Savings, Nov1, 500)
        .Allocate(Nov, Groceries, 100)
        .Allocate(Nov, Fuel, 60)
        .Allocate(Dec, Groceries, 120)
        .Allocate(Jan, Power, 90)
        .Spend(CardB, Nov1, 70, Groceries)
        .Spend(CardA, Nov15, 80, Groceries)
        .Spend(Cash, Nov15, 75, Fuel)
        .Spend(Cash, Nov15, 20, category: null)
        .Transfer(Cash, CardA, Dec10, 30)
        .Refund(CardB, Dec10, 25, Groceries)
        .Spend(CardA, Dec20, 200, Fuel)
        .Transfer(Cash, Mortgage, Dec20, 150, MortgagePayment)
        .Income(Cash, Jan10, 900)
        .Transfer(Mortgage, Cash, Jan10, 100, isIncome: true);

    private static string Render(BudgetResult result) => string.Join("\n", result.Months.SelectMany(m =>
        new[] { $"{m.Month} I={m.Income} A={m.Allocated} O={m.CashOverspent} U={m.Unallocated} FD={m.FutureDraw}" }
            .Concat(m.Categories.Select(c => $"  {c}"))));

    [Fact]
    public void Reversing_and_shuffling_every_input_list_gives_identical_results()
    {
        var s = Busy();
        var expected = Render(s.Run(Nov, Feb));

        var reversed = new BudgetInputs(
            s.Accounts.AsEnumerable().Reverse().ToList(),
            s.Categories.AsEnumerable().Reverse().ToList(),
            s.Allocations.AsEnumerable().Reverse().ToList(),
            s.Entries.AsEnumerable().Reverse().ToList());
        Assert.Equal(expected, Render(BudgetCalculator.Calculate(reversed, Nov, Feb)));

        var random = new Random(12345);
        for (var i = 0; i < 5; i++)
        {
            var shuffled = new BudgetInputs(
                s.Accounts.OrderBy(_ => random.Next()).ToList(),
                s.Categories.OrderBy(_ => random.Next()).ToList(),
                s.Allocations.OrderBy(_ => random.Next()).ToList(),
                s.Entries.OrderBy(_ => random.Next()).ToList());
            Assert.Equal(expected, Render(BudgetCalculator.Calculate(shuffled, Nov, Feb)));
        }
    }

    [Fact]
    public void A_busy_scenario_conserves_cash_in_every_month() => Busy().Run(Nov, Feb);
}
