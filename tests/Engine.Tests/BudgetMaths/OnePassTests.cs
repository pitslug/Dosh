using Budgeting.Engine.BudgetMaths;

namespace Budgeting.Engine.Tests.BudgetMaths;

/// <summary>
/// A budget read classifies every entry once (<see cref="BudgetCalculator.Prepare"/>: the data months and the calculation
/// come from one classification), and FutureDraw is worked out in one pass over the months. Neither may change a figure:
/// each is checked against the rule as stated on invented budgets, some with a far-future month.
/// </summary>
public class OnePassTests
{
    public static TheoryData<int, int?> Budgets()
    {
        var data = new TheoryData<int, int?>();
        for (var seed = 1; seed <= 40; seed++) data.Add(seed, seed % 4 == 0 ? 2062 : seed % 4 == 1 ? 2027 : null);
        return data;
    }

    private static Scenario Make(int seed, int? farYear) => RandomBudgets.Make(seed, farYear is { } y ? new YearMonth(y, 9) : null);

    [Theory]
    [MemberData(nameof(Budgets))]
    public void Preparing_once_gives_the_same_data_months_and_every_figure_as_the_two_separate_calls(int seed, int? farYear)
    {
        var s = Make(seed, farYear);
        var inputs = s.Inputs();
        var prepared = BudgetCalculator.Prepare(inputs);

        Assert.Equal(BudgetCalculator.DataMonths(inputs), prepared.DataMonths);
        foreach (var (from, to) in new[] { (Scenario.Nov, Scenario.Feb), (Scenario.Dec, Scenario.Dec), (new YearMonth(2026, 6), RandomBudgets.LastDataMonth(s)) })
        {
            var result = prepared.Calculate(from, to);
            Conservation.AssertHolds(inputs, result);
            RandomBudgets.AssertSame(BudgetCalculator.Calculate(inputs, from, to), result);
        }
    }

    [Fact]
    public void A_prepared_budget_with_no_data_has_no_data_months_and_still_calculates_the_range_asked_for()
    {
        var inputs = new Scenario().Inputs();
        var prepared = BudgetCalculator.Prepare(inputs);
        Assert.Equal(((YearMonth?)null, (YearMonth?)null), prepared.DataMonths);
        RandomBudgets.AssertSame(BudgetCalculator.Calculate(inputs, Scenario.Nov, Scenario.Jan), prepared.Calculate(Scenario.Nov, Scenario.Jan));
    }

    [Fact]
    public void Preparing_refuses_invalid_inputs_as_the_calculation_does()
    {
        var s = new Scenario().Income(Scenario.CardA, Scenario.Nov15, 10); // income on a card
        Assert.Throws<ArgumentException>(() => BudgetCalculator.Calculate(s.Inputs(), Scenario.Nov, Scenario.Nov));
        Assert.Throws<ArgumentException>(() => BudgetCalculator.Prepare(s.Inputs()));
    }

    [Fact]
    public void A_prepared_budget_refuses_a_backwards_or_missing_range_as_the_calculation_does()
    {
        var prepared = BudgetCalculator.Prepare(RandomBudgets.Make(1).Inputs());
        Assert.Throws<ArgumentException>(() => (object)prepared.Calculate(Scenario.Jan, Scenario.Nov));
        Assert.Throws<ArgumentException>(() => (object)prepared.Calculate(default, Scenario.Nov));
        Assert.Throws<ArgumentException>(() => (object)prepared.Calculate(Scenario.Nov, default));
    }

    [Theory]
    [MemberData(nameof(Budgets))]
    public void FutureDraw_is_the_worst_later_draw_over_every_data_month_as_the_rule_states(int seed, int? farYear)
    {
        // FutureDraw(m) = max(0, max over data months n > m of [A(m+1..n) + O(m+1..n-1) - I(m+1..n)]) (SPEC 2.4).
        var s = Make(seed, farYear);
        var dataMonths = RandomBudgets.DataMonths(s);
        var months = s.Run(RandomBudgets.First, RandomBudgets.LastDataMonth(s)).Months;
        for (var i = 0; i < months.Count; i++)
        {
            Money worst = Money.Zero, allocated = Money.Zero, income = Money.Zero, overspent = Money.Zero;
            for (var n = i + 1; n < months.Count; n++)
            {
                allocated += months[n].Allocated;
                income += months[n].Income;
                if (dataMonths.Contains(months[n].Month)) worst = Money.Max(worst, allocated + overspent - income);
                overspent += months[n].CashOverspent;
            }
            Assert.True(worst == months[i].FutureDraw, $"FutureDraw in {months[i].Month}: expected {worst}, got {months[i].FutureDraw} (seed {seed})");
        }
    }
}
