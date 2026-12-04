using System.Net;
using System.Text.Json;
using Budgeting.Api.Categories;
using Budgeting.Api.Tests.Budgets;
using Budgeting.Api.Tests.Undo;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Budget;

/// <summary>
/// Hiding a category (owner, 4 December 2026; docs/SPEC.md 4.6 "Hide", 4.9 "Hiding a category"): one write,
/// <c>POST /budget/{month}/hide</c>, clears the category out from the viewed month on and hides it. The viewed month's
/// Available goes back to Unallocated (that month's allocation is lowered by it) and every later month's allocation is set to
/// zero; a later month that then goes short or overspent is accepted. The allocation changes are one undo step and are listed
/// in the moves list; the hide itself is not undone. Each test has its own database; today is 10 December 2026. Every name and
/// figure is invented.
/// </summary>
public class HideCategoryTests
{
    private const string Today = "2026-12-10";

    private static Task<HttpResponseMessage> Hide(TestApi api, string month, Guid? id) =>
        api.Post($"/api/budget/{month}/hide", new { categoryId = id });

    private static async Task<(FixedDateApp App, Guid Cash, Guid Fuel)> HouseholdAsync()
    {
        var app = new FixedDateApp(Today);
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100_000, asAt: "2026-10-01");
        var fuel = await app.Category("Fuel");
        return (app, cash, fuel);
    }

    private static async Task<Dictionary<int, long>> AllocationsAsync(FixedDateApp app, Guid category)
    {
        var rows = new Dictionary<int, long>();
        await app.WithDbAsync(async db =>
        {
            foreach (var a in await db.Set<Allocation>().AsNoTracking().Where(a => a.CategoryId == category).ToListAsync()) rows[a.Month] = a.AmountCents;
        });
        return rows;
    }

    private static async Task<bool> IsHiddenAsync(FixedDateApp app, Guid category)
    {
        var hidden = false;
        await app.WithDbAsync(async db => hidden = await db.Set<Category>().Where(c => c.Id == category).Select(c => c.IsHidden).SingleAsync());
        return hidden;
    }

    private static async Task<(string? Code, string Detail)> RefusalAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == status, $"Expected {(int)status}, got {(int)response.StatusCode}: {text}");
        var body = JsonDocument.Parse(text).RootElement;
        return (body.TryGetProperty("code", out var c) ? c.GetString() : null, body.GetProperty("detail").GetString()!);
    }

    [Fact]
    public async Task A_category_holding_nothing_with_nothing_allocated_later_is_hidden_and_no_undo_step_is_recorded()
    {
        var (app, _, fuel) = await HouseholdAsync();
        using var _ = app;

        var answer = await app.Api.Ok(Hide(app.Api, "2026-12", fuel));

        Assert.Equal(0, answer.Cents("returnedCents"));
        Assert.Equal(0, answer.Cents("laterCents"));
        Assert.Equal(JsonValueKind.Null, answer.GetProperty("undoStepId").ValueKind);
        Assert.True(answer.GetProperty("month").CategoryIn(fuel).GetProperty("isHidden").GetBoolean());
        Assert.True(await IsHiddenAsync(app, fuel));
    }

    [Fact]
    public async Task Hiding_returns_the_viewed_months_Available_and_sets_every_later_allocation_to_zero_leaving_earlier_months_alone()
    {
        var (app, cash, fuel) = await HouseholdAsync();
        using var _ = app;
        await app.Allocate("2026-10", fuel, 1_000);
        await app.Allocate("2026-11", fuel, 8_000);
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-04", amountCents = -2_000, categoryId = fuel });
        await app.Allocate("2026-12", fuel, 3_000);
        await app.Allocate("2027-01", fuel, 2_000);
        var unallocatedBefore = (await app.Month("2026-11")).Cents("unallocatedCents");

        // November holds 1,000 carried from October plus 8,000 allocated less 2,000 spent: 7,000.
        var answer = await app.Api.Ok(Hide(app.Api, "2026-11", fuel));

        Assert.Equal(7_000, answer.Cents("returnedCents"));
        Assert.Equal(5_000, answer.Cents("laterCents"));
        Assert.Equal(new Dictionary<int, long> { [202610] = 1_000, [202611] = 1_000 }, await AllocationsAsync(app, fuel));
        var november = answer.GetProperty("month");
        Assert.Equal("2026-11", november.Str("month"));
        Assert.Equal(0, november.Figures(fuel).Cents("availableCents"));
        // Money allocated to a later month comes off this month's Unallocated while that month has no income of its own, so
        // the later 5,000 comes back here too.
        Assert.Equal(unallocatedBefore + 12_000, november.Cents("unallocatedCents"));
        Assert.True(await IsHiddenAsync(app, fuel));
    }

    [Fact]
    public async Task A_later_month_that_spends_from_the_category_goes_overspent_after_the_hide_and_that_is_accepted()
    {
        // The Fuel case: 50.00 allocated in November, 50.00 spent in December with nothing allocated there.
        var (app, cash, fuel) = await HouseholdAsync();
        using var _ = app;
        await app.Allocate("2026-11", fuel, 5_000);
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-12-04", amountCents = -5_000, categoryId = fuel });
        Assert.Equal(0, (await app.Month("2026-12")).Figures(fuel).Cents("availableCents"));

        var answer = await app.Api.Ok(Hide(app.Api, "2026-11", fuel));

        Assert.Equal(5_000, answer.Cents("returnedCents"));
        Assert.Equal(0, answer.Cents("laterCents"));
        Assert.Equal(-5_000, (await app.Month("2026-12")).Figures(fuel).Cents("availableCents"));
        Assert.True(await IsHiddenAsync(app, fuel));
    }

    [Fact]
    public async Task With_nothing_available_in_the_viewed_month_only_the_later_allocations_are_cleared()
    {
        var (app, _, fuel) = await HouseholdAsync();
        using var _ = app;
        await app.Allocate("2027-02", fuel, 4_000);
        Assert.Equal(4_000, (await app.Month("2026-12")).CategoryIn(fuel).GetProperty("funding").Cents("laterAllocatedCents"));

        var answer = await app.Api.Ok(Hide(app.Api, "2026-12", fuel));

        Assert.Equal(0, answer.Cents("returnedCents"));
        Assert.Equal(4_000, answer.Cents("laterCents"));
        Assert.Empty(await AllocationsAsync(app, fuel));
    }

    [Fact]
    public async Task Each_leafs_read_carries_what_is_allocated_to_it_in_months_after_the_one_viewed()
    {
        var (app, _, fuel) = await HouseholdAsync();
        using var _ = app;
        await app.Allocate("2026-11", fuel, 1_000);
        await app.Allocate("2026-12", fuel, 2_000);
        await app.Allocate("2027-03", fuel, 3_000);

        Assert.Equal(5_000, (await app.Month("2026-11")).CategoryIn(fuel).GetProperty("funding").Cents("laterAllocatedCents"));
        Assert.Equal(3_000, (await app.Month("2026-12")).CategoryIn(fuel).GetProperty("funding").Cents("laterAllocatedCents"));
        Assert.Equal(0, (await app.Month("2027-03")).CategoryIn(fuel).GetProperty("funding").Cents("laterAllocatedCents"));
    }

    [Fact]
    public async Task An_overspent_category_is_refused_with_category_overspent_and_nothing_is_saved()
    {
        var (app, cash, fuel) = await HouseholdAsync();
        using var _ = app;
        await app.Allocate("2026-12", fuel, 1_000);
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-12-04", amountCents = -4_550, categoryId = fuel });
        await app.Allocate("2027-01", fuel, 2_000);

        var (code, detail) = await RefusalAsync(await Hide(app.Api, "2026-12", fuel), HttpStatusCode.Conflict);

        Assert.Equal(("category_overspent", "Fuel is overspent by $35.50. Cover it first."), (code, detail));
        Assert.Equal(new Dictionary<int, long> { [202612] = 1_000, [202701] = 2_000 }, await AllocationsAsync(app, fuel));
        Assert.False(await IsHiddenAsync(app, fuel));
    }

    [Fact]
    public async Task A_category_whose_line_item_holds_money_this_month_or_later_is_refused_and_one_whose_line_items_hold_none_is_hidden()
    {
        using var app = new FixedDateApp(Today);
        await app.Api.CreateAccount("Everyday", openingCents: 100_000, asAt: "2026-10-01");
        var group = await app.Api.CreateGroup("Home");
        var house = await app.Api.CreateCategory(group, "House");
        var repairs = await app.Api.CreateCategory(group, "Repairs", parentId: house);
        await app.Api.CreateCategory(group, "Garden", parentId: house);
        var car = await app.Api.CreateCategory(group, "Car");
        var tyres = await app.Api.CreateCategory(group, "Tyres", parentId: car);

        // A line item allocated only in a later month still holds money for this rule.
        await app.Allocate("2027-01", repairs, 1_000);
        var (code, detail) = await RefusalAsync(await Hide(app.Api, "2026-12", house), HttpStatusCode.Conflict);
        Assert.Equal(("line_items_hold_money", "House has line items holding money. Hide each line item first."), (code, detail));
        Assert.False(await IsHiddenAsync(app, house));
        Assert.Equal(new Dictionary<int, long> { [202701] = 1_000 }, await AllocationsAsync(app, repairs));

        await app.Allocate("2026-12", tyres, 1_000);
        Assert.Equal("line_items_hold_money", (await RefusalAsync(await Hide(app.Api, "2026-12", car), HttpStatusCode.Conflict)).Code);
        await app.Allocate("2026-12", tyres, 0);

        var answer = await app.Api.Ok(Hide(app.Api, "2026-12", car));
        Assert.Equal((0, 0), (answer.Cents("returnedCents"), answer.Cents("laterCents")));
        Assert.True(await IsHiddenAsync(app, car));
    }

    [Fact]
    public async Task The_monthly_buffer_is_refused_with_buffer_stays_shown_and_a_card_payment_category_with_its_account_open_is_refused()
    {
        var (app, _, fuel) = await HouseholdAsync();
        using var _ = app;
        await app.Api.Ok(app.Api.Patch($"/api/categories/{fuel}", new { isMonthlyBuffer = true }));
        var (code, detail) = await RefusalAsync(await Hide(app.Api, "2026-12", fuel), HttpStatusCode.Conflict);
        Assert.Equal("buffer_stays_shown", code);
        Assert.Equal("Fuel is nominated as the monthly buffer. Choose another category as the buffer, or none, before hiding it.", detail);

        var card = await app.Api.CreateAccount("Wren Card", group: "credit");
        var payment = (await app.Api.Account(card)).GetProperty("paymentCategoryId").GetGuid();
        var refused = await RefusalAsync(await Hide(app.Api, "2026-12", payment), HttpStatusCode.Conflict);
        Assert.Equal((null, "Wren Card is the payment category of Wren Card. Close the account to hide it."), refused);
        Assert.False(await IsHiddenAsync(app, payment));
    }

    [Fact]
    public async Task A_closed_cards_payment_category_holding_nothing_is_hidden_and_none_of_its_allocations_are_touched()
    {
        var (app, _, _) = await HouseholdAsync();
        using var _ = app;
        var card = await app.Api.CreateAccount("Kite Card", group: "credit");
        var payment = (await app.Api.Account(card)).GetProperty("paymentCategoryId").GetGuid();
        await app.Api.Ok(app.Api.Post($"/api/accounts/{card}/close", null));
        await app.Api.Ok(app.Api.Patch($"/api/categories/{payment}", new { isHidden = false }));

        var answer = await app.Api.Ok(Hide(app.Api, "2026-12", payment));

        Assert.Equal((0, 0), (answer.Cents("returnedCents"), answer.Cents("laterCents")));
        Assert.True(await IsHiddenAsync(app, payment));
    }

    [Fact]
    public async Task Hiding_a_category_already_hidden_changes_nothing()
    {
        var (app, _, fuel) = await HouseholdAsync();
        using var _ = app;
        await app.Api.Ok(app.Api.Patch($"/api/categories/{fuel}", new { isHidden = true }));
        await app.Allocate("2026-12", fuel, 3_000);

        var answer = await app.Api.Ok(Hide(app.Api, "2026-12", fuel));

        Assert.Equal((0, 0), (answer.Cents("returnedCents"), answer.Cents("laterCents")));
        Assert.Equal(JsonValueKind.Null, answer.GetProperty("undoStepId").ValueKind);
        Assert.Equal(new Dictionary<int, long> { [202612] = 3_000 }, await AllocationsAsync(app, fuel));
    }

    [Fact]
    public async Task An_unknown_category_is_404_and_a_missing_one_is_400()
    {
        var (app, _, _) = await HouseholdAsync();
        using var _ = app;
        var unknown = Guid.NewGuid();
        Assert.Equal($"There is no category with id {unknown}.", await TestApi.Problem(await Hide(app.Api, "2026-12", unknown), HttpStatusCode.NotFound));
        Assert.Equal("categoryId is required.", await TestApi.Problem(await Hide(app.Api, "2026-12", null), HttpStatusCode.BadRequest));
        Assert.Equal("'2026-13' is not a month written yyyy-MM.", await TestApi.Problem(await Hide(app.Api, "2026-13", Guid.NewGuid()), HttpStatusCode.BadRequest));
    }

    [Fact]
    public async Task Every_allocation_the_hide_changes_is_listed_in_the_moves_list_as_returned_on_hide()
    {
        var (app, _, fuel) = await HouseholdAsync();
        using var _ = app;
        await app.Allocate("2026-12", fuel, 3_000);
        await app.Allocate("2027-01", fuel, 2_000);

        await app.Api.Ok(Hide(app.Api, "2026-12", fuel));

        var december = (await app.Api.Get($"/api/budget/2026-12/categories/{fuel}/moves")).GetProperty("lines").EnumerateArray().First();
        Assert.Equal(("returnedOnHide", 3_000L, 0L), (december.Str("kind"), december.Cents("beforeCents"), december.Cents("afterCents")));
        var january = (await app.Api.Get($"/api/budget/2027-01/categories/{fuel}/moves")).GetProperty("lines").EnumerateArray().First();
        Assert.Equal(("returnedOnHide", 2_000L, 0L), (january.Str("kind"), january.Cents("beforeCents"), january.Cents("afterCents")));
    }

    [Fact]
    public async Task The_hide_is_one_undo_step_whose_undo_restores_every_allocation_and_leaves_the_category_hidden_and_redo_clears_them_again()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync(openingCents: 0);
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-02", amountCents = 100_000, isIncome = true, cleared = true });
        await app.Api.Ok(app.Api.Put($"/api/budget/2026-11/categories/{food}", new { allocatedCents = 40_000 }));
        await app.Api.Ok(app.Api.Put($"/api/budget/2026-12/categories/{food}", new { allocatedCents = 10_000 }));
        await app.Api.Ok(app.Api.Put($"/api/budget/2027-01/categories/{food}", new { allocatedCents = 5_000 }));
        async Task<string> Allocations()
        {
            var text = "";
            await app.WithDbAsync(async db => text = string.Join(";", (await db.Set<Allocation>().AsNoTracking().Where(a => a.CategoryId == food).ToListAsync())
                .OrderBy(a => a.Month).Select(a => $"{a.Month}={a.AmountCents}")));
            return text;
        }
        var before = await Allocations();
        app.Levels.Clear();

        var answer = await app.Api.Ok(Hide(app.Api, "2026-11", food));
        // The check and the save are one serialisable transaction, as every allocation write is.
        Assert.Contains(System.Data.IsolationLevel.Serializable, app.Levels.Seen);
        var step = UndoApp.StepOf(answer);
        var after = await Allocations();
        // November's 40,000 was all available, so every allocation row is gone.
        Assert.Equal("", after);

        var undone = await app.Undo(step);
        Assert.Equal("allocation", undone.Str("kind"));
        Assert.Equal(before, await Allocations());
        var hidden = false;
        await app.WithDbAsync(async db => hidden = await db.Set<Category>().Where(c => c.Id == food).Select(c => c.IsHidden).SingleAsync());
        Assert.True(hidden);

        await app.Redo(step);
        Assert.Equal(after, await Allocations());
    }

    [Fact]
    public async Task A_groups_heading_and_a_categorys_row_add_up_only_what_is_shown_while_a_hidden_category_keeps_its_own_total()
    {
        using var app = new FixedDateApp(Today);
        await app.Api.CreateAccount("Everyday", openingCents: 100_000, asAt: "2026-10-01");
        var group = await app.Api.CreateGroup("Home");
        var power = await app.Api.CreateCategory(group, "Power");
        var oldPhone = await app.Api.CreateCategory(group, "Old phone");
        var house = await app.Api.CreateCategory(group, "House");
        var repairs = await app.Api.CreateCategory(group, "Repairs", parentId: house);
        var garden = await app.Api.CreateCategory(group, "Garden", parentId: house);
        var car = await app.Api.CreateCategory(group, "Car");
        var tyres = await app.Api.CreateCategory(group, "Tyres", parentId: car);
        foreach (var (id, cents) in new[] { (power, 1_000L), (oldPhone, 500L), (repairs, 300L), (garden, 200L), (tyres, 700L) }) await app.Allocate("2026-12", id, cents);
        foreach (var id in new[] { oldPhone, garden, car }) await app.Api.Ok(app.Api.Patch($"/api/categories/{id}", new { isHidden = true }));

        var month = await app.Month("2026-12");

        var home = month.GetProperty("groups").EnumerateArray().Single(g => g.Id() == group);
        Assert.Equal(1_300, home.GetProperty("totals").Cents("allocatedCents"));
        Assert.Equal(1_300, home.GetProperty("totals").Cents("availableCents"));
        Assert.Equal(300, month.Figures(house).Cents("allocatedCents"));
        // A hidden category holding line items: every line item is hidden with it, so its own row adds them all up.
        Assert.Equal(700, month.Figures(car).Cents("allocatedCents"));
        Assert.Equal(500, month.Figures(oldPhone).Cents("allocatedCents"));
    }

    [Fact]
    public async Task A_line_item_whose_later_allocations_add_up_to_zero_still_holds_money_so_its_category_is_refused()
    {
        using var app = new FixedDateApp(Today);
        await app.Api.CreateAccount("Everyday", openingCents: 100_000, asAt: "2026-10-01");
        var group = await app.Api.CreateGroup("Home");
        var house = await app.Api.CreateCategory(group, "House");
        var repairs = await app.Api.CreateCategory(group, "Repairs", parentId: house);
        await app.Allocate("2027-01", repairs, 100);
        await app.Allocate("2027-02", repairs, -100);

        var funding = (await app.Month("2026-12")).CategoryIn(repairs).GetProperty("funding");
        Assert.Equal(0, funding.Cents("laterAllocatedCents"));
        Assert.True(funding.GetProperty("hasLaterAllocations").GetBoolean());
        Assert.False((await app.Month("2027-02")).CategoryIn(repairs).GetProperty("funding").GetProperty("hasLaterAllocations").GetBoolean());

        var (code, detail) = await RefusalAsync(await Hide(app.Api, "2026-12", house), HttpStatusCode.Conflict);
        Assert.Equal(("line_items_hold_money", "House has line items holding money. Hide each line item first."), (code, detail));
        Assert.False(await IsHiddenAsync(app, house));
    }

    [Fact]
    public async Task A_hidden_line_item_holding_money_or_allocated_later_is_named_in_the_refusal()
    {
        using var app = new FixedDateApp(Today);
        await app.Api.CreateAccount("Everyday", openingCents: 100_000, asAt: "2026-10-01");
        var group = await app.Api.CreateGroup("Home");
        var house = await app.Api.CreateCategory(group, "House");
        var repairs = await app.Api.CreateCategory(group, "Repairs", parentId: house);
        var garden = await app.Api.CreateCategory(group, "Garden", parentId: house);
        await app.Allocate("2027-03", garden, 500);
        await app.Api.Ok(app.Api.Patch($"/api/categories/{garden}", new { isHidden = true }));

        var refused = await RefusalAsync(await Hide(app.Api, "2026-12", house), HttpStatusCode.Conflict);
        Assert.Equal(("line_items_hold_money", "Garden, a hidden line item of House, has allocations in later months. Show it and hide it again to clear them."), refused);

        await app.Allocate("2026-12", garden, 700);
        refused = await RefusalAsync(await Hide(app.Api, "2026-12", house), HttpStatusCode.Conflict);
        Assert.Equal(("line_items_hold_money", "Garden, a hidden line item of House, still holds $7.00. Show it and return its money first."), refused);

        // With only a shown line item holding money, the general words.
        await app.Allocate("2026-12", garden, 0);
        await app.Allocate("2027-03", garden, 0);
        await app.Allocate("2026-12", repairs, 100);
        refused = await RefusalAsync(await Hide(app.Api, "2026-12", house), HttpStatusCode.Conflict);
        Assert.Equal(("line_items_hold_money", "House has line items holding money. Hide each line item first."), refused);
    }

    [Fact]
    public async Task Later_allocations_below_zero_are_cleared_too_and_the_answer_says_so_with_its_sign()
    {
        var (app, _, fuel) = await HouseholdAsync();
        using var _ = app;
        await app.Allocate("2027-01", fuel, 300);
        await app.Allocate("2027-02", fuel, -800);
        Assert.Equal(-500, (await app.Month("2026-12")).CategoryIn(fuel).GetProperty("funding").Cents("laterAllocatedCents"));

        var answer = await app.Api.Ok(Hide(app.Api, "2026-12", fuel));

        Assert.Equal((0, -500), (answer.Cents("returnedCents"), answer.Cents("laterCents")));
        Assert.Empty(await AllocationsAsync(app, fuel));
    }

    [PostgresFact]
    public async Task A_hide_racing_an_allocation_to_the_same_category_saves_one_and_answers_the_other_409()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync(openingCents: 0);
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-02", amountCents = 100_000, isIncome = true, cleared = true });
        await app.Api.Ok(app.Api.Put($"/api/budget/2026-11/categories/{food}", new { allocatedCents = 40_000 }));
        HttpStatusCode? raced = null;
        app.Race.When = db => db.ChangeTracker.Entries<Allocation>().Any(e => e.Entity.CategoryId == food);
        app.Race.Race = async () => raced = (await app.Api.Put($"/api/budget/2026-12/categories/{food}", new { allocatedCents = 9_000 })).StatusCode;

        var first = await Hide(app.Api, "2026-11", food);

        Assert.True(app.Race.Ran);
        Assert.Equal(HttpStatusCode.OK, raced);
        Assert.Equal(HttpStatusCode.Conflict, first.StatusCode);
        var december = await app.Api.Get("/api/budget/2026-12");
        Assert.Equal(9_000, december.Figures(food).Cents("allocatedCents"));
        Assert.False(december.CategoryIn(food).GetProperty("isHidden").GetBoolean());
    }
}
