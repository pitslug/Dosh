using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Budgeting.Api.Categories;
using Budgeting.Api.Payees;
using Budgeting.Api.Scheduled;
using Budgeting.Api.Tests.Budget;
using Budgeting.Api.Tests.Budgets;
using Budgeting.Api.Tests.Undo;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Categories;

/// <summary>
/// "Name what is there" (owner, 2 December 2026; docs/SPEC.md 4.9): adding a line item under a category with history, or
/// moving one there, with <c>holdExistingAs</c>. The category with the history becomes the first line item under a new
/// parent that takes its name and place. Each test has a database of its own. All names and figures are invented.
/// </summary>
public class NameWhatIsThereTests
{
    private const string Today = "2026-11-20";
    private const string HistoryCode = "category_has_history";
    private static readonly string[] Months = ["2026-10", "2026-11", "2026-12", "2027-01"];

    private static string FiguresText(JsonElement figures) =>
        string.Join("|", new[] { "neededCents", "allocatedCents", "activityCents", "availableCents", "underfundedCents" }.Select(f => figures.Cents(f)));

    private static JsonElement GroupIn(JsonElement month, Guid id) => month.GetProperty("groups").EnumerateArray().Single(g => g.Id() == id);

    /// <summary>
    /// Everything a month read says outside the category tree (the header's figures, Needed and Underfunded included, the
    /// buffer, coming up, the whole budget's panel with its categories by id and no names), and one group's whole totals (status and
    /// funded weeks included).
    /// </summary>
    private static string MonthText(JsonElement month, Guid group)
    {
        var top = JsonNode.Parse(month.GetRawText())!.AsObject();
        top.Remove("groups");
        // The history takes a new name, which orders the panel's lines when their figures are equal: its lines are compared by id.
        var whole = top["wholeBudget"]!.AsObject();
        foreach (var level in whole["levels"]!.AsArray().Append(whole["save"]).OfType<JsonObject>())
        {
            var items = level["items"]!.AsArray().Select(i => i!.DeepClone().AsObject()).OrderBy(i => (string?)i["categoryId"], StringComparer.Ordinal).ToList();
            foreach (var item in items) item.Remove("name");
            level["items"] = new JsonArray([.. items]);
        }
        return top.ToJsonString() + "#" + GroupIn(month, group).GetProperty("totals").GetRawText();
    }

    /// <summary>
    /// A Runway read: periods, pays and every row's figures and cells by category id, names left out; the row of
    /// <paramref name="skip"/> (a new parent) left out too.
    /// </summary>
    private static async Task<string> RunwayText(FixedDateApp app, string scale, Guid? skip = null)
    {
        var runway = JsonNode.Parse((await app.Api.Get($"/api/budget/2026-11/runway?scale={scale}")).GetRawText())!.AsObject();
        var rows = runway["rows"]!.AsArray().Select(r => r!.AsObject())
            .Where(r => Guid.Parse((string)r["categoryId"]!) != skip)
            .Select(r => $"{r["categoryId"]}:{r["isParent"]}:{r["availableCents"]}:{r["cells"]!.ToJsonString()}")
            .Order(StringComparer.Ordinal);
        runway.Remove("rows");
        return runway.ToJsonString() + "#" + string.Join("\n", rows);
    }

    /// <summary>One Runway row's figures and cells, without its id or name.</summary>
    private static async Task<string> RunwayRow(FixedDateApp app, string scale, Guid id)
    {
        var row = (await app.Api.Get($"/api/budget/2026-11/runway?scale={scale}")).GetProperty("rows").EnumerateArray().Single(r => r.GetProperty("categoryId").GetGuid() == id);
        return $"{row.Cents("availableCents")}:{row.GetProperty("cells").GetRawText()}";
    }

    /// <summary>A category with transactions (one a split line), allocations in three months, a monthly need and a payee that remembers it.</summary>
    private sealed record Setup(FixedDateApp App, Guid Cash, Guid Group, Guid Car, Guid Other);

    private static async Task<Setup> CarWithHistoryAsync()
    {
        var app = new FixedDateApp(Today);
        var api = app.Api;
        var cash = await api.CreateAccount("Everyday", openingCents: 500_000, asAt: "2026-10-01");
        var group = await api.CreateGroup("Transport");
        await api.CreateCategory(group, "Bus");
        var car = await api.CreateCategory(group, "Car");
        var other = await api.CreateCategory(group, "Parking");
        await app.SetNeed(car, "monthly", 30_000);
        await app.Allocate("2026-10", car, 20_000);
        await app.Allocate("2026-11", car, 25_000);
        await app.Allocate("2026-12", car, 30_000);
        await api.CreateTransaction(new { accountId = cash, date = "2026-10-08", amountCents = -12_000, categoryId = car, payeeName = "Servo" });
        await api.CreateTransaction(new { accountId = cash, date = "2026-11-04", amountCents = -40_000, categoryId = car, payeeName = "Servo" });
        await api.CreateTransaction(new
        {
            accountId = cash, date = "2026-11-10", amountCents = -5_000, payeeName = "Corner shop",
            splits = new[] { new { categoryId = car, amountCents = -3_000 }, new { categoryId = other, amountCents = -2_000 } },
        });
        return new Setup(app, cash, group, car, other);
    }

    private static async Task<Dictionary<string, string>> MonthsAsync(FixedDateApp app, Guid group)
    {
        var texts = new Dictionary<string, string>();
        foreach (var month in Months) texts[month] = MonthText(await app.Month(month), group);
        return texts;
    }

    private static async Task<Dictionary<string, string>> FiguresOfAsync(FixedDateApp app, Guid id)
    {
        var texts = new Dictionary<string, string>();
        foreach (var month in Months) texts[month] = (await app.Month(month)).Figures(id).GetRawText();
        return texts;
    }

    private static async Task<Category> RowAsync(FixedDateApp app, Guid id)
    {
        Category? row = null;
        await app.WithDbAsync(async db => row = await db.Set<Category>().AsNoTracking().SingleAsync(c => c.Id == id));
        return row!;
    }

    // ---- Without the field: the refusal stands, with a code ----

    [Fact]
    public async Task Without_the_field_adding_or_moving_under_a_category_with_history_is_refused_as_before_with_a_code()
    {
        using var app = new FixedDateApp(Today);
        var api = app.Api;
        var cash = await api.CreateAccount("Refusal cash", openingCents: 10_000, asAt: "2026-11-01");
        var group = await api.CreateGroup("History");
        var spent = await api.CreateCategory(group, "Spent on");
        await api.CreateTransaction(new { accountId = cash, date = "2026-11-03", amountCents = -500, categoryId = spent });
        var allocated = await api.CreateCategory(group, "Allocated to");
        await app.Allocate("2026-11", allocated, 700);
        var needed = await api.CreateCategory(group, "Needs money");
        await app.SetNeed(needed, "weekly", 1_000);
        var dated = await api.CreateCategory(group, "Rates");
        await app.MonthlyBill("Council rates", dated, 40_000, 15, "2026-12-15");
        var plain = await api.CreateCategory(group, "Plain");

        foreach (var (parent, words) in new[]
                 {
                     (spent, "Spent on already has transactions or allocations, so it cannot hold line items."),
                     (allocated, "Allocated to already has transactions or allocations, so it cannot hold line items."),
                     (needed, "Needs money has a Needed amount. Remove it before adding line items."),
                     (dated, "Rates has a need by a date. Move it to another category before adding line items."),
                 })
        {
            Assert.Equal(words, await UndoApp.Refused(await api.Post("/api/categories", new { groupId = group, parentId = parent, name = BudgetKit.Name("New") }),
                HttpStatusCode.Conflict, HistoryCode));
            Assert.Equal(words, await UndoApp.Refused(await api.Patch($"/api/categories/{plain}", new { parentId = parent }), HttpStatusCode.Conflict, HistoryCode));
        }
    }

    // ---- With the field: adding a line item ----

    [Fact]
    public async Task Adding_a_line_item_with_a_name_for_what_is_there_makes_the_category_its_first_line_item_under_a_new_parent_of_its_name()
    {
        var s = await CarWithHistoryAsync();
        using var app = s.App;
        var api = app.Api;
        var carBefore = await RowAsync(app, s.Car);
        await app.WithDbAsync(async db =>
        {
            // An imported category keeps its source id: give it one as an import would.
            (await db.Set<Category>().SingleAsync(c => c.Id == s.Car)).ExternalId = "src-car";
            await db.SaveChangesAsync();
        });

        var created = await api.Ok(api.Post("/api/categories", new { groupId = s.Group, parentId = s.Car, name = "Fuel", holdExistingAs = "Car running" }));

        var parentId = created.GetProperty("parentId").GetGuid();
        Assert.NotEqual(s.Car, parentId);
        Assert.Equal("Fuel", created.Str("name"));
        Assert.Equal(s.Group, created.GetProperty("groupId").GetGuid());
        var parent = await RowAsync(app, parentId);
        Assert.Equal(("Car", s.Group, (Guid?)null, carBefore.SortOrder, CategoryKind.Normal, false, (string?)null),
            (parent.Name, parent.GroupId, parent.ParentId, parent.SortOrder, parent.Kind, parent.IsHidden, parent.ExternalId));
        var car = await RowAsync(app, s.Car);
        Assert.Equal(("Car running", parentId, s.Group, "src-car"), (car.Name, car.ParentId, car.GroupId, car.ExternalId));

        var tree = await api.Get("/api/categories");
        var node = tree.EnumerateArray().Single(g => g.Id() == s.Group).GetProperty("categories").EnumerateArray().Single(c => c.Id() == parentId);
        Assert.Equal("Car", node.Str("name"));
        Assert.Equal(JsonValueKind.Null, node.GetProperty("need").ValueKind);
        Assert.Equal(new[] { (s.Car, "Car running"), (created.Id(), "Fuel") },
            node.GetProperty("items").EnumerateArray().Select(i => (i.Id(), i.Str("name")!)).ToArray());
        Assert.Equal("monthly", node.GetProperty("items")[0].GetProperty("need").Str("kind"));
        Assert.DoesNotContain(tree.EnumerateArray().SelectMany(g => g.GetProperty("categories").EnumerateArray()), c => c.Id() == s.Car);

        await app.WithDbAsync(async db =>
        {
            Assert.Equal(3, await db.Set<Transaction>().CountAsync(t => t.CategoryId == s.Car));
            Assert.Equal(1, await db.Set<Transaction>().CountAsync(t => t.CategoryId == s.Car && t.SplitParentId != null));
            Assert.Equal(3, await db.Set<Allocation>().CountAsync(a => a.CategoryId == s.Car));
            Assert.Equal(0, await db.Set<Allocation>().CountAsync(a => a.CategoryId == parentId));
            Assert.Equal(30_000, (await db.Set<Need>().SingleAsync(n => n.CategoryId == s.Car)).AmountCents);
            Assert.False(await db.Set<Need>().AnyAsync(n => n.CategoryId == parentId));
        });
    }

    [Fact]
    public async Task A_need_by_a_date_stays_with_the_category_that_now_holds_what_is_there()
    {
        using var app = new FixedDateApp(Today);
        var api = app.Api;
        var group = await api.CreateGroup("Home");
        var rates = await api.CreateCategory(group, "Rates");
        var bill = await app.MonthlyBill("Council rates", rates, 40_000, 15, "2026-12-15");

        var created = await api.Ok(api.Post("/api/categories", new { groupId = group, parentId = rates, name = "Water", holdExistingAs = "Council" }));

        var parentId = created.GetProperty("parentId").GetGuid();
        await app.WithDbAsync(async db => Assert.Equal(rates, (await db.Set<ScheduledItem>().SingleAsync(i => i.Id == bill)).CategoryId));
        var rows = (await RowAsync(app, rates), await RowAsync(app, parentId));
        Assert.Equal(("Council", parentId, "Rates"), (rows.Item1.Name, rows.Item1.ParentId, rows.Item2.Name));
    }

    [Fact]
    public async Task Every_months_figures_are_unchanged_after_naming_what_is_there_on_an_add()
    {
        var s = await CarWithHistoryAsync();
        using var app = s.App;
        var before = await MonthsAsync(app, s.Group);
        var carBefore = await FiguresOfAsync(app, s.Car);
        var runwayBefore = new[] { await RunwayText(app, "week"), await RunwayText(app, "month") };
        var carRunway = await RunwayRow(app, "week", s.Car);

        var created = await app.Api.Ok(app.Api.Post("/api/categories", new { groupId = s.Group, parentId = s.Car, name = "Fuel", holdExistingAs = "Car running" }));

        var parentId = created.GetProperty("parentId").GetGuid();
        Assert.Equal(before, await MonthsAsync(app, s.Group));
        Assert.Equal(carBefore, await FiguresOfAsync(app, s.Car));
        // The new parent's figures are its items' sums: the history item's, the new item being empty (its Needed is zero).
        Assert.Equal(carBefore, await FiguresOfAsync(app, parentId));
        Assert.Equal(runwayBefore, new[] { await RunwayText(app, "week", parentId), await RunwayText(app, "month", parentId) });
        Assert.Equal(carRunway, await RunwayRow(app, "week", parentId));
    }

    [Fact]
    public async Task A_weekly_need_the_monthly_buffer_counts_is_counted_the_same_after_naming_what_is_there()
    {
        var s = await CarWithHistoryAsync();
        using var app = s.App;
        var api = app.Api;
        await app.SetNeed(s.Car, "weekly", 8_000);
        var buffer = await api.CreateCategory(s.Group, "Smoothing");
        await api.Ok(api.Patch($"/api/categories/{buffer}", new { isMonthlyBuffer = true }));
        var before = await MonthsAsync(app, s.Group);
        var month = await app.Month("2026-12");
        Assert.True(month.GetProperty("buffer").GetProperty("inEffect").GetBoolean());
        Assert.Contains(month.GetProperty("buffer").GetProperty("parts").EnumerateArray(), p => p.GetProperty("categoryId").GetGuid() == s.Car);
        var bufferBefore = await FiguresOfAsync(app, buffer);

        await api.Ok(api.Post("/api/categories", new { groupId = s.Group, parentId = s.Car, name = "Fuel", holdExistingAs = "Car running" }));

        Assert.Equal(before, await MonthsAsync(app, s.Group));
        Assert.Equal(bufferBefore, await FiguresOfAsync(app, buffer));
    }

    [Fact]
    public async Task An_allocation_undo_step_recorded_before_naming_what_is_there_still_undoes_after_it()
    {
        var s = await CarWithHistoryAsync();
        using var app = s.App;
        var api = app.Api;
        var before = await MonthsAsync(app, s.Group);
        var step = UndoApp.StepOf(await api.Ok(api.Put($"/api/budget/2026-11/categories/{s.Car}", new { allocatedCents = 31_000 })));

        await api.Ok(api.Post("/api/categories", new { groupId = s.Group, parentId = s.Car, name = "Fuel", holdExistingAs = "Car running" }));
        Assert.Equal(31_000, (await app.Month("2026-11")).Figures(s.Car).Cents("allocatedCents"));

        var undone = await api.Ok(api.Post($"/api/undo-steps/{step}/undo", null));

        Assert.True(undone.GetProperty("isUndone").GetBoolean());
        Assert.Equal(25_000, (await app.Month("2026-11")).Figures(s.Car).Cents("allocatedCents"));
        Assert.Equal(before, await MonthsAsync(app, s.Group));
    }

    // ---- With the field: moving a category under ----

    [Fact]
    public async Task Moving_a_category_under_one_with_history_with_a_name_for_what_is_there_keeps_both_histories_and_every_figure()
    {
        var s = await CarWithHistoryAsync();
        using var app = s.App;
        var api = app.Api;
        await app.Allocate("2026-11", s.Other, 6_000);
        var before = await MonthsAsync(app, s.Group);
        var carBefore = await FiguresOfAsync(app, s.Car);
        var parkingBefore = await FiguresOfAsync(app, s.Other);
        var carRow = await RowAsync(app, s.Car);

        var moved = await api.Ok(api.Patch($"/api/categories/{s.Other}", new { parentId = s.Car, holdExistingAs = "Car running" }));

        Assert.Equal(s.Other, moved.Id());
        Assert.Equal("Parking", moved.Str("name"));
        var parentId = moved.GetProperty("parentId").GetGuid();
        var parent = await RowAsync(app, parentId);
        Assert.Equal(("Car", (Guid?)null, carRow.SortOrder), (parent.Name, parent.ParentId, parent.SortOrder));
        Assert.Equal(("Car running", parentId), ((await RowAsync(app, s.Car)).Name, (await RowAsync(app, s.Car)).ParentId));
        var node = (await app.Month("2026-11")).CategoryIn(parentId);
        Assert.Equal(new[] { s.Car, s.Other }, node.GetProperty("items").EnumerateArray().Select(i => i.Id()).ToArray());

        Assert.Equal(before, await MonthsAsync(app, s.Group));
        Assert.Equal(carBefore, await FiguresOfAsync(app, s.Car));
        Assert.Equal(parkingBefore, await FiguresOfAsync(app, s.Other));
        await app.WithDbAsync(async db =>
        {
            Assert.Equal(3, await db.Set<Transaction>().CountAsync(t => t.CategoryId == s.Car));
            Assert.Equal(1, await db.Set<Transaction>().CountAsync(t => t.CategoryId == s.Other));
            Assert.Equal(3, await db.Set<Allocation>().CountAsync(a => a.CategoryId == s.Car));
            Assert.True(await db.Set<Need>().AnyAsync(n => n.CategoryId == s.Car));
        });
    }

    [Fact]
    public async Task A_category_moved_from_another_group_arrives_in_the_new_parents_group()
    {
        var s = await CarWithHistoryAsync();
        using var app = s.App;
        var api = app.Api;
        var elsewhere = await api.CreateGroup("Elsewhere");
        var tolls = await api.CreateCategory(elsewhere, "Tolls");

        var moved = await api.Ok(api.Patch($"/api/categories/{tolls}", new { parentId = s.Car, holdExistingAs = "Car running" }));

        Assert.Equal(s.Group, moved.GetProperty("groupId").GetGuid());
        Assert.Equal("Car", (await RowAsync(app, moved.GetProperty("parentId").GetGuid())).Name);
    }

    // ---- Names ----

    [Fact]
    public async Task The_name_for_what_is_there_follows_the_one_name_rule_and_nothing_is_saved_when_it_is_refused()
    {
        var s = await CarWithHistoryAsync();
        using var app = s.App;
        var api = app.Api;
        var start = await SnapshotAsync(app);

        async Task<string> AddRefused(object body, HttpStatusCode status) =>
            await UndoApp.Refused(await api.Post("/api/categories", body), status, null);

        Assert.Equal("There is already a category called Bus (in Transport). Names are used once.",
            await AddRefused(new { groupId = s.Group, parentId = s.Car, name = "Fuel", holdExistingAs = "bus" }, HttpStatusCode.Conflict));
        // The new parent keeps the old name, so the name for what is there cannot be it.
        Assert.Equal("There is already a category called Car (in Transport). Names are used once.",
            await AddRefused(new { groupId = s.Group, parentId = s.Car, name = "Fuel", holdExistingAs = "Car" }, HttpStatusCode.Conflict));
        Assert.Equal("A name is required.",
            await AddRefused(new { groupId = s.Group, parentId = s.Car, name = "Fuel", holdExistingAs = "  " }, HttpStatusCode.BadRequest));
        Assert.Equal("Fuel is the new line item's name too. Names are used once.",
            await AddRefused(new { groupId = s.Group, parentId = s.Car, name = "Fuel", holdExistingAs = "fuel" }, HttpStatusCode.Conflict));
        Assert.Equal("There is already a category called Parking (in Transport). Names are used once.",
            await UndoApp.Refused(await api.Patch($"/api/categories/{s.Other}", new { parentId = s.Car, holdExistingAs = "Parking" }), HttpStatusCode.Conflict, null));
        Assert.Equal("A name is required.",
            await UndoApp.Refused(await api.Patch($"/api/categories/{s.Other}", new { parentId = s.Car, holdExistingAs = "" }), HttpStatusCode.BadRequest, null));

        Assert.Equal(start, await SnapshotAsync(app));
        Assert.Equal(("Car", (Guid?)null), ((await RowAsync(app, s.Car)).Name, (await RowAsync(app, s.Car)).ParentId));
    }

    private sealed record AppDbSnapshot(int Categories);

    private static async Task<AppDbSnapshot> SnapshotAsync(FixedDateApp app)
    {
        var count = 0;
        await app.WithDbAsync(async db => count = await db.Set<Category>().CountAsync());
        return new AppDbSnapshot(count);
    }

    // ---- What may not ----

    [Fact]
    public async Task The_field_is_refused_where_it_cannot_apply()
    {
        var s = await CarWithHistoryAsync();
        using var app = s.App;
        var api = app.Api;
        var card = await api.CreateAccount("Refusal card", group: "credit");
        var payment = (await api.Account(card)).GetProperty("paymentCategoryId").GetGuid();
        await app.Allocate("2026-11", payment, 1_000);
        var buffer = await api.CreateCategory(s.Group, "Spare");
        await app.Allocate("2026-11", buffer, 1_000);
        await api.Ok(api.Patch($"/api/categories/{buffer}", new { isMonthlyBuffer = true }));
        var hidden = await api.CreateCategory(s.Group, "Old hobby");
        await app.Allocate("2026-11", hidden, 1_000);
        await app.HideHoldingMoneyAsync(hidden);
        var empty = await api.CreateCategory(s.Group, "Empty");
        var item = await api.CreateCategory(s.Group, "An item", empty);
        var plain = await api.CreateCategory(s.Group, "Plain");
        var nothing = await api.CreateCategory(s.Group, "Nothing yet");
        var start = await SnapshotAsync(app);

        async Task Refused(Guid parent, HttpStatusCode status, string? code, string words)
        {
            Assert.Equal(words, await UndoApp.Refused(
                await api.Post("/api/categories", new { groupId = s.Group, parentId = parent, name = BudgetKit.Name("New"), holdExistingAs = BudgetKit.Name("Held") }),
                status, code));
            Assert.Equal(words, await UndoApp.Refused(
                await api.Patch($"/api/categories/{plain}", new { parentId = parent, holdExistingAs = BudgetKit.Name("Held") }), status, code));
        }

        await Refused(payment, HttpStatusCode.Conflict, null, "Refusal card is a payment category, so it cannot hold line items.");
        await Refused(buffer, HttpStatusCode.Conflict, "buffer_takes_no_items", "Spare is the monthly buffer, so it cannot hold line items.");
        await Refused(hidden, HttpStatusCode.Conflict, null, "Old hobby is hidden. Show it before naming a line item to hold what is there.");
        await Refused(item, HttpStatusCode.BadRequest, null, "An item is already a line item. Categories nest one level only.");
        await Refused(nothing, HttpStatusCode.BadRequest, "category_has_no_history",
            "Nothing yet has no transactions, allocations or need to hold. Send it without holdExistingAs.");
        // A category that already holds line items has nothing of its own to hold either.
        await Refused(empty, HttpStatusCode.BadRequest, "category_has_no_history",
            "Empty has no transactions, allocations or need to hold. Send it without holdExistingAs.");

        // Without a parent the field has nothing to act on.
        Assert.Equal("holdExistingAs goes with parentId: the category whose history it holds.",
            await UndoApp.Refused(await api.Post("/api/categories", new { groupId = s.Group, name = "Loose", holdExistingAs = "Held" }), HttpStatusCode.BadRequest, null));
        Assert.Equal("holdExistingAs goes with parentId: the category whose history it holds.",
            await UndoApp.Refused(await api.Patch($"/api/categories/{plain}", new { holdExistingAs = "Held" }), HttpStatusCode.BadRequest, null));
        Assert.Equal("holdExistingAs goes with parentId: the category whose history it holds.",
            await UndoApp.Refused(await api.Send(HttpMethod.Patch, $"/api/categories/{plain}", "{\"parentId\":null,\"holdExistingAs\":\"Held\"}"), HttpStatusCode.BadRequest, null));

        Assert.Equal(start, await SnapshotAsync(app));
    }

    [Fact]
    public async Task A_parent_from_another_budget_answers_as_an_unknown_one()
    {
        var s = await CarWithHistoryAsync();
        using var app = s.App;
        var api = app.Api;
        var elsewhere = api.ForBudget(await BudgetKit.CreateBudgetAsync(api.Client, BudgetKit.Name("Other household")));
        var theirCash = await elsewhere.CreateAccount("Their cash", openingCents: 10_000, asAt: "2026-11-01");
        var theirGroup = await elsewhere.CreateGroup("Theirs");
        var theirs = await elsewhere.CreateCategory(theirGroup, "Their car");
        await elsewhere.CreateTransaction(new { accountId = theirCash, date = "2026-11-02", amountCents = -100, categoryId = theirs });
        var unknown = Guid.NewGuid();

        static string Unnamed(string words, Guid id) => words.Replace(id.ToString(), "{id}", StringComparison.Ordinal);

        var add = Unnamed(await UndoApp.Refused(
            await api.Post("/api/categories", new { groupId = s.Group, parentId = theirs, name = "Fuel", holdExistingAs = "Held" }), HttpStatusCode.BadRequest, null), theirs);
        var addUnknown = Unnamed(await UndoApp.Refused(
            await api.Post("/api/categories", new { groupId = s.Group, parentId = unknown, name = "Fuel", holdExistingAs = "Held" }), HttpStatusCode.BadRequest, null), unknown);
        Assert.Equal(addUnknown, add);
        var move = Unnamed(await UndoApp.Refused(
            await api.Patch($"/api/categories/{s.Other}", new { parentId = theirs, holdExistingAs = "Held" }), HttpStatusCode.BadRequest, null), theirs);
        Assert.Equal(addUnknown, move);
        // And their category is untouched.
        await app.WithDbAsync(async db =>
        {
            var row = await db.Set<Category>().IgnoreQueryFilters().SingleAsync(c => c.Id == theirs);
            Assert.Equal(("Their car", (Guid?)null), (row.Name, row.ParentId));
        });
    }

    [PostgresFact]
    public async Task Two_calls_naming_what_is_there_on_one_category_at_once_save_one_and_answer_the_other_409()
    {
        // Each call reads the category's history and the names, then writes; only the serialisable transaction stops the
        // second from making a second parent. sqlite shares one connection in the test host, so this runs on Postgres only.
        using var app = new UndoApp();
        var api = app.Api;
        var group = await api.CreateGroup("Race");
        var car = await api.CreateCategory(group, "Racing car");
        await api.Ok(api.Put($"/api/budget/2026-11/categories/{car}", new { allocatedCents = 1_000 }));
        HttpStatusCode? raced = null;
        app.Race.When = db => db.ChangeTracker.Entries<Category>().Any(e => e.State == EntityState.Added && e.Entity.Name == "Fuel");
        app.Race.Race = async () => raced = (await api.Post("/api/categories", new { groupId = group, parentId = car, name = "Tyres", holdExistingAs = "Running" })).StatusCode;

        var first = await api.Post("/api/categories", new { groupId = group, parentId = car, name = "Fuel", holdExistingAs = "Car costs" });

        Assert.True(app.Race.Ran);
        Assert.Equal(HttpStatusCode.OK, raced);
        Assert.Equal(HttpStatusCode.Conflict, first.StatusCode);
        await app.WithDbAsync(async db =>
        {
            var all = await db.Set<Category>().ToListAsync();
            Assert.Equal(1, all.Count(c => c.Name == "Racing car"));
            Assert.Equal("Running", all.Single(c => c.Id == car).Name);
        });
    }

    /// <summary>Records the isolation level of every database transaction the app begins.</summary>
    private sealed class TransactionLevels : Microsoft.EntityFrameworkCore.Diagnostics.DbTransactionInterceptor
    {
        public List<System.Data.IsolationLevel> Seen { get; } = [];

        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbTransaction>> TransactionStartingAsync(
            System.Data.Common.DbConnection connection, Microsoft.EntityFrameworkCore.Diagnostics.TransactionStartingEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbTransaction> result, CancellationToken cancellationToken = default)
        {
            lock (Seen) Seen.Add(eventData.IsolationLevel);
            return ValueTask.FromResult(result);
        }
    }

    [Fact]
    public async Task A_move_naming_what_is_there_runs_in_a_serialisable_transaction_as_an_add_does()
    {
        // The race itself needs Postgres (below); this shows on any database that the PATCH asks for the same isolation.
        var levels = new TransactionLevels();
        using var host = new TestHost();
        host.Interceptors.Add(levels);
        var api = new TestApi(host.CreateClient());
        var group = await api.CreateGroup(BudgetKit.Name("Serial"));
        var car = await api.CreateCategory(group, BudgetKit.Name("Car"));
        await api.Ok(api.Put($"/api/budget/2026-11/categories/{car}", new { allocatedCents = 1_000 }));
        var fuel = await api.CreateCategory(group, BudgetKit.Name("Fuel"));
        var tyres = await api.CreateCategory(group, BudgetKit.Name("Tyres"));
        var plain = await api.CreateCategory(group, BudgetKit.Name("Plain"));

        // A patch that touches no name, parent or flag runs as before. Since 4 December 2026 every patch that sends parentId
        // is serialisable too (a category gaining a line item must not race a row landing on it), so a plain move is.
        lock (levels.Seen) levels.Seen.Clear();
        await api.Ok(api.Patch($"/api/categories/{tyres}", new { sortOrder = 5 }));
        Assert.DoesNotContain(System.Data.IsolationLevel.Serializable, levels.Seen);
        await api.Ok(api.Patch($"/api/categories/{tyres}", new { parentId = plain }));
        Assert.Contains(System.Data.IsolationLevel.Serializable, levels.Seen);
        lock (levels.Seen) levels.Seen.Clear();

        await api.Ok(api.Patch($"/api/categories/{fuel}", new { parentId = car, holdExistingAs = BudgetKit.Name("Running") }));
        Assert.Contains(System.Data.IsolationLevel.Serializable, levels.Seen);
    }

    [PostgresFact]
    public async Task Two_moves_naming_what_is_there_on_one_category_at_once_save_one_and_answer_the_other_409()
    {
        // The PATCH twin of the race above: a move that sends holdExistingAs runs in the serialisable transaction too.
        using var app = new UndoApp();
        var api = app.Api;
        var group = await api.CreateGroup("Race moves");
        var car = await api.CreateCategory(group, "Racing car");
        await api.Ok(api.Put($"/api/budget/2026-11/categories/{car}", new { allocatedCents = 1_000 }));
        var fuel = await api.CreateCategory(group, "Fuel");
        var tyres = await api.CreateCategory(group, "Tyres");
        HttpStatusCode? raced = null;
        app.Race.When = db => db.ChangeTracker.Entries<Category>().Any(e => e.State == EntityState.Added && e.Entity.Name == "Racing car");
        app.Race.Race = async () => raced = (await api.Patch($"/api/categories/{tyres}", new { parentId = car, holdExistingAs = "Running" })).StatusCode;

        var first = await api.Patch($"/api/categories/{fuel}", new { parentId = car, holdExistingAs = "Car costs" });

        Assert.True(app.Race.Ran);
        Assert.Equal(HttpStatusCode.OK, raced);
        Assert.Equal(HttpStatusCode.Conflict, first.StatusCode);
        await app.WithDbAsync(async db =>
        {
            var all = await db.Set<Category>().ToListAsync();
            Assert.Equal(1, all.Count(c => c.Name == "Racing car"));
            Assert.Equal(("Running", (Guid?)null), (all.Single(c => c.Id == car).Name, all.Single(c => c.Id == fuel).ParentId));
        });
    }
}
