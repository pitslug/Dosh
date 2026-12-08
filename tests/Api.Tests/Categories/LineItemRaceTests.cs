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
/// holds it at its <see cref="Category.ItemsVersion"/>, which only <c>CategoryService</c> raises, on every change to which
/// line items the category holds (created under it, moved under or away, deleted); so such a change between that judgement
/// and the save makes the write answer 409 with nothing saved. Interleaved by hand at the write's save. Each test has its own database. All names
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
    public async Task Every_change_to_a_categorys_line_items_raises_its_version_and_an_ordinary_entry_does_not()
    {
        var (cash, target, group, other) = await ArrangeAsync();
        Assert.Equal(0, await ItemsVersionAsync(target));
        await Api.CreateTransaction(new { accountId = cash, date = "2026-11-10", amountCents = -1_000, categoryId = other });
        Assert.Equal(0, await ItemsVersionAsync(other));

        // Created under it: the first and every later one.
        var kits = await Api.CreateCategory(group, "Model kits", parentId: target);
        Assert.Equal(1, await ItemsVersionAsync(target));
        var paints = await Api.CreateCategory(group, "Paints", parentId: target);
        Assert.Equal(2, await ItemsVersionAsync(target));

        // Moved under another parent: both parents rise.
        var garden = await Api.CreateCategory(group, "Garden");
        await Api.Ok(Api.Patch($"/api/categories/{paints}", new { parentId = garden }));
        Assert.Equal((3, 1), (await ItemsVersionAsync(target), await ItemsVersionAsync(garden)));

        // Moved to the top level, and deleted: the parent it leaves rises.
        await Api.Ok(Api.Patch($"/api/categories/{paints}", new { parentId = (Guid?)null }));
        Assert.Equal(2, await ItemsVersionAsync(garden));
        await Api.Ok(Api.Delete($"/api/categories/{kits}"));
        Assert.Equal(4, await ItemsVersionAsync(target));

        // A patch that leaves the parent as it is raises nothing.
        var seeds = await Api.CreateCategory(group, "Seeds", parentId: garden);
        Assert.Equal(3, await ItemsVersionAsync(garden));
        await Api.Ok(Api.Patch($"/api/categories/{seeds}", new { parentId = garden, sortOrder = 4 }));
        Assert.Equal(3, await ItemsVersionAsync(garden));
    }

    [Fact]
    public async Task Saving_a_waiting_row_with_a_category_that_gains_a_line_item_before_the_save_answers_409()
    {
        var (cash, target, group, _) = await ArrangeAsync();
        var waiting = (await Api.Ingest(cash, new { importId = "bank:approve-race", date = "2026-11-12", amountCents = -2_500, payeeName = "Craft Shop" }))
            .GetProperty("results")[0].GetProperty("transactionId").GetGuid();
        HttpStatusCode? added = null;
        AddLineItemAtTheSave(target, group, s => added = s);

        var response = await Api.Patch($"/api/transactions/{waiting}", new { categoryId = target, approveIfReady = true });

        await AssertRefusedAndNothingLandedAsync(response, added, target);
        var row = (await _app.RowAsync(waiting))!;
        Assert.Equal((TransactionState.Uncleared, true), (row.State, row.NeedsApproval));
    }

    [Fact]
    public async Task An_undo_that_puts_a_row_back_on_a_category_that_gains_a_line_item_before_the_save_answers_409()
    {
        var (cash, target, group, _) = await ArrangeAsync();
        var row = (await Api.CreateTransaction(new { accountId = cash, date = "2026-11-10", amountCents = -1_000, categoryId = target })).Id();
        // Deleting the only row leaves the target with no history, so it may take line items again.
        var delete = UndoApp.StepOf(await Api.Ok(Api.Delete($"/api/transactions/{row}")));
        HttpStatusCode? added = null;
        AddLineItemAtTheSave(target, group, s => added = s);

        var response = await _app.UndoResponse(delete);

        await AssertRefusedAndNothingLandedAsync(response, added, target);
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

    /// <summary>
    /// The filter form of the bulk change answers <c>bulk_count_changed</c> only when a matched row changed; a clash on the
    /// category's hold is the general 409, whose words do not say the list changed.
    /// </summary>
    [Fact]
    public async Task Giving_rows_matched_by_a_filter_a_category_that_gains_a_line_item_answers_the_general_409_not_list_changed()
    {
        var (cash, target, group, other) = await ArrangeAsync();
        await Api.CreateTransaction(new { accountId = cash, date = "2026-11-10", amountCents = -1_000, categoryId = other });
        var fingerprint = (await Api.Get($"/api/transactions?category={other}")).GetProperty("fingerprint").GetString();
        HttpStatusCode? added = null;
        AddLineItemAtTheSave(target, group, s => added = s);

        var response = await Api.Post("/api/transactions/bulk",
            new { action = "setCategory", categoryId = target, filter = new { category = other.ToString() }, expectedCount = 1, fingerprint });

        Assert.True(_app.Race.Ran);
        Assert.Equal(HttpStatusCode.OK, added);
        var body = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.False(body.TryGetProperty("code", out var code) && code.GetString() == TransactionWriter.BulkCountChangedCode, body.GetRawText());
        Assert.Equal("This change clashed with another change saved at the same time. Nothing was saved; try again.", body.GetProperty("detail").GetString());
        Assert.False(await AnyRowOnAsync(target));
    }

    /// <summary>
    /// At the first save that writes a transaction with <paramref name="target"/>, adds a line item under it as
    /// <c>CategoryService</c> does (raising its <see cref="Category.ItemsVersion"/>), straight into the database: the target has
    /// history here (the payee's category comes only from history, docs/SPEC.md 4.12), which the endpoint would ask about first.
    /// </summary>
    private void AddLineItemDirectlyAtTheSave(Guid target, Guid group)
    {
        _app.Race.When = db => db.ChangeTracker.Entries<Transaction>().Any(e => e.Entity.CategoryId == target && e.State is EntityState.Added or EntityState.Modified);
        _app.Race.Race = async () => await _app.WithDbAsync(async db =>
        {
            var parent = await db.Set<Category>().SingleAsync(c => c.Id == target);
            CategoryRules.RaiseItemsVersion(parent);
            db.Add(new Category { GroupId = group, ParentId = target, Name = "Model kits" });
            await db.SaveChangesAsync();
        });
    }

    private async Task<int> RowsOnAsync(Guid categoryId)
    {
        var count = 0;
        await _app.WithDbAsync(async db => count = await db.Set<Transaction>().CountAsync(t => t.CategoryId == categoryId));
        return count;
    }

    [Fact]
    public async Task An_ingested_row_given_its_payees_category_that_gains_a_line_item_before_the_save_answers_409()
    {
        var (cash, target, group, _) = await ArrangeAsync();
        // The payee's history is on the target, so the target is its category.
        await Api.CreateTransaction(new { accountId = cash, date = "2026-11-01", amountCents = -100, payeeName = "Hobby Shop", categoryId = target });
        AddLineItemDirectlyAtTheSave(target, group);

        var response = await Api.Post($"/api/ingest/accounts/{cash}/transactions", new
        {
            source = "testbank",
            transactions = new[] { new { importId = "bank:hobby-1", date = "2026-11-12", amountCents = -2_500, payeeName = "Hobby Shop" } },
        });

        Assert.True(_app.Race.Ran);
        await TestApi.Problem(response, HttpStatusCode.Conflict);
        Assert.Equal(1, await RowsOnAsync(target));
    }

    [Fact]
    public async Task A_waiting_row_a_new_rule_gives_its_payees_category_that_gains_a_line_item_before_the_save_answers_409()
    {
        var (cash, target, group, _) = await ArrangeAsync();
        // The payee's history is on the target, so the target is its category.
        var first = await Api.CreateTransaction(new { accountId = cash, date = "2026-11-01", amountCents = -100, payeeName = "Hobby Shop", categoryId = target });
        var payeeId = first.GetProperty("payeeId").GetGuid();
        var waiting = await Budgeting.Api.Tests.Payees.PayeeRuleAutomaticTests.SeedAsync(_app, name: "HOBBY SHOP 0042", account: cash);
        AddLineItemDirectlyAtTheSave(target, group);

        var response = await Api.Post($"/api/payees/{payeeId}/rules", new { kind = "contains", text = "HOBBY SHOP" });

        Assert.True(_app.Race.Ran);
        await TestApi.Problem(response, HttpStatusCode.Conflict);
        Assert.Equal(1, await RowsOnAsync(target));
        Assert.Equal(waiting.Provisional, (await Budgeting.Api.Tests.Payees.PayeeRuleAutomaticTests.RowAsync(_app, waiting.Rows[0])).PayeeId);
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
