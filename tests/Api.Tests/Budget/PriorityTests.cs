using System.Net;

namespace Budgeting.Api.Tests.Budget;

/// <summary>SPEC 4.6 priorities: when money is short, critical categories are funded first. Invented figures.</summary>
public class PriorityTests
{
    [Fact]
    public async Task Fund_underfunded_funds_critical_first_then_important_then_flexible_whatever_the_display_order()
    {
        using var app = new FixedDateApp("2026-11-30");
        await app.Api.CreateAccount("Everyday", openingCents: 30000, asAt: "2026-11-01");
        // Display order is the reverse of priority.
        var streaming = await app.Category("Streaming");
        var groceries = await app.Category("Groceries");
        var mortgage = await app.Category("Mortgage");
        foreach (var c in new[] { streaming, groceries, mortgage }) await app.SetNeed(c, "monthly", 20000);
        await app.Api.Ok(app.Api.Patch($"/api/categories/{streaming}", new { priority = "flexible" }));
        await app.Api.Ok(app.Api.Patch($"/api/categories/{mortgage}", new { priority = "critical" }));

        var result = await app.Api.Ok(app.Api.Post("/api/budget/2026-11/fund-underfunded", new { }));

        var funded = result.GetProperty("funded").EnumerateArray().Select(f => (f.GetProperty("categoryId").GetGuid(), f.Cents("amountCents"))).ToList();
        Assert.Equal([(mortgage, 20000L), (groceries, 10000L)], funded);
        var leftShort = result.GetProperty("leftShort").EnumerateArray().Select(f => (f.GetProperty("categoryId").GetGuid(), f.Cents("amountCents"))).ToList();
        Assert.Equal([(groceries, 10000L), (streaming, 20000L)], leftShort);
        var month = result.GetProperty("month");
        Assert.Equal(0, month.Cents("unallocatedCents"));
        Assert.Equal("critical", month.CategoryIn(mortgage).Str("priority"));
        Assert.Equal("important", month.CategoryIn(groceries).Str("priority"));
        Assert.Equal("flexible", month.CategoryIn(streaming).Str("priority"));
    }

    [Fact]
    public async Task Priority_defaults_to_important_and_is_in_the_category_tree()
    {
        using var app = new FixedDateApp("2026-11-30");
        var groceries = await app.Category("Groceries");
        Category(await app.Api.Get("/api/categories"), groceries, out var before);
        Assert.Equal("important", before.Str("priority"));

        var patched = await app.Api.Ok(app.Api.Patch($"/api/categories/{groceries}", new { priority = "critical" }));
        Assert.Equal("critical", patched.Str("priority"));
        await TestApi.Problem(await app.Api.Send(HttpMethod.Patch, $"/api/categories/{groceries}", """{"priority":null}"""), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_loan_repayment_can_carry_a_need_but_a_card_payment_category_cannot()
    {
        using var app = new FixedDateApp("2026-11-30");
        var loan = await app.Api.CreateAccount("Home loan", group: "loan", openingCents: -40000000, asAt: "2026-11-01",
            loan: new { rateBasisPoints = 550, repaymentCents = 320000, frequency = "monthly", nextDue = "2026-12-01" });
        var card = await app.Api.CreateAccount("Rewards card", group: "credit", asAt: "2026-11-01");
        var repayment = (await app.Api.Account(loan)).GetProperty("paymentCategoryId").GetGuid();
        var cardPayment = (await app.Api.Account(card)).GetProperty("paymentCategoryId").GetGuid();

        // The loan's repayment bill is its need from the start; the owner may swap it for a monthly amount.
        var bill = (await app.Api.Get("/api/scheduled-items")).EnumerateArray().Single(i => i.GetProperty("categoryId").GetGuid() == repayment);
        await TestApi.Problem(await app.Api.Put($"/api/categories/{repayment}/need", new { kind = "monthly", amountCents = 320000 }), HttpStatusCode.Conflict);
        await app.Api.Ok(app.Api.Client.DeleteAsync($"/api/scheduled-items/{bill.Id()}"));
        await app.SetNeed(repayment, "monthly", 320000);
        await TestApi.Problem(await app.Api.Put($"/api/categories/{cardPayment}/need", new { kind = "monthly", amountCents = 100 }), HttpStatusCode.Conflict);

        var month = await app.Month("2026-12");
        Assert.Equal(320000, month.Figures(repayment).Cents("neededCents"));
        Assert.Equal("critical", month.CategoryIn(repayment).Str("priority"));
    }

    private static void Category(System.Text.Json.JsonElement tree, Guid id, out System.Text.Json.JsonElement category) =>
        category = tree.EnumerateArray().SelectMany(g => g.GetProperty("categories").EnumerateArray()).Single(c => c.Id() == id);
}
