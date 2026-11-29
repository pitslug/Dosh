using System.Net;
using System.Text.Json;
using Budgeting.Api.Categories;

namespace Budgeting.Api.Tests.Categories;

public class CategoriesTests(TestHost host) : IClassFixture<TestHost>
{
    private readonly TestApi _api = new(host.CreateClient());

    private async Task<JsonElement> Group(Guid groupId) =>
        (await _api.Get("/api/categories")).EnumerateArray().Single(g => g.Id() == groupId);

    private async Task<JsonElement> Category(Guid id) =>
        (await _api.Get("/api/categories")).EnumerateArray()
            .SelectMany(g => g.GetProperty("categories").EnumerateArray())
            .SelectMany(c => c.GetProperty("items").EnumerateArray().Prepend(c))
            .Single(c => c.Id() == id);

    private async Task<Guid> PaymentCategoryOf(Guid accountId) => (await _api.Account(accountId)).GetProperty("paymentCategoryId").GetGuid();

    [Fact]
    public async Task Tree_nests_line_items_under_their_category_in_sort_order()
    {
        var groupId = await _api.CreateGroup("Bills");
        var utilities = await _api.CreateCategory(groupId, "Utilities");
        await _api.CreateCategory(groupId, "Gas", utilities);
        await _api.CreateCategory(groupId, "Electricity", utilities);

        var group = await Group(groupId);
        Assert.Equal("Bills", group.Str("name"));
        var category = group.GetProperty("categories").EnumerateArray().Single();
        Assert.Equal("Utilities", category.Str("name"));
        Assert.Equal("normal", category.Str("kind"));
        Assert.False(category.GetProperty("isHidden").GetBoolean());
        Assert.Equal(JsonValueKind.Null, category.GetProperty("need").ValueKind);
        Assert.Equal(new[] { "Gas", "Electricity" }, category.GetProperty("items").EnumerateArray().Select(i => i.Str("name")));
        Assert.Empty(category.GetProperty("items")[0].GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task Line_items_nest_one_level_only()
    {
        var groupId = await _api.CreateGroup("Home");
        var parent = await _api.CreateCategory(groupId, "Garden");
        var item = await _api.CreateCategory(groupId, "Plants", parent);

        var response = await _api.Post("/api/categories", new { groupId, parentId = item, name = "Seeds" });
        await TestApi.Problem(response, HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Category_with_transactions_cannot_take_line_items()
    {
        var account = await _api.CreateAccount("Line Item Cash");
        var groupId = await _api.CreateGroup("Transport");
        var fuel = await _api.CreateCategory(groupId, "Fuel");
        await _api.CreateTransaction(new { accountId = account, date = "2026-11-02", amountCents = -6000, categoryId = fuel });

        var response = await _api.Post("/api/categories", new { groupId, parentId = fuel, name = "Diesel" });
        await TestApi.Problem(response, HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Category_with_transactions_cannot_be_deleted()
    {
        var account = await _api.CreateAccount("Delete Test Cash");
        var category = await _api.NewCategory("Hobbies");
        await _api.CreateTransaction(new { accountId = account, date = "2026-11-02", amountCents = -1500, categoryId = category });

        await TestApi.Problem(await _api.Client.DeleteAsync($"/api/categories/{category}"), HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Category_with_allocations_cannot_be_deleted()
    {
        var category = await _api.NewCategory("Gifts");
        await host.WithDbAsync(async db =>
        {
            db.Add(new Allocation { CategoryId = category, Month = 202612, AmountCents = 5000 });
            await db.SaveChangesAsync();
        });

        await TestApi.Problem(await _api.Client.DeleteAsync($"/api/categories/{category}"), HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Unused_category_can_be_deleted_and_its_payees_forget_it()
    {
        var account = await _api.CreateAccount("Forget Cash");
        var spare = await _api.NewCategory("Spare");
        var row = await _api.CreateTransaction(new { accountId = account, date = "2026-11-02", amountCents = -100, categoryId = spare, payeeName = "Forgetful Fruit" });
        await _api.Ok(_api.Patch($"/api/transactions/{row.Id()}", new { categoryId = (Guid?)null }));

        var response = await _api.Client.DeleteAsync($"/api/categories/{spare}");
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var payee = (await _api.Get("/api/payees?query=Forgetful")).EnumerateArray().Single();
        Assert.Equal(JsonValueKind.Null, payee.GetProperty("lastCategoryId").ValueKind);
    }

    [Fact]
    public async Task Payment_category_cannot_be_deleted_while_its_account_exists()
    {
        var card = await _api.CreateAccount("Shell Card", group: "credit");
        var payment = await PaymentCategoryOf(card);
        await TestApi.Problem(await _api.Client.DeleteAsync($"/api/categories/{payment}"), HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Payment_category_cannot_be_hidden_while_its_account_exists()
    {
        var loan = await _api.CreateAccount("Boat loan", group: "loan",
            loan: new { rateBasisPoints = 800, repaymentCents = 30000, frequency = "monthly", nextDue = "2026-12-01" });
        var payment = await PaymentCategoryOf(loan);

        await TestApi.Problem(await _api.Patch($"/api/categories/{payment}", new { isHidden = true }), HttpStatusCode.Conflict);
        Assert.False((await Category(payment)).GetProperty("isHidden").GetBoolean());
    }

    [Fact]
    public async Task Payment_category_cannot_hold_line_items()
    {
        var card = await _api.CreateAccount("Pearl Card", group: "credit");
        var payment = await Category(await PaymentCategoryOf(card));
        var groupId = (await _api.Get("/api/categories")).EnumerateArray()
            .Single(g => g.GetProperty("categories").EnumerateArray().Any(c => c.Id() == payment.Id())).Id();

        var response = await _api.Post("/api/categories", new { groupId, parentId = payment.Id(), name = "Extra" });
        await TestApi.Problem(response, HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Payment_category_cannot_become_a_line_item()
    {
        var card = await _api.CreateAccount("Abalone Card", group: "credit");
        var payment = await PaymentCategoryOf(card);
        var groupId = await _api.CreateGroup("Holder group");
        var holder = await _api.CreateCategory(groupId, "Holder");

        await TestApi.Problem(await _api.Patch($"/api/categories/{payment}", new { parentId = holder }), HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Category_with_allocations_cannot_take_line_items()
    {
        var groupId = await _api.CreateGroup("Allocated group");
        var category = await _api.CreateCategory(groupId, "Allocated");
        await host.WithDbAsync(async db =>
        {
            db.Add(new Allocation { CategoryId = category, Month = 202612, AmountCents = 1000 });
            await db.SaveChangesAsync();
        });

        var response = await _api.Post("/api/categories", new { groupId, parentId = category, name = "Item" });
        await TestApi.Problem(response, HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Normal_category_can_be_hidden()
    {
        var category = await _api.NewCategory("Old hobby");
        var hidden = await _api.Ok(_api.Patch($"/api/categories/{category}", new { isHidden = true }));
        Assert.True(hidden.GetProperty("isHidden").GetBoolean());
    }

    [Fact]
    public async Task Line_item_moves_back_to_the_top_level_with_a_null_parent()
    {
        var groupId = await _api.CreateGroup("Kids");
        var school = await _api.CreateCategory(groupId, "School");
        var uniforms = await _api.CreateCategory(groupId, "Uniforms", school);

        var moved = await _api.Ok(_api.Send(HttpMethod.Patch, $"/api/categories/{uniforms}", "{\"parentId\":null}"));
        Assert.Equal(JsonValueKind.Null, moved.GetProperty("parentId").ValueKind);
        Assert.Equal(2, (await Group(groupId)).GetProperty("categories").GetArrayLength());
    }

    [Fact]
    public async Task Need_is_set_replaced_and_cleared()
    {
        var category = await _api.NewCategory("Groceries");

        var set = await _api.Put($"/api/categories/{category}/need", new { kind = "weekly", amountCents = 25000 });
        Assert.Equal(HttpStatusCode.NoContent, set.StatusCode);
        await _api.Put($"/api/categories/{category}/need", new { kind = "monthly", amountCents = 110000 });
        var need = (await Category(category)).GetProperty("need");
        Assert.Equal("monthly", need.Str("kind"));
        Assert.Equal(110000, need.Cents("amountCents"));

        // At most one need per category: replacing never adds a second row.
        await host.WithDbAsync(db => Task.FromResult(Assert.Single(db.Set<Need>().Where(n => n.CategoryId == category))));

        var cleared = await _api.Send(HttpMethod.Put, $"/api/categories/{category}/need", "null");
        Assert.Equal(HttpStatusCode.NoContent, cleared.StatusCode);
        Assert.Equal(JsonValueKind.Null, (await Category(category)).GetProperty("need").ValueKind);
    }

    [Fact]
    public async Task Need_goes_on_line_items_not_on_a_category_that_holds_them()
    {
        var groupId = await _api.CreateGroup("Insurance");
        var parent = await _api.CreateCategory(groupId, "Cover");
        await _api.CreateCategory(groupId, "Car cover", parent);

        var response = await _api.Put($"/api/categories/{parent}/need", new { kind = "monthly", amountCents = 9000 });
        await TestApi.Problem(response, HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Group_is_renamed()
    {
        var groupId = await _api.CreateGroup("Fun");
        var renamed = await _api.Ok(_api.Patch($"/api/category-groups/{groupId}", new { name = "Fun money", sortOrder = 40 }));
        Assert.Equal("Fun money", renamed.Str("name"));
        Assert.Equal(40, renamed.GetProperty("sortOrder").GetInt32());
    }
}
