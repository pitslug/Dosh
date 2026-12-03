using System.Net;
using System.Text.Json;

namespace Budgeting.Api.Tests.Budget;

/// <summary>
/// What a category can return to Unallocated in a month without leaving a later month short (docs/SPEC.md 4.6 and 4.9,
/// "Hiding a category"; owner, 3 December 2026): each leaf's <c>funding.returnableCents</c>, the lowest Available from the
/// month through the last month with data and today's month, never below zero (the monthly buffer's release cap,
/// <c>BudgetComputation.LowestAvailableFromMonth</c>); and the move's optional <c>expectReturnableCents</c>, refused with
/// <c>return_changed</c> when that figure has changed. Invented figures; today is 10 December 2026.
/// </summary>
public class ReturnableTests
{
    private static long Returnable(JsonElement month, Guid id) => month.CategoryIn(id).GetProperty("funding").Cents("returnableCents");

    private static async Task<(FixedDateApp App, Guid Cash, Guid Fuel)> HouseholdAsync()
    {
        var app = new FixedDateApp("2026-12-10");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100_000, asAt: "2026-11-01");
        var fuel = await app.Category("Fuel");
        return (app, cash, fuel);
    }

    [Fact]
    public async Task Money_a_later_month_has_spent_cannot_be_returned_from_an_earlier_month()
    {
        // The Fuel case: 50.00 allocated in November, 50.00 spent in December. November shows 50.00 Available, but
        // returning it would leave December 50.00 overspent.
        var (app, cash, fuel) = await HouseholdAsync();
        using var _ = app;
        await app.Allocate("2026-11", fuel, 5_000);
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-12-04", amountCents = -5_000, categoryId = fuel });

        var november = await app.Month("2026-11");
        Assert.Equal(5_000, november.Figures(fuel).Cents("availableCents"));
        Assert.Equal(0, Returnable(november, fuel));
        Assert.Equal(0, Returnable(await app.Month("2026-12"), fuel));
    }

    [Fact]
    public async Task Only_what_no_later_month_needs_can_be_returned_which_may_be_less_than_Available()
    {
        var (app, cash, fuel) = await HouseholdAsync();
        using var _ = app;
        await app.Allocate("2026-11", fuel, 8_000);
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-12-04", amountCents = -5_000, categoryId = fuel });

        var november = await app.Month("2026-11");
        Assert.Equal(8_000, november.Figures(fuel).Cents("availableCents"));
        Assert.Equal(3_000, Returnable(november, fuel));
        Assert.Equal(3_000, Returnable(await app.Month("2026-12"), fuel));
    }

    [Fact]
    public async Task In_the_last_month_with_data_the_whole_Available_can_be_returned_and_an_overspent_category_returns_nothing()
    {
        var (app, cash, fuel) = await HouseholdAsync();
        using var _ = app;
        var groceries = await app.Category("Groceries");
        await app.Allocate("2026-12", fuel, 4_000);
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-12-04", amountCents = -1_000, categoryId = fuel });
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-12-05", amountCents = -2_000, categoryId = groceries });

        var december = await app.Month("2026-12");
        Assert.Equal(3_000, Returnable(december, fuel));
        Assert.Equal(-2_000, december.Figures(groceries).Cents("availableCents"));
        Assert.Equal(0, Returnable(december, groceries));
    }

    [Fact]
    public async Task Today_s_month_counts_when_it_is_later_than_the_last_month_with_data()
    {
        // Data ends in October; today is in December. Viewing September, the months through December are judged.
        var app = new FixedDateApp("2026-12-10");
        using var _ = app;
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100_000, asAt: "2026-09-01");
        var fuel = await app.Category("Fuel");
        await app.Allocate("2026-09", fuel, 6_000);
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-10-04", amountCents = -2_500, categoryId = fuel });

        Assert.Equal(3_500, Returnable(await app.Month("2026-09"), fuel));
        Assert.Equal(3_500, Returnable(await app.Month("2026-12"), fuel));
    }

    private static Task<HttpResponseMessage> Return(FixedDateApp app, string month, Guid from, long amountCents, long? expect) =>
        app.Api.Post($"/api/budget/{month}/moves", expect is null
            ? new { fromCategoryId = (Guid?)from, toCategoryId = (Guid?)null, amountCents }
            : (object)new { fromCategoryId = (Guid?)from, toCategoryId = (Guid?)null, amountCents, expectReturnableCents = expect });

    [Fact]
    public async Task A_return_expecting_the_returnable_figure_it_read_moves_the_money()
    {
        var (app, cash, fuel) = await HouseholdAsync();
        using var _ = app;
        await app.Allocate("2026-11", fuel, 8_000);
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-12-04", amountCents = -5_000, categoryId = fuel });

        var month = await app.Api.Ok(Return(app, "2026-11", fuel, 3_000, 3_000));
        Assert.Equal(5_000, month.Figures(fuel).Cents("allocatedCents"));
        Assert.Equal(0, Returnable(month, fuel));
        Assert.Equal(0, (await app.Month("2026-12")).Figures(fuel).Cents("availableCents"));
    }

    [Fact]
    public async Task A_return_whose_figure_has_changed_since_it_was_read_is_refused_with_return_changed_and_saves_nothing()
    {
        var (app, cash, fuel) = await HouseholdAsync();
        using var _ = app;
        await app.Allocate("2026-11", fuel, 8_000);
        var read = Returnable(await app.Month("2026-11"), fuel);
        Assert.Equal(8_000, read);
        // Another device spends from Fuel in December meanwhile.
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-12-04", amountCents = -5_000, categoryId = fuel });

        var response = await Return(app, "2026-11", fuel, read, read);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("return_changed", problem.Str("code"));
        Assert.Equal("The money in Fuel has changed. Look again before returning it.", problem.Str("detail"));
        var november = await app.Month("2026-11");
        Assert.Equal(8_000, november.Figures(fuel).Cents("allocatedCents"));
        Assert.Equal(3_000, Returnable(november, fuel));
    }

    [Fact]
    public async Task An_expected_returnable_figure_needs_a_category_to_return_from()
    {
        var (app, _, fuel) = await HouseholdAsync();
        using var __ = app;
        await app.Allocate("2026-12", fuel, 1_000);
        var response = await app.Api.Post("/api/budget/2026-12/moves", new { fromCategoryId = (Guid?)null, toCategoryId = fuel, amountCents = 500, expectReturnableCents = 500 });
        await TestApi.Problem(response, HttpStatusCode.BadRequest);
        Assert.Equal(1_000, (await app.Month("2026-12")).Figures(fuel).Cents("allocatedCents"));
    }
}
