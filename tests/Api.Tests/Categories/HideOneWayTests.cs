using System.Net;
using Budgeting.Api.Tests.Budget;

namespace Budgeting.Api.Tests.Categories;

/// <summary>
/// Hide (<c>POST /budget/{month}/hide</c>) is the one way to hide a category (owner, 21 December 2026): it clears the category
/// out first. <c>PATCH /categories/{id}</c> with <c>isHidden: true</c>, which hid it holding its money, is refused; with
/// <c>isHidden: false</c> it still shows a hidden one again. Invented figures.
/// </summary>
public class HideOneWayTests
{
    [Fact]
    public async Task A_patch_that_hides_is_refused_and_changes_nothing_while_one_that_shows_again_is_kept()
    {
        using var app = new FixedDateApp("2026-12-10");
        await app.Api.CreateAccount("Everyday", openingCents: 50_000, asAt: "2026-12-01");
        var holiday = await app.Category("Holiday");
        await app.Allocate("2026-12", holiday, 20_000);

        Assert.Equal("A category is hidden with Hide, which gives back the money it holds first. Use Hide on the budget page.",
            await TestApi.Problem(await app.Api.Patch($"/api/categories/{holiday}", new { isHidden = true, name = "Holiday fund" }), HttpStatusCode.BadRequest));
        var month = await app.Month("2026-12");
        Assert.False(month.CategoryIn(holiday).GetProperty("isHidden").GetBoolean());
        Assert.Equal(20_000, month.Figures(holiday).Cents("allocatedCents"));

        await app.Api.Hide(holiday, "2026-12");
        Assert.Equal(0, (await app.Month("2026-12")).Figures(holiday).Cents("allocatedCents"));
        await app.Api.Ok(app.Api.Patch($"/api/categories/{holiday}", new { isHidden = false }));
        Assert.False((await app.Month("2026-12")).CategoryIn(holiday).GetProperty("isHidden").GetBoolean());
    }
}
