using System.Net;

namespace Budgeting.Api.Tests.Budget;

/// <summary>SPEC 4.6: you can only allocate money you have. Invented figures.</summary>
public class AllocationLimitTests
{
    private static async Task<(FixedDateApp App, Guid Category)> WithIncome(long cents)
    {
        var app = new FixedDateApp("2026-12-10");
        await app.Api.CreateAccount("Everyday", openingCents: cents, asAt: "2026-12-01");
        return (app, await app.Category("Groceries"));
    }

    [Fact]
    public async Task Allocating_more_than_is_unallocated_is_refused_and_nothing_is_saved()
    {
        var (app, groceries) = await WithIncome(50000);
        using var _ = app;
        await app.Allocate("2026-12", groceries, 20000);

        var detail = await TestApi.Problem(await app.Api.Put($"/api/budget/2026-12/categories/{groceries}", new { allocatedCents = 50001 }), HttpStatusCode.Conflict);

        Assert.Contains("$300.00", detail);
        var month = await app.Month("2026-12");
        Assert.Equal(20000, month.Figures(groceries).Cents("allocatedCents"));
        Assert.Equal(30000, month.Cents("unallocatedCents"));
    }

    [Fact]
    public async Task Allocating_exactly_what_is_unallocated_succeeds()
    {
        var (app, groceries) = await WithIncome(50000);
        using var _ = app;

        var month = await app.Api.Ok(app.Api.Put($"/api/budget/2026-12/categories/{groceries}", new { allocatedCents = 50000 }));

        Assert.Equal(0, month.Cents("unallocatedCents"));
    }

    [Fact]
    public async Task Allocating_to_next_month_from_this_months_money_succeeds_and_reduces_this_month()
    {
        var (app, groceries) = await WithIncome(50000);
        using var _ = app;

        await app.Allocate("2027-01", groceries, 40000);

        Assert.Equal(10000, (await app.Month("2026-12")).Cents("unallocatedCents"));
        Assert.Equal(10000, (await app.Month("2027-01")).Cents("unallocatedCents"));
    }

    [Fact]
    public async Task Allocating_to_next_month_more_than_is_in_hand_is_refused()
    {
        var (app, groceries) = await WithIncome(50000);
        using var _ = app;
        await app.Allocate("2026-12", groceries, 30000);

        var detail = await TestApi.Problem(await app.Api.Put($"/api/budget/2027-01/categories/{groceries}", new { allocatedCents = 30000 }), HttpStatusCode.Conflict);

        Assert.Contains("$200.00", detail);
        Assert.Equal(0, (await app.Month("2027-01")).Figures(groceries).Cents("allocatedCents"));
    }

    [Fact]
    public async Task A_decrease_is_allowed_even_while_Unallocated_is_negative()
    {
        var (app, groceries) = await WithIncome(50000);
        using var _ = app;
        await app.Allocate("2026-12", groceries, 50000);
        var cash = (await app.Api.Get("/api/accounts")).EnumerateArray().Single().Id();
        // Correcting the opening balance down leaves more allocated than the money held.
        var opening = (await app.Api.Transactions(cash)).EnumerateArray().Single();
        await app.Api.Ok(app.Api.Patch($"/api/transactions/{opening.Id()}", new { amountCents = 30000 }));
        Assert.Equal(-20000, (await app.Month("2026-12")).Cents("unallocatedCents"));

        await TestApi.Problem(await app.Api.Put($"/api/budget/2026-12/categories/{groceries}", new { allocatedCents = 50001 }), HttpStatusCode.Conflict);
        var lowered = await app.Api.Ok(app.Api.Put($"/api/budget/2026-12/categories/{groceries}", new { allocatedCents = 45000 }));

        Assert.Equal(-15000, lowered.Cents("unallocatedCents"));
    }
}
