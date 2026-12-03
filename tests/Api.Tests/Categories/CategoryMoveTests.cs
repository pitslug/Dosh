using System.Net;
using System.Text.Json;
using Budgeting.Api.Categories;
using Budgeting.Api.Tests.Budget;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Categories;

/// <summary>
/// Moving a category with <c>PATCH /categories/{id}</c> (<c>parentId</c> and <c>groupId</c>), as the category window uses
/// it. Figures are read through a <see cref="FixedDateApp"/> each. All names and figures are invented.
/// </summary>
public class CategoryMoveTests
{
    private const string Today = "2026-11-20";

    private static Task<HttpResponseMessage> Move(TestApi api, Guid id, object body) => api.Patch($"/api/categories/{id}", body);

    private static Task<HttpResponseMessage> MoveRaw(TestApi api, Guid id, string json) => api.Send(HttpMethod.Patch, $"/api/categories/{id}", json);

    private static JsonElement GroupIn(JsonElement month, Guid id) => month.GetProperty("groups").EnumerateArray().Single(g => g.Id() == id);

    private static string FiguresText(JsonElement figures) =>
        string.Join("|", new[] { "neededCents", "allocatedCents", "activityCents", "availableCents", "underfundedCents" }.Select(f => figures.Cents(f)));

    [Fact]
    public async Task A_category_with_transactions_allocations_and_a_need_becomes_a_line_item_in_another_group_and_keeps_all_three()
    {
        using var app = new FixedDateApp(Today);
        var api = app.Api;
        var cash = await api.CreateAccount("Everyday", openingCents: 200_000, asAt: "2026-11-01");
        var pets = await api.CreateGroup("Pets");
        var vet = await api.CreateCategory(pets, "Vet");
        var home = await api.CreateGroup("Home");
        var animals = await api.CreateCategory(home, "Animals");
        await app.SetNeed(vet, "monthly", 30_000);
        await app.Allocate("2026-11", vet, 25_000);
        await api.CreateTransaction(new { accountId = cash, date = "2026-11-05", amountCents = -8_000, categoryId = vet });
        var before = await app.Month("2026-11");
        var vetBefore = FiguresText(before.Figures(vet));
        var steps = 0;
        await app.WithDbAsync(async db => steps = await db.Set<Budgeting.Api.Undo.UndoStep>().CountAsync());

        var moved = await api.Ok(Move(api, vet, new { parentId = animals }));

        Assert.Equal(animals, moved.GetProperty("parentId").GetGuid());
        Assert.Equal(home, moved.GetProperty("groupId").GetGuid());
        Assert.Equal("monthly", moved.GetProperty("need").Str("kind"));
        var after = await app.Month("2026-11");
        Assert.Equal(vetBefore, FiguresText(after.Figures(vet)));
        Assert.Equal(vet, Assert.Single(after.CategoryIn(animals).GetProperty("items").EnumerateArray()).Id());
        var parent = after.Figures(animals);
        Assert.Equal(25_000, parent.Cents("allocatedCents"));
        Assert.Equal(-8_000, parent.Cents("activityCents"));
        Assert.Equal(17_000, parent.Cents("availableCents"));
        Assert.Equal(30_000, parent.Cents("neededCents"));
        Assert.Equal(17_000, GroupIn(after, home).GetProperty("totals").Cents("availableCents"));
        Assert.Equal(0, GroupIn(after, pets).GetProperty("totals").Cents("availableCents"));
        Assert.Equal(before.Cents("unallocatedCents"), after.Cents("unallocatedCents"));
        var rows = (await api.Get($"/api/categories/{vet}/transactions")).EnumerateArray().ToList();
        Assert.Equal(-8_000, Assert.Single(rows).Cents("amountCents"));
        // A move is not an undoable write: it records no step.
        await app.WithDbAsync(async db => Assert.Equal(steps, await db.Set<Budgeting.Api.Undo.UndoStep>().CountAsync()));
    }

    [Fact]
    public async Task A_moved_category_lands_last_in_its_new_place_whatever_its_old_sort_order()
    {
        using var app = new FixedDateApp(Today);
        var api = app.Api;
        var from = await api.CreateGroup("Garden");
        await api.CreateCategory(from, "Mulch");
        await api.CreateCategory(from, "Seeds");
        var tools = await api.CreateCategory(from, "Tools");
        var to = await api.CreateGroup("Shed");
        var oil = await api.CreateCategory(to, "Oil");
        var bolts = await api.CreateCategory(to, "Bolts");
        Assert.Equal(2, (await api.Ok(Move(api, tools, new { sortOrder = 2 }))).GetProperty("sortOrder").GetInt32());

        var moved = await api.Ok(Move(api, tools, new { groupId = to }));

        Assert.Equal(2, moved.GetProperty("sortOrder").GetInt32());
        // Under a parent: last among its line items.
        await api.CreateCategory(to, "Spanners", oil);
        await api.CreateCategory(to, "Sockets", oil);
        var item = await api.Ok(Move(api, bolts, new { parentId = oil }));
        Assert.Equal(2, item.GetProperty("sortOrder").GetInt32());
    }

    [Fact]
    public async Task A_category_moved_to_the_end_of_a_group_whose_last_sort_order_is_low_still_lands_after_every_sibling()
    {
        using var app = new FixedDateApp(Today);
        var api = app.Api;
        var from = await api.CreateGroup("Hobbies");
        var golf = await api.CreateCategory(from, "Golf");
        await Move(api, golf, new { sortOrder = 9 });
        var to = await api.CreateGroup("Fun");
        await api.CreateCategory(to, "Movies");
        await api.CreateCategory(to, "Zoo");

        var moved = await api.Ok(Move(api, golf, new { groupId = to }));

        // Kept at 9 it would sort after Zoo only by accident of the number; last means one after the highest sibling.
        Assert.Equal(2, moved.GetProperty("sortOrder").GetInt32());
    }

    [Fact]
    public async Task A_move_that_sends_its_own_sort_order_keeps_it_and_a_patch_that_leaves_the_place_alone_keeps_the_number()
    {
        using var app = new FixedDateApp(Today);
        var api = app.Api;
        var group = await api.CreateGroup("Travel");
        var flights = await api.CreateCategory(group, "Flights");
        await api.CreateCategory(group, "Hotels");
        var other = await api.CreateGroup("Holidays");
        await api.CreateCategory(other, "Camping");

        Assert.Equal(0, (await api.Ok(Move(api, flights, new { groupId = group }))).GetProperty("sortOrder").GetInt32());
        Assert.Equal(0, (await api.Ok(Move(api, flights, new { groupId = other, sortOrder = 0 }))).GetProperty("sortOrder").GetInt32());
    }

    [Fact]
    public async Task A_line_item_becomes_a_category_in_a_group_with_a_null_parent_and_a_group_id()
    {
        using var app = new FixedDateApp(Today);
        var api = app.Api;
        var kids = await api.CreateGroup("Kids");
        var school = await api.CreateCategory(kids, "School");
        var uniforms = await api.CreateCategory(kids, "Uniforms", school);
        await app.Allocate("2026-11", uniforms, 4_000);
        var clothes = await api.CreateGroup("Clothes");

        var moved = await api.Ok(MoveRaw(api, uniforms, $"{{\"parentId\":null,\"groupId\":\"{clothes}\"}}"));

        Assert.Equal(JsonValueKind.Null, moved.GetProperty("parentId").ValueKind);
        Assert.Equal(clothes, moved.GetProperty("groupId").GetGuid());
        var month = await app.Month("2026-11");
        Assert.Contains(GroupIn(month, clothes).GetProperty("categories").EnumerateArray(), c => c.Id() == uniforms);
        Assert.Equal(4_000, month.Figures(uniforms).Cents("allocatedCents"));
        Assert.Empty(month.CategoryIn(school).GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task A_category_with_line_items_moves_to_another_group_with_them()
    {
        using var app = new FixedDateApp(Today);
        var api = app.Api;
        var a = await api.CreateGroup("Group A");
        var car = await api.CreateCategory(a, "Car");
        var tyres = await api.CreateCategory(a, "Tyres", car);
        var b = await api.CreateGroup("Group B");

        await api.Ok(Move(api, car, new { groupId = b }));

        await app.WithDbAsync(async db => Assert.Equal(b, (await db.Set<Category>().SingleAsync(c => c.Id == tyres)).GroupId));
    }

    [Fact]
    public async Task The_refusals_say_why_in_these_words()
    {
        using var app = new FixedDateApp(Today);
        var api = app.Api;
        var cash = await api.CreateAccount("Refusal cash", openingCents: 10_000, asAt: "2026-11-01");
        var group = await api.CreateGroup("Refusals");
        var parent = await api.CreateCategory(group, "Has items");
        await api.CreateCategory(group, "An item", parent);
        var spent = await api.CreateCategory(group, "Spent on");
        await api.CreateTransaction(new { accountId = cash, date = "2026-11-03", amountCents = -500, categoryId = spent });
        var allocated = await api.CreateCategory(group, "Allocated to");
        await app.Allocate("2026-11", allocated, 700);
        var needed = await api.CreateCategory(group, "Needs money");
        await app.SetNeed(needed, "weekly", 1_000);
        var plain = await api.CreateCategory(group, "Plain");
        var card = await api.CreateAccount("Refusal card", group: "credit");
        var payment = (await api.Account(card)).GetProperty("paymentCategoryId").GetGuid();

        async Task Refused(Guid id, object body, HttpStatusCode status, string words) =>
            Assert.Equal(words, await TestApi.Problem(await Move(api, id, body), status));

        await Refused(parent, new { parentId = plain }, HttpStatusCode.Conflict, "Has items holds line items of its own, so it cannot become a line item.");
        await Refused(plain, new { parentId = spent }, HttpStatusCode.Conflict, "Spent on already has transactions or allocations, so it cannot hold line items.");
        await Refused(plain, new { parentId = allocated }, HttpStatusCode.Conflict, "Allocated to already has transactions or allocations, so it cannot hold line items.");
        await Refused(plain, new { parentId = needed }, HttpStatusCode.Conflict, "Needs money has a Needed amount. Remove it before adding line items.");
        await Refused(payment, new { parentId = plain }, HttpStatusCode.Conflict, "Refusal card is a payment category, so it cannot be a line item.");
        await Refused(plain, new { parentId = payment }, HttpStatusCode.Conflict, "Refusal card is a payment category, so it cannot hold line items.");
        await Refused(plain, new { parentId = plain }, HttpStatusCode.BadRequest, "A category cannot hold itself.");
    }

    [Fact]
    public async Task A_category_whose_need_by_a_date_is_set_cannot_take_line_items()
    {
        using var app = new FixedDateApp(Today);
        var api = app.Api;
        var group = await api.CreateGroup("Dated");
        var rates = await api.CreateCategory(group, "Rates");
        await app.MonthlyBill("Council rates", rates, 40_000, 15, "2026-12-15");
        var plain = await api.CreateCategory(group, "Water");

        var words = await TestApi.Problem(await Move(api, plain, new { parentId = rates }), HttpStatusCode.Conflict);

        Assert.Equal("Rates has a need by a date. Move it to another category before adding line items.", words);
    }
}
