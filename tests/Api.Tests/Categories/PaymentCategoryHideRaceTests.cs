using System.Data;
using System.Net;
using Budgeting.Api.Accounts;
using Budgeting.Api.Budget;
using Budgeting.Api.Categories;
using Budgeting.Api.Data;
using Budgeting.Api.Tests.Budgets;
using Budgeting.Api.Tests.Undo;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Budgeting.Api.Tests.Categories;

/// <summary>
/// An open account's payment category is never hidden, and a hidden one never holds money (AGENTS.md). A hand hide decides
/// on its account being closed and on the money it holds; a close decides on the money too. The hide of a payment category
/// and the close run in a serialisable transaction, so on Postgres one side of a race with a reopen or an allocation aborts;
/// a hide also holds its account closed (<see cref="Account.IsClosed"/> is a concurrency token), and a reopen always writes
/// the category shown. The races that need two connections run on Postgres (CI); the rest are interleaved by hand. Each test
/// has its own database. All names and figures are invented.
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

    private async Task<long> AllocatedAsync(Guid categoryId)
    {
        long cents = 0;
        await _app.WithDbAsync(async db => cents = await db.Set<Allocation>().Where(a => a.CategoryId == categoryId && a.Month == 202611)
            .Select(a => a.AmountCents).SingleOrDefaultAsync());
        return cents;
    }

    [Fact]
    public async Task A_hide_that_read_its_account_closed_fails_its_save_when_a_reopen_landed_since()
    {
        // The hold itself, on any database: the hide's check runs in one context, a reopen saves in another, then the hide saves.
        var (card, payment) = await ClosedCardShownAsync();
        await using var hideScope = _app.Services.CreateAsyncScope();
        hideScope.ServiceProvider.GetRequiredService<CurrentBudget>().Set(TestHost.DefaultBudgetId);
        var db = hideScope.ServiceProvider.GetRequiredService<AppDbContext>();
        var category = await db.Set<Category>().SingleAsync(c => c.Id == payment);
        await PaymentCategories.RequireCanHideAsync(db, category, hideScope.ServiceProvider.GetRequiredService<BudgetSnapshotLoader>());
        category.IsHidden = true;

        await Api.Ok(Api.Post($"/api/accounts/{card}/reopen", null));

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => db.SaveChangesAsync());
        Assert.False(await HiddenAsync(payment));
    }

    [Fact]
    public async Task A_reopen_racing_a_hide_that_lands_first_shows_the_payment_category_again()
    {
        var (card, payment) = await ClosedCardShownAsync();
        HttpStatusCode? hidden = null;
        _app.Race.When = db => db.ChangeTracker.Entries<Account>().Any(e => e.Entity.Id == card && e.State == EntityState.Modified && !e.Entity.IsClosed);
        _app.Race.Race = async () => hidden = (await Api.Post("/api/budget/2026-11/hide", new { categoryId = payment })).StatusCode;

        await Api.Ok(Api.Post($"/api/accounts/{card}/reopen", null));

        Assert.True(_app.Race.Ran);
        Assert.Equal(HttpStatusCode.OK, hidden);
        Assert.False(await HiddenAsync(payment));
    }

    [Fact]
    public async Task Hiding_a_payment_category_and_closing_an_account_run_in_a_serialisable_transaction()
    {
        var (card, payment) = await ClosedCardShownAsync();
        var other = await Api.NewCategory("Ordinary");

        _app.Levels.Clear();
        await Api.Hide(payment);
        Assert.Equal([IsolationLevel.Serializable], _app.Levels.Seen);

        // Hide is the one way to hide any category (owner, 21 December 2026), and it is serialisable for every one.
        _app.Levels.Clear();
        await Api.Hide(other);
        Assert.Equal([IsolationLevel.Serializable], _app.Levels.Seen);

        var second = await Api.CreateAccount("Second Card", group: "credit");
        _app.Levels.Clear();
        await Api.Ok(Api.Post($"/api/accounts/{second}/close", null));
        Assert.Equal([IsolationLevel.Serializable], _app.Levels.Seen);
        Assert.True((await Api.Account(second)).GetProperty("isClosed").GetBoolean());
    }

    [PostgresFact]
    public async Task A_hide_racing_a_reopen_that_lands_first_is_refused_and_the_payment_category_stays_shown()
    {
        var (card, payment) = await ClosedCardShownAsync();
        HttpStatusCode? reopened = null;
        _app.Race.When = db => db.ChangeTracker.Entries<Category>().Any(e => e.Entity.Id == payment && e.State == EntityState.Modified && e.Entity.IsHidden);
        _app.Race.Race = async () => reopened = (await Api.Post($"/api/accounts/{card}/reopen", null)).StatusCode;

        var hide = await Api.Post("/api/budget/2026-11/hide", new { categoryId = payment });

        Assert.True(_app.Race.Ran);
        Assert.Equal(HttpStatusCode.OK, reopened);
        await TestApi.Problem(hide, HttpStatusCode.Conflict);
        Assert.False(await HiddenAsync(payment));
    }

    [PostgresFact]
    public async Task A_hide_racing_an_allocation_into_the_payment_category_is_refused_and_the_money_stays_in_sight()
    {
        var (_, payment) = await ClosedCardShownAsync();
        HttpStatusCode? allocated = null;
        _app.Race.When = db => db.ChangeTracker.Entries<Category>().Any(e => e.Entity.Id == payment && e.State == EntityState.Modified && e.Entity.IsHidden);
        _app.Race.Race = async () => allocated = (await Api.Put($"/api/budget/2026-11/categories/{payment}", new { allocatedCents = 5_000 })).StatusCode;

        var hide = await Api.Post("/api/budget/2026-11/hide", new { categoryId = payment });

        Assert.True(_app.Race.Ran);
        Assert.Equal(HttpStatusCode.OK, allocated);
        Assert.Equal(HttpStatusCode.Conflict, hide.StatusCode);
        Assert.Equal((false, 5_000L), (await HiddenAsync(payment), await AllocatedAsync(payment)));
    }

    [PostgresFact]
    public async Task A_close_racing_an_allocation_into_the_payment_category_is_refused_and_the_account_stays_open()
    {
        var card = await Api.CreateAccount("Open Card", group: "credit");
        var payment = (await Api.Account(card)).GetProperty("paymentCategoryId").GetGuid();
        HttpStatusCode? allocated = null;
        _app.Race.When = db => db.ChangeTracker.Entries<Account>().Any(e => e.Entity.Id == card && e.State == EntityState.Modified && e.Entity.IsClosed);
        _app.Race.Race = async () => allocated = (await Api.Put($"/api/budget/2026-11/categories/{payment}", new { allocatedCents = 5_000 })).StatusCode;

        var close = await Api.Post($"/api/accounts/{card}/close", null);

        Assert.True(_app.Race.Ran);
        Assert.Equal(HttpStatusCode.OK, allocated);
        Assert.Equal(HttpStatusCode.Conflict, close.StatusCode);
        Assert.False((await Api.Account(card)).GetProperty("isClosed").GetBoolean());
        Assert.Equal((false, 5_000L), (await HiddenAsync(payment), await AllocatedAsync(payment)));
    }
}
