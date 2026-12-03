using System.Text.Json;
using Budgeting.Api.Tests.Budgets;

namespace Budgeting.Api.Tests.Budget;

/// <summary>
/// The figures the explain panel's sentence says for a weekly, fortnightly or monthly need (docs/SPEC.md 4.6, N on each
/// category): the month figure before money left over, from the server, so the client works out none of it.
/// </summary>
public class NeedMonthFigureTests
{
    [Theory]
    [InlineData("weekly", 2_501)]
    [InlineData("fortnightly", 2_501)]
    [InlineData("monthly", 2_501)]
    public async Task A_need_says_its_month_figure_before_anything_left_over(string kind, long amountCents)
    {
        using var app = new FixedDateApp("2026-12-10");
        var category = await app.Category(BudgetKit.Name("Figure"));
        await app.SetNeed(category, kind, amountCents);
        // Money left over from November makes Needed smaller; the figure is the month's own.
        await app.Allocate("2026-11", category, 100_000);

        var december = await app.Month("2026-12");

        var weeks = december.GetProperty("weeksInMonth").GetInt32();
        var expected = kind switch
        {
            "weekly" => amountCents * weeks,
            // Half the amount for each week, a half cent rounded up.
            "fortnightly" => (amountCents * weeks + 1) / 2,
            _ => amountCents,
        };
        Assert.Equal(expected, december.CategoryIn(category).GetProperty("need").GetProperty("monthFigureCents").GetInt64());
        Assert.Equal(0, december.Figures(category).Cents("monthNeededCents"));
    }

    [Fact]
    public async Task A_need_by_a_date_has_no_month_figure()
    {
        using var app = new FixedDateApp("2026-12-10");
        var category = await app.Category(BudgetKit.Name("Figure bill"));
        await app.MonthlyBill("Figure bill", category, 5_000, 20, "2026-06-20");

        var need = (await app.Month("2026-12")).CategoryIn(category).GetProperty("need");

        Assert.Equal(JsonValueKind.Null, need.GetProperty("monthFigureCents").ValueKind);
    }
}
