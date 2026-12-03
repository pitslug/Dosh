using System.Data;
using System.Net;
using Budgeting.Api.Categories;
using Budgeting.Api.Payees;
using Budgeting.Api.Tests.Undo;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Categories;

/// <summary>
/// A row never lands on a category that holds line items (docs/SPEC.md 4.9). A write that judged a category to be a leaf
/// holds it at its <see cref="Category.ItemsVersion"/>, which only <c>CategoryService</c> raises, when the category gains
/// its first line item; so a line item added (or a category moved) under it between that judgement and the save makes the
/// write answer 409 with nothing saved. Interleaved by hand at the write's save. Each test has its own database. All names
/// and figures are invented.
/// </summary>
public sealed class LineItemRaceTests : IDisposable
{
    private readonly UndoApp _app = new();
    private TestApi Api => _app.Api;

    public void Dispose() => _app.Dispose();

    /// <summary>A cash account, a category with no history (the race's target) in its own group, and another category.</summary>
    private async Task<(Guid Cash, Guid Target, Guid Group, Guid Other)> ArrangeAsync()
    {
        var cash = await Api.CreateAccount("Everyday", openingCents: 100_000, asAt: "2026-11-01");
        var group = await Api.CreateGroup("Hobbies group");
        var target = await Api.CreateCategory(group, "Hobbies");
        var other = await Api.NewCategory("Groceries");
        return (cash, target, group, other);
    }

    private async Task<int> ItemsVersionAsync(Guid categoryId)
    {
        var v = -1;
        await _app.WithDbAsync(async db => v = (await db.Set<Category>().AsNoTracking().SingleAsync(c => c.Id == categoryId)).ItemsVersion);
        return v;
    }

    private async Task<bool> AnyRowOnAsync(Guid categoryId)
    {
        var any = false;
        await _app.WithDbAsync(async db => any = await db.Set<Transaction>().AnyAsync(t => t.CategoryId == categoryId));
        return any;
    }

    /// <summary>At the first save that writes a transaction with <paramref name="target"/>, adds a line item under it.</summary>
    private void AddLineItemAtTheSave(Guid target, Guid group, Action<HttpStatusCode> added)
    {
        _app.Race.When = db => db.ChangeTracker.Entries<Transaction>().Any(e => e.Entity.CategoryId == target && e.State is EntityState.Added or EntityState.Modified);
        _app.Race.Race = async () => added((await Api.Post("/api/categories", new { groupId = group, name = "Model kits", parentId = target })).StatusCode);
    }

    private async Task AssertRefusedAndNothingLandedAsync(HttpResponseMessage response, HttpStatusCode? added, Guid target)
    {
        Assert.True(_app.Race.Ran);
        Assert.Equal(HttpStatusCode.OK, added);
        await TestApi.Problem(response, HttpStatusCode.Conflict);
        Assert.False(await AnyRowOnAsync(target));
    }

    [Fact]
    public async Task Gaining_a_first_line_item_raises_the_version_and_a_second_or_an_ordinary_entry_does_not()
    {
        var (cash, target, group, other) = await ArrangeAsync();
        Assert.Equal(0, await ItemsVersionAsync(target));
        await Api.CreateTransaction(new { accountId = cash, date = "2026-11-10", amountCents = -1_000, categoryId = other });
        Assert.Equal(0, await ItemsVersionAsync(other));

        await Api.CreateCategory(group, "Model kits", parentId: target);
        Assert.Equal(1, await ItemsVersionAsync(target));
        await Api.CreateCategory(group, "Paints", parentId: target);
        Assert.Equal(1, await ItemsVersionAsync(target));

        var second = await Api.CreateCategory(group, "Garden");
        var moved = await Api.CreateCategory(group, "Seeds");
        await Api.Ok(Api.Patch($"/api/categories/{moved}", new { parentId = second }));
        Assert.Equal(1, await ItemsVersionAsync(second));
    }

    [Fact]
    public async Task Entering_a_row_on_a_category_that_gains_a_line_item_before_the_save_answers_409()
    {
        var (cash, target, group, _) = await ArrangeAsync();
        HttpStatusCode? added = null;
        AddLineItemAtTheSave(target, group, s => added = s);

        var response = await Api.Post("/api/transactions", new { accountId = cash, date = "2026-11-10", amountCents = -1_000, categoryId = target });

        await AssertRefusedAndNothingLandedAsync(response, added, target);
    }

    [Fact]
    public async Task Changing_a_rows_category_to_one_that_gains_a_line_item_before_the_save_answers_409()
    {
        var (cash, target, group, other) = await ArrangeAsync();
        var row = (await Api.CreateTransaction(new { accountId = cash, date = "2026-11-10", amountCents = -1_000, categoryId = other })).Id();
        HttpStatusCode? added = null;
        AddLineItemAtTheSave(target, group, s => added = s);

        var response = await Api.Patch($"/api/transactions/{row}", new { categoryId = target });

        await AssertRefusedAndNothingLandedAsync(response, added, target);
    }

    [Fact]
    public async Task Giving_rows_a_category_in_bulk_that_gains_a_line_item_before_the_save_answers_409()
    {
        var (cash, target, group, other) = await ArrangeAsync();
        var row = (await Api.CreateTransaction(new { accountId = cash, date = "2026-11-10", amountCents = -1_000, categoryId = other })).Id();
        HttpStatusCode? added = null;
        AddLineItemAtTheSave(target, group, s => added = s);

        var response = await Api.Post("/api/transactions/bulk", new { action = "setCategory", ids = new[] { row }, categoryId = target });

        await AssertRefusedAndNothingLandedAsync(response, added, target);
    }

    [Fact]
    public async Task An_ingested_row_given_its_payees_category_that_gains_a_line_item_before_the_save_answers_409()
    {
        var (cash, target, group, other) = await ArrangeAsync();
        // The payee remembers the target without any row on it, so the target can still take line items.
        var first = await Api.CreateTransaction(new { accountId = cash, date = "2026-11-01", amountCents = -100, payeeName = "Hobby Shop", categoryId = other });
        await _app.WithDbAsync(async db =>
        {
            var payee = await db.Set<Payee>().SingleAsync(p => p.Id == first.GetProperty("payeeId").GetGuid());
            payee.LastCategoryId = target;
            await db.SaveChangesAsync();
        });
        HttpStatusCode? added = null;
        AddLineItemAtTheSave(target, group, s => added = s);

        var response = await Api.Post($"/api/ingest/accounts/{cash}/transactions", new
        {
            source = "testbank",
            transactions = new[] { new { importId = "bank:hobby-1", date = "2026-11-12", amountCents = -2_500, payeeName = "Hobby Shop" } },
        });

        await AssertRefusedAndNothingLandedAsync(response, added, target);
    }

    [Fact]
    public async Task Moving_a_category_under_one_that_a_row_is_being_saved_to_answers_409_for_the_row()
    {
        var (cash, target, group, _) = await ArrangeAsync();
        var seeds = await Api.CreateCategory(group, "Seeds");
        HttpStatusCode? moved = null;
        _app.Race.When = db => db.ChangeTracker.Entries<Transaction>().Any(e => e.Entity.CategoryId == target && e.State == EntityState.Added);
        _app.Race.Race = async () => moved = (await Api.Patch($"/api/categories/{seeds}", new { parentId = target })).StatusCode;

        var response = await Api.Post("/api/transactions", new { accountId = cash, date = "2026-11-10", amountCents = -1_000, categoryId = target });

        Assert.True(_app.Race.Ran);
        Assert.Equal(HttpStatusCode.OK, moved);
        await TestApi.Problem(response, HttpStatusCode.Conflict);
        Assert.False(await AnyRowOnAsync(target));
    }

    [Fact]
    public async Task A_patch_that_moves_a_category_under_another_runs_in_a_serialisable_transaction()
    {
        var (_, target, group, _) = await ArrangeAsync();
        var seeds = await Api.CreateCategory(group, "Seeds");
        _app.Levels.Clear();

        await Api.Ok(Api.Patch($"/api/categories/{seeds}", new { parentId = target }));

        Assert.Equal([IsolationLevel.Serializable], _app.Levels.Seen);
    }
}
