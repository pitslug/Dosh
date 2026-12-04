using System.Net;
using System.Text.Json;
using Budgeting.Api.Categories;
using Budgeting.Api.Tests.Budget;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Categories;

/// <summary>
/// Deleting a category group (owner, 4 December 2026; docs/SPEC.md 4.9, "Deleting a group"): only a group with no categories
/// at all, hidden ones included, can be deleted; the card and loan payment groups never can. Each test has its own database.
/// Every name is invented.
/// </summary>
public class CategoryGroupDeleteTests
{
    private static async Task<JsonElement?> GroupAsync(TestApi api, Guid id) =>
        (await api.Get("/api/categories")).EnumerateArray().Where(g => g.Id() == id).Select(g => (JsonElement?)g).SingleOrDefault();

    private static async Task<string> RefusedAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == status, $"Expected {(int)status}, got {(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.GetProperty("detail").GetString()!;
    }

    [Fact]
    public async Task A_group_with_no_categories_is_deleted()
    {
        using var app = new FixedDateApp("2026-12-10");
        var group = await app.Api.CreateGroup("Spare shelf");

        var response = await app.Api.Delete($"/api/category-groups/{group}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Null(await GroupAsync(app.Api, group));
        await app.WithDbAsync(async db => Assert.False(await db.Set<CategoryGroup>().IgnoreQueryFilters().AnyAsync(g => g.Id == group)));
    }

    [Fact]
    public async Task A_group_holding_a_category_is_refused_with_words_saying_to_move_or_delete_it_first()
    {
        using var app = new FixedDateApp("2026-12-10");
        var group = await app.Api.CreateGroup("Garden");
        await app.Api.CreateCategory(group, "Seedlings");

        var detail = await RefusedAsync(await app.Api.Delete($"/api/category-groups/{group}"), HttpStatusCode.Conflict);

        Assert.Equal("Garden still holds categories. Move or delete them first.", detail);
        Assert.NotNull(await GroupAsync(app.Api, group));
    }

    [Fact]
    public async Task A_group_whose_only_category_is_hidden_still_holds_it_and_is_refused()
    {
        using var app = new FixedDateApp("2026-12-10");
        var group = await app.Api.CreateGroup("Old things");
        var old = await app.Api.CreateCategory(group, "Fax line");
        await app.Api.Ok(app.Api.Patch($"/api/categories/{old}", new { isHidden = true }));

        var detail = await RefusedAsync(await app.Api.Delete($"/api/category-groups/{group}"), HttpStatusCode.Conflict);

        Assert.Equal("Old things still holds categories. Move or delete them first.", detail);
    }

    [Fact]
    public async Task The_card_payments_group_can_never_be_deleted_even_when_it_holds_nothing()
    {
        using var app = new FixedDateApp("2026-12-10");
        // A card made and then changed into a cash account takes its payment category away, leaving the group empty.
        var card = await app.Api.CreateAccount("Spare card", group: "credit", asAt: "2026-12-01");
        await app.Api.Ok(app.Api.Patch($"/api/accounts/{card}", new { group = "cash" }));
        Guid payments = default;
        await app.WithDbAsync(async db => payments = await db.Set<CategoryGroup>().Where(g => g.SystemKind == PaymentGroupKind.CardPayments).Select(g => g.Id).SingleAsync());
        await app.WithDbAsync(async db => Assert.False(await db.Set<Category>().AnyAsync(c => c.GroupId == payments)));

        var detail = await RefusedAsync(await app.Api.Delete($"/api/category-groups/{payments}"), HttpStatusCode.Conflict);

        Assert.Equal("Credit card payments is where card payment categories are kept, so it cannot be deleted.", detail);
        Assert.NotNull(await GroupAsync(app.Api, payments));
    }

    [Fact]
    public async Task The_loan_repayments_group_can_never_be_deleted()
    {
        using var app = new FixedDateApp("2026-12-10");
        await app.Api.CreateAccount("Car loan", group: "loan", openingCents: -500_000, asAt: "2026-12-01",
            loan: new { rateBasisPoints = 700, repaymentCents = 30_000, frequency = "monthly", nextDue = "2027-01-05" });
        Guid loans = default;
        await app.WithDbAsync(async db => loans = await db.Set<CategoryGroup>().Where(g => g.SystemKind == PaymentGroupKind.LoanPayments).Select(g => g.Id).SingleAsync());
        await app.Api.Ok(app.Api.Patch($"/api/category-groups/{loans}", new { name = "Debts" }));

        var detail = await RefusedAsync(await app.Api.Delete($"/api/category-groups/{loans}"), HttpStatusCode.Conflict);

        Assert.Equal("Debts is where loan repayment categories are kept, so it cannot be deleted.", detail);
    }

    [Fact]
    public async Task An_unknown_group_is_not_found()
    {
        using var app = new FixedDateApp("2026-12-10");
        var id = Guid.NewGuid();

        var detail = await RefusedAsync(await app.Api.Delete($"/api/category-groups/{id}"), HttpStatusCode.NotFound);

        Assert.Equal($"There is no category group with id {id}.", detail);
    }

    [Fact]
    public async Task The_tree_and_the_budget_read_say_which_groups_are_payment_groups()
    {
        using var app = new FixedDateApp("2026-12-10");
        var plain = await app.Api.CreateGroup("Everyday");
        await app.Api.CreateCategory(plain, "Bread");
        await app.Api.CreateAccount("Visa", group: "credit", asAt: "2026-12-01");

        var tree = await app.Api.Get("/api/categories");
        Assert.Equal(JsonValueKind.Null, tree.EnumerateArray().Single(g => g.Id() == plain).GetProperty("systemKind").ValueKind);
        Assert.Equal("cardPayments", tree.EnumerateArray().Single(g => g.Id() != plain).Str("systemKind"));

        var month = await app.Month("2026-12");
        var groups = month.GetProperty("groups").EnumerateArray().ToList();
        Assert.Equal(JsonValueKind.Null, groups.Single(g => g.Id() == plain).GetProperty("systemKind").ValueKind);
        Assert.Equal("cardPayments", groups.Single(g => g.Id() != plain).Str("systemKind"));
    }

    [Fact]
    public async Task A_group_with_no_categories_is_in_the_budget_read()
    {
        using var app = new FixedDateApp("2026-12-10");
        var empty = await app.Api.CreateGroup("To fill");

        var month = await app.Month("2026-12");

        var group = month.GetProperty("groups").EnumerateArray().Single(g => g.Id() == empty);
        Assert.Equal(0, group.GetProperty("categories").GetArrayLength());
    }
}
