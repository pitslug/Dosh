using System.Net;
using Budgeting.Api.Categories;
using Budgeting.Api.Tests.Undo;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Categories;

/// <summary>
/// An open account's payment category is never hidden (AGENTS.md). A hand hide decides on its account being closed, so a
/// reopen landing between that read and the hide's save must fail the hide; and a reopen always shows the category, so a
/// hide landing between the reopen's read and its save cannot leave it hidden either. Interleaved by hand. Each test has
/// its own database. All names and figures are invented.
/// </summary>
public sealed class PaymentCategoryHideRaceTests : IDisposable
{
    private readonly UndoApp _app = new();
    private TestApi Api => _app.Api;

    public void Dispose() => _app.Dispose();

    /// <summary>A closed card with nothing on it, whose payment category is shown again by hand; returns the card and its category.</summary>
    private async Task<(Guid Card, Guid Payment)> ClosedCardShownAsync()
    {
        var card = await Api.CreateAccount("Race Card", group: "credit");
        var payment = (await Api.Account(card)).GetProperty("paymentCategoryId").GetGuid();
        await Api.Ok(Api.Post($"/api/accounts/{card}/close", null));
        await Api.Ok(Api.Patch($"/api/categories/{payment}", new { isHidden = false }));
        return (card, payment);
    }

    private async Task<bool> HiddenAsync(Guid categoryId)
    {
        var hidden = false;
        await _app.WithDbAsync(async db => hidden = (await db.Set<Category>().AsNoTracking().SingleAsync(c => c.Id == categoryId)).IsHidden);
        return hidden;
    }

    [Fact]
    public async Task A_hide_racing_a_reopen_that_lands_first_is_refused_and_the_payment_category_stays_shown()
    {
        var (card, payment) = await ClosedCardShownAsync();
        HttpStatusCode? reopened = null;
        _app.Race.When = db => db.ChangeTracker.Entries<Category>().Any(e => e.Entity.Id == payment && e.State == EntityState.Modified && e.Entity.IsHidden);
        _app.Race.Race = async () => reopened = (await Api.Post($"/api/accounts/{card}/reopen", null)).StatusCode;

        var hide = await Api.Patch($"/api/categories/{payment}", new { isHidden = true });

        Assert.True(_app.Race.Ran);
        Assert.Equal(HttpStatusCode.OK, reopened);
        await TestApi.Problem(hide, HttpStatusCode.Conflict);
        Assert.False((await Api.Account(card)).GetProperty("isClosed").GetBoolean());
        Assert.False(await HiddenAsync(payment));
    }

    [Fact]
    public async Task A_reopen_racing_a_hide_that_lands_first_shows_the_payment_category_again()
    {
        var (card, payment) = await ClosedCardShownAsync();
        HttpStatusCode? hidden = null;
        _app.Race.When = db => db.ChangeTracker.Entries<Budgeting.Api.Accounts.Account>().Any(e => e.Entity.Id == card && e.State == EntityState.Modified && !e.Entity.IsClosed);
        _app.Race.Race = async () => hidden = (await Api.Patch($"/api/categories/{payment}", new { isHidden = true })).StatusCode;

        await Api.Ok(Api.Post($"/api/accounts/{card}/reopen", null));

        Assert.True(_app.Race.Ran);
        Assert.Equal(HttpStatusCode.OK, hidden);
        Assert.False(await HiddenAsync(payment));
    }
}
