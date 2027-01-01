using System.Net;
using System.Text.Json;
using Budgeting.Api.Categories;
using Budgeting.Api.Tests.Budgets;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Budget;

/// <summary>
/// Snoozing a need for a month (owner, 1 January 2027; docs/SPEC.md 4.47): in that month the category asks for nothing, so it
/// is not short and nothing funds it unasked; every other figure stays as it is and the next month asks as ever. Friday weeks:
/// December 2026 has four Fridays, January 2027 five. All names and figures are invented.
/// </summary>
public class SnoozeTests
{
    private const string Dec = "2026-12", Jan = "2027-01";

    private static Task<HttpResponseMessage> Snooze(TestApi api, Guid id, bool snoozed = true, string month = Dec) =>
        api.Put($"/api/budget/{month}/categories/{id}/snooze", new { snoozed });

    private static JsonElement Figures(JsonElement month, Guid id) => month.GetProperty("groups").EnumerateArray()
        .SelectMany(g => g.GetProperty("categories").EnumerateArray())
        .SelectMany(c => c.GetProperty("items").EnumerateArray().Prepend(c))
        .Single(c => c.GetProperty("id").GetGuid() == id).GetProperty("figures");

    private static (string Status, long Underfunded, long Snoozed) State(JsonElement month, Guid id)
    {
        var f = Figures(month, id);
        return (f.Str("status")!, f.Cents("underfundedCents"), f.Cents("snoozedCents"));
    }

    private static async Task<FixedDateApp> AppAsync(string today = "2026-12-10", long openingCents = 100_000)
    {
        var app = new FixedDateApp(today);
        await app.Api.CreateAccount("Everyday", openingCents: openingCents, asAt: "2026-11-01");
        return app;
    }

    private static async Task<int> StoredAsync(FixedDateApp app)
    {
        var n = 0;
        await app.WithDbAsync(async db => n = await db.Set<NeedSnooze>().CountAsync());
        return n;
    }

    [Fact]
    public async Task A_snoozed_category_is_not_short_that_month_and_its_other_figures_stay()
    {
        using var app = await AppAsync();
        var gym = await app.Category("Gym");
        await app.SetNeed(gym, "monthly", 8_000);
        await app.Api.Ok(app.Api.Put($"/api/budget/{Dec}/categories/{gym}", new { allocatedCents = 3_000 }));
        Assert.Equal(("short", 5_000, 0), State(await app.Month(Dec), gym));

        var answer = await app.Api.Ok(Snooze(app.Api, gym));
        Assert.Equal(("covered", 0, 5_000), State(answer, gym));
        var f = Figures(await app.Month(Dec), gym);
        Assert.Equal((8_000, 3_000, 3_000), (f.Cents("monthNeededCents"), f.Cents("allocatedCents"), f.Cents("availableCents")));
        Assert.Equal(0, answer.GetProperty("fund").Cents("underfundedCents"));
        // The next month asks as ever.
        Assert.Equal(("short", 5_000, 0), State(await app.Month(Jan), gym));

        Assert.Equal(("short", 5_000, 0), State(await app.Api.Ok(Snooze(app.Api, gym, snoozed: false)), gym));
        Assert.Equal(0, await StoredAsync(app));
    }

    [Fact]
    public async Task Fund_underfunded_leaves_a_snoozed_category_out_even_when_it_is_named()
    {
        using var app = await AppAsync();
        var gym = await app.Category("Gym");
        var food = await app.Category("Food");
        await app.SetNeed(gym, "monthly", 8_000);
        await app.SetNeed(food, "monthly", 6_000);
        await app.Api.Ok(Snooze(app.Api, gym));

        var named = await app.Api.Ok(app.Api.Post($"/api/budget/{Dec}/fund-underfunded", new { categoryIds = new[] { gym } }));
        Assert.Equal(0, named.Cents("allocatedCents"));
        var all = await app.Api.Ok(app.Api.Post($"/api/budget/{Dec}/fund-underfunded", new { }));
        Assert.Equal(6_000, all.Cents("allocatedCents"));
        Assert.Equal(0, all.GetProperty("leftShort").GetArrayLength());
        Assert.Equal(0, Figures(all.GetProperty("month"), gym).Cents("allocatedCents"));
    }

    [Fact]
    public async Task A_persons_own_press_still_funds_a_snoozed_category()
    {
        using var app = await AppAsync();
        var gym = await app.Category("Gym");
        await app.SetNeed(gym, "monthly", 8_000);
        await app.Api.Ok(Snooze(app.Api, gym));

        var funded = await app.Api.Ok(app.Api.Post($"/api/budget/{Dec}/fund-period", new { categoryId = gym, scale = "month" }));
        Assert.Equal(8_000, funded.Cents("allocatedCents"));
        // Nothing is asked, so nothing is held back: the snooze says nothing until the money is taken out again.
        Assert.Equal(("covered", 0, 0), State(funded.GetProperty("month"), gym));
        var taken = await app.Api.Ok(app.Api.Put($"/api/budget/{Dec}/categories/{gym}", new { allocatedCents = 0 }));
        Assert.Equal(("covered", 0, 8_000), State(taken, gym));
    }

    [Fact]
    public async Task Fund_until_next_pay_skips_the_snoozed_month_only()
    {
        using var app = await AppAsync();
        var gym = await app.Category("Gym");
        await app.Api.Ok(app.Api.Put($"/api/categories/{gym}/need", new { kind = "monthly", amountCents = 10_000, mode = "setAside" }));
        await app.CreateScheduled(new { kind = "pay", name = "Jordan", amountCents = 300_000, startDate = "2027-01-15", schedule = new { pattern = "monthlyOnDay", dayOfMonth = 15, everyN = 1 }, isActive = true });

        // Through 14 January: December's 100.00 and two of January's five Fridays.
        Assert.Equal(14_000, (await app.Month(Dec)).GetProperty("fund").GetProperty("untilPay").Cents("totalCents"));
        var snoozed = await app.Api.Ok(Snooze(app.Api, gym));
        Assert.Equal(4_000, snoozed.GetProperty("fund").GetProperty("untilPay").Cents("totalCents"));

        var funded = await app.Api.Ok(app.Api.Post($"/api/budget/{Dec}/fund-until-pay", new { }));
        Assert.Equal(4_000, funded.Cents("allocatedCents"));
        Assert.Equal([Jan], funded.GetProperty("parts").EnumerateArray().Select(p => p.Str("month")!));
    }

    [Fact]
    public async Task An_overspent_category_still_says_so_and_Fund_shortfall_covers_only_the_overspend()
    {
        using var app = new FixedDateApp("2026-12-10");
        var everyday = await app.Api.CreateAccount("Everyday", openingCents: 100_000, asAt: "2026-11-01");
        var gym = await app.Category("Gym");
        await app.SetNeed(gym, "monthly", 8_000);
        await app.Api.Ok(app.Api.Post("/api/transactions", new { accountId = everyday, date = "2026-12-05", amountCents = -2_000, categoryId = gym, payeeName = "Studio" }));

        var month = await app.Api.Ok(Snooze(app.Api, gym));
        Assert.Equal(("overspent", 0, 8_000), State(month, gym));
        var funding = month.GetProperty("groups").EnumerateArray().SelectMany(g => g.GetProperty("categories").EnumerateArray())
            .Single(c => c.GetProperty("id").GetGuid() == gym).GetProperty("funding");
        Assert.Equal((0, 2_000), (funding.Cents("toNeededCents"), funding.Cents("toCoverShortfallCents")));
    }

    [Fact]
    public async Task A_parent_and_a_group_add_up_what_their_shown_line_items_hold_snoozed()
    {
        using var app = await AppAsync();
        var group = await app.Api.CreateGroup("Household");
        var bills = await app.Api.CreateCategory(group, "Bills");
        var water = await app.Api.CreateCategory(group, "Water", parentId: bills);
        var gas = await app.Api.CreateCategory(group, "Gas", parentId: bills);
        await app.SetNeed(water, "monthly", 4_000);
        await app.SetNeed(gas, "monthly", 1_000);

        var month = await app.Api.Ok(Snooze(app.Api, water));
        Assert.Equal(("short", 1_000, 4_000), State(month, bills));

        var refused = await Snooze(app.Api, bills);
        Assert.Equal("Bills holds line items. Snooze its line items instead.", await TestApi.Problem(refused, HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task Pressing_twice_changes_nothing_more_and_nothing_is_an_undo_step()
    {
        using var app = await AppAsync();
        var gym = await app.Category("Gym");
        await app.SetNeed(gym, "monthly", 8_000);
        await app.Api.Ok(Snooze(app.Api, gym));
        await app.Api.Ok(Snooze(app.Api, gym));
        Assert.Equal(1, await StoredAsync(app));
        await app.Api.Ok(Snooze(app.Api, gym, snoozed: false));
        await app.Api.Ok(Snooze(app.Api, gym, snoozed: false));
        Assert.Equal(0, await StoredAsync(app));
        await app.WithDbAsync(async db => Assert.Equal(0, await db.Set<Budgeting.Api.Undo.UndoStep>().CountAsync()));
    }

    [Fact]
    public async Task A_missing_answer_an_unknown_category_and_a_month_out_of_range_are_refused()
    {
        using var app = await AppAsync();
        var gym = await app.Category("Gym");
        Assert.Equal("snoozed is required.", await TestApi.Problem(await app.Api.Put($"/api/budget/{Dec}/categories/{gym}/snooze", new { }), HttpStatusCode.BadRequest));
        var unknown = Guid.NewGuid();
        Assert.Equal($"There is no category with id {unknown}.", await TestApi.Problem(await Snooze(app.Api, unknown), HttpStatusCode.NotFound));
        await TestApi.Problem(await Snooze(app.Api, gym, month: "3500-01"), HttpStatusCode.BadRequest);
        Assert.Equal(0, await StoredAsync(app));
    }

    [Fact]
    public async Task Flexible_savings_is_never_short_so_a_snooze_changes_nothing_shown()
    {
        using var app = await AppAsync();
        var trip = await app.Category("Trip");
        await app.Api.Ok(app.Api.Put($"/api/categories/{trip}/need", new { kind = "monthly", amountCents = 5_000, priority = "savings" }));
        Assert.Equal(("covered", 0, 0), State(await app.Api.Ok(Snooze(app.Api, trip)), trip));
    }

    [Fact]
    public async Task The_monthly_buffer_in_effect_is_never_snoozed()
    {
        using var app = await AppAsync("2027-02-10");
        var food = await app.Category("Food");
        var buffer = await app.Category("Long months");
        await app.SetNeed(food, "weekly", 12_000);
        // Snoozed while it was an ordinary category with a need, then its need taken away and nominated: February has four
        // Fridays, so the buffer asks for money and says so.
        await app.SetNeed(buffer, "monthly", 1_000);
        await app.Api.Ok(Snooze(app.Api, buffer, month: "2027-02"));
        await app.SetNeed(buffer, "none", 0);
        await app.Api.Ok(app.Api.Patch($"/api/categories/{buffer}", new { isMonthlyBuffer = true }));

        var (status, underfunded, snoozed) = State(await app.Month("2027-02"), buffer);
        Assert.Equal(("short", 0), (status, snoozed));
        Assert.True(underfunded > 0);
    }

    [Fact]
    public async Task A_merge_leaves_the_targets_own_snoozes_and_drops_the_sources()
    {
        using var app = await AppAsync();
        var gym = await app.Category("Gym");
        var sport = await app.Category("Sport");
        await app.SetNeed(gym, "monthly", 8_000);
        await app.SetNeed(sport, "monthly", 8_000);
        await app.Api.Ok(Snooze(app.Api, gym));
        await app.Api.Ok(Snooze(app.Api, sport, month: Jan));
        await app.Api.Ok(app.Api.Post($"/api/categories/{gym}/merge", new { intoId = sport }));
        await app.WithDbAsync(async db => Assert.Equal((sport, 202701), await db.Set<NeedSnooze>().Select(s => new ValueTuple<Guid, int>(s.CategoryId, s.Month)).SingleAsync()));
    }

    [Fact]
    public async Task A_snooze_goes_with_its_category()
    {
        using var app = await AppAsync();
        var gym = await app.Category("Gym");
        await app.SetNeed(gym, "monthly", 8_000);
        await app.Api.Ok(Snooze(app.Api, gym));
        Assert.Equal(HttpStatusCode.NoContent, (await app.Api.Delete($"/api/categories/{gym}")).StatusCode);
        Assert.Equal(0, await StoredAsync(app));
    }
}
