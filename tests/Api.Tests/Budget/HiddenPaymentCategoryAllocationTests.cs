using System.Net;
using Budgeting.Api.Categories;
using Budgeting.Api.Tests.Undo;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Budget;

/// <summary>
/// A card's or loan's payment category is hidden only while it holds nothing (AGENTS.md), so no allocation write puts money
/// into one that is hidden: a PUT that raises its allocation, a move to it and funding a period on it are refused with plain
/// words, and nothing is saved. Taking money out stays allowed, and an undo or redo restores what was there. Each test has
/// its own database. All names and figures are invented.
/// </summary>
public sealed class HiddenPaymentCategoryAllocationTests : IDisposable
{
    private readonly UndoApp _app = new();
    private TestApi Api => _app.Api;

    public void Dispose() => _app.Dispose();

    private const string Month = "2026-11";

    /// <summary>A closed card with nothing on it (so its payment category is hidden), an everyday category and income.</summary>
    private async Task<(Guid Payment, Guid Food)> HiddenPaymentAsync()
    {
        var (cash, food) = await _app.HouseholdAsync(openingCents: 0);
        await Api.CreateTransaction(new { accountId = cash, date = "2026-11-02", amountCents = 100_000, isIncome = true, cleared = true });
        var card = await Api.CreateAccount("Spent Card", group: "credit");
        var payment = (await Api.Account(card)).GetProperty("paymentCategoryId").GetGuid();
        await Api.Ok(Api.Post($"/api/accounts/{card}/close", null));
        return (payment, food);
    }

    private async Task<long> AllocatedAsync(Guid category)
    {
        long cents = 0;
        await _app.WithDbAsync(async db => cents = await db.Set<Allocation>().Where(a => a.CategoryId == category && a.Month == 202611)
            .Select(a => a.AmountCents).SingleOrDefaultAsync());
        return cents;
    }

    private const string Refusal = "Spent Card is hidden. Show it before putting money into it.";

    [Fact]
    public async Task Allocating_to_a_hidden_payment_category_is_refused_and_nothing_is_saved()
    {
        var (payment, _) = await HiddenPaymentAsync();
        var steps = await _app.StepCountAsync();

        Assert.Equal(Refusal, await TestApi.Problem(await Api.Put($"/api/budget/{Month}/categories/{payment}", new { allocatedCents = 5_000 }), HttpStatusCode.Conflict));

        Assert.Equal(0, await AllocatedAsync(payment));
        Assert.Equal(steps, await _app.StepCountAsync());
    }

    [Fact]
    public async Task Moving_money_to_a_hidden_payment_category_is_refused_and_nothing_is_saved()
    {
        var (payment, food) = await HiddenPaymentAsync();
        await Api.Ok(Api.Put($"/api/budget/{Month}/categories/{food}", new { allocatedCents = 20_000 }));

        Assert.Equal(Refusal, await TestApi.Problem(
            await Api.Post($"/api/budget/{Month}/moves", new { fromCategoryId = food, toCategoryId = payment, amountCents = 5_000 }), HttpStatusCode.Conflict));
        Assert.Equal(Refusal, await TestApi.Problem(
            await Api.Post($"/api/budget/{Month}/moves", new { toCategoryId = payment, amountCents = 5_000 }), HttpStatusCode.Conflict));

        Assert.Equal((0L, 20_000L), (await AllocatedAsync(payment), await AllocatedAsync(food)));
    }

    [Fact]
    public async Task Funding_a_period_that_would_add_money_to_a_hidden_payment_category_is_refused()
    {
        var (payment, _) = await HiddenPaymentAsync();
        // A Needed stored straight in the database (the need window does not offer one on a payment category), so the
        // period has something to add.
        await _app.WithDbAsync(async db =>
        {
            db.Add(new Need { CategoryId = payment, Kind = NeedKind.Monthly, AmountCents = 10_000 });
            await db.SaveChangesAsync();
        });

        Assert.Equal(Refusal, await TestApi.Problem(
            await Api.Post($"/api/budget/{Month}/fund-period", new { categoryId = payment, scale = "month", to = "needed" }), HttpStatusCode.Conflict));
        Assert.Equal(0, await AllocatedAsync(payment));
    }

    [Fact]
    public async Task Funding_a_period_that_adds_nothing_to_a_hidden_payment_category_answers_as_any_period_with_nothing_to_add()
    {
        var (payment, _) = await HiddenPaymentAsync();

        var answer = await Api.Ok(Api.Post($"/api/budget/{Month}/fund-period", new { categoryId = payment, scale = "month", to = "needed" }));

        Assert.Equal(0, answer.Cents("allocatedCents"));
        Assert.Empty(answer.GetProperty("parts").EnumerateArray());
    }

    [Fact]
    public async Task Setting_a_hidden_payment_categorys_allocation_to_what_it_already_is_or_lower_is_not_refused()
    {
        var (payment, _) = await HiddenPaymentAsync();

        await Api.Ok(Api.Put($"/api/budget/{Month}/categories/{payment}", new { allocatedCents = 0 }));
        await Api.Ok(Api.Put($"/api/budget/{Month}/categories/{payment}", new { allocatedCents = -1_000 }));

        Assert.Equal(-1_000, await AllocatedAsync(payment));
    }

    [Fact]
    public async Task A_redo_that_puts_money_back_into_a_payment_category_hidden_since_is_let_through()
    {
        var (payment, _) = await HiddenPaymentAsync();
        await Api.Ok(Api.Patch($"/api/categories/{payment}", new { isHidden = false }));
        var step = UndoApp.StepOf(await Api.Ok(Api.Put($"/api/budget/{Month}/categories/{payment}", new { allocatedCents = 5_000 })));
        await _app.Undo(step);
        await Api.Ok(Api.Patch($"/api/categories/{payment}", new { isHidden = true }));

        await _app.Redo(step);

        Assert.Equal(5_000, await AllocatedAsync(payment));
    }
}
