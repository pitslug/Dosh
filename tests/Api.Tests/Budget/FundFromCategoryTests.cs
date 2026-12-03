using System.Net;
using System.Text.Json;
using Budgeting.Api.Budget;
using Budgeting.Api.Tests.Budgets;
using Budgeting.Api.Tests.Undo;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Budget;

/// <summary>
/// Fund underfunded from a category (owner, 3 December 2026; docs/SPEC.md 2.2 "Spare", 4.6): <c>fromCategoryId</c> takes
/// the money from that category's spare instead of from Unallocated. A category offers only what it has spare; the read's
/// <c>funding.spareCents</c> is the same figure the write takes. Unallocated never moves. All names and figures are invented.
/// </summary>
public class FundFromCategoryTests
{
    private const string Today = "2026-12-10";

    private static List<(Guid, long)> Pairs(JsonElement list) =>
        list.EnumerateArray().Select(f => (f.GetProperty("categoryId").GetGuid(), f.Cents("amountCents"))).ToList();

    private static long SpareOf(JsonElement month, Guid id) => month.CategoryIn(id).GetProperty("funding").Cents("spareCents");

    private static Task<HttpResponseMessage> FundFrom(TestApi api, Guid? from, object? categoryIds = null, bool? belowZero = null, string month = "2026-12") =>
        api.Post($"/api/budget/{month}/fund-underfunded", new { fromCategoryId = from, categoryIds, belowZero });

    private static async Task<int> StepsAsync(FixedDateApp app)
    {
        var n = 0;
        await app.WithDbAsync(async db => n = await db.Set<Budgeting.Api.Undo.UndoStep>().CountAsync());
        return n;
    }

    /// <summary>500.00 in the bank; Holiday (no need) holds 300.00; Rent needs 200.00 and Power 150.00. Unallocated is 200.00.</summary>
    private static async Task<(FixedDateApp App, Guid Holiday, Guid Rent, Guid Power)> HouseholdAsync(long holidayCents = 30_000)
    {
        var app = new FixedDateApp(Today);
        await app.Api.CreateAccount("Everyday", openingCents: 50_000, asAt: "2026-12-01");
        var holiday = await app.Category("Holiday");
        var rent = await app.Category("Rent");
        var power = await app.Category("Power");
        await app.SetNeed(rent, "monthly", 20_000);
        await app.SetNeed(power, "monthly", 15_000);
        await app.Allocate("2026-12", holiday, holidayCents);
        return (app, holiday, rent, power);
    }

    [Fact]
    public async Task From_a_category_funds_in_order_from_its_spare_and_Unallocated_does_not_move()
    {
        var (app, holiday, rent, power) = await HouseholdAsync();
        using var _ = app;
        var before = await app.Month("2026-12");
        Assert.Equal(30_000, SpareOf(before, holiday));
        Assert.Equal(35_000, before.GetProperty("fund").Cents("underfundedCents"));

        var result = await app.Api.Ok(FundFrom(app.Api, holiday));

        Assert.Equal(30_000, result.Cents("allocatedCents"));
        Assert.Equal([(rent, 20_000L), (power, 10_000L)], Pairs(result.GetProperty("funded")));
        Assert.Equal([(power, 5_000L)], Pairs(result.GetProperty("leftShort")));
        var month = result.GetProperty("month");
        Assert.Equal(before.Cents("unallocatedCents"), month.Cents("unallocatedCents"));
        Assert.Equal(0, month.Figures(holiday).Cents("allocatedCents"));
        Assert.Equal(0, SpareOf(month, holiday));
        // The headline's Underfunded falls by exactly what was funded.
        Assert.Equal(35_000 - 30_000, month.GetProperty("fund").Cents("underfundedCents"));
    }

    [Fact]
    public async Task The_reads_spare_is_what_the_write_takes_when_all_of_it_is_needed()
    {
        var (app, holiday, _, _) = await HouseholdAsync(holidayCents: 10_000);
        using var _ = app;
        var spare = SpareOf(await app.Month("2026-12"), holiday);
        Assert.Equal(10_000, spare);

        var result = await app.Api.Ok(FundFrom(app.Api, holiday));

        Assert.Equal(spare, result.Cents("allocatedCents"));
        Assert.Equal(0, result.GetProperty("month").Figures(holiday).Cents("allocatedCents"));
    }

    [Fact]
    public async Task A_later_months_move_out_reduces_spare_with_no_buffer_in_effect()
    {
        // 500.00 in December and 400.00 taken back in February: only 100.00 can go without February going below zero. The
        // read once ran only to the strip's month unless a buffer was in effect, and read 500.00 here.
        using var app = new FixedDateApp(Today);
        await app.Api.CreateAccount("Everyday", openingCents: 100_000, asAt: "2026-12-01");
        var pot = await app.Category("Pot");
        var rent = await app.Category("Rent");
        await app.SetNeed(rent, "monthly", 80_000);
        await app.Allocate("2026-12", pot, 50_000);
        await app.Allocate("2027-02", pot, -40_000);
        var unallocated = (await app.Month("2026-12")).Cents("unallocatedCents");

        Assert.Equal(10_000, SpareOf(await app.Month("2026-12"), pot));
        var result = await app.Api.Ok(FundFrom(app.Api, pot));
        Assert.Equal([(rent, 10_000L)], Pairs(result.GetProperty("funded")));
        foreach (var m in new[] { "2026-12", "2027-01", "2027-02", "2027-03" })
            Assert.True((await app.Month(m)).Figures(pot).Cents("availableCents") >= 0, m);
        Assert.Equal(unallocated, (await app.Month("2026-12")).Cents("unallocatedCents"));
    }

    [Fact]
    public async Task Spare_never_makes_a_later_month_more_underfunded_and_the_write_takes_the_same_figure()
    {
        // Owner, 3 December 2026. Groceries 25.00 a week, top up (Friday weeks; December has four Fridays, so 100.00).
        // November: 700.00 allocated, unspent. December: 500.00 moved out, so it holds 200.00, 100.00 above its need. Viewing
        // November, only 100.00 is spare (once 200.00, the lowest Available from November on); with 600.00 moved out of
        // December instead, nothing is.
        using var app = new FixedDateApp("2026-11-20");
        await app.Api.Ok(app.Api.Put("/api/settings", new { weekCountWeekday = "friday" }));
        await app.Api.CreateAccount("Everyday", openingCents: 200_000, asAt: "2026-11-01");
        var groceries = await app.Category("Groceries");
        var rent = await app.Category("Rent");
        await app.SetNeed(groceries, "weekly", 2_500);
        await app.SetNeed(rent, "monthly", 90_000);
        var fruit = await app.Category("Fruit");
        await app.SetNeed(fruit, "weekly", 2_500);
        await app.Allocate("2026-11", groceries, 70_000);
        await app.Allocate("2026-12", groceries, -50_000);
        await app.Allocate("2026-11", fruit, 70_000);
        await app.Allocate("2026-12", fruit, -60_000);

        var november = await app.Month("2026-11");
        Assert.Equal(0, SpareOf(november, fruit));
        Assert.Equal(10_000, SpareOf(november, groceries));
        var result = await app.Api.Ok(FundFrom(app.Api, groceries, month: "2026-11"));
        Assert.Equal([(rent, 10_000L)], Pairs(result.GetProperty("funded")));
        Assert.Equal(0, (await app.Month("2026-12")).Figures(groceries).Cents("underfundedCents"));
        Assert.Equal(0, SpareOf(await app.Month("2026-11"), groceries));
    }

    [Fact]
    public async Task Spare_never_leaves_todays_month_underfunded_even_with_no_data_in_it()
    {
        // Today Thursday 3 December 2026, nothing in December. Groceries 25.00 a week, top up: November 700.00 allocated and
        // 100.00 spent, so 600.00 carries into December against its 100.00 (four Fridays). Viewing November, 600.00 is above
        // November's target, but taking more than 500.00 would leave December short, so 500.00 is spare (owner, 3 December
        // 2026: no later month goes short, and today's month is the one on screen).
        using var app = new FixedDateApp("2026-12-03");
        await app.Api.Ok(app.Api.Put("/api/settings", new { weekCountWeekday = "friday" }));
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 200_000, asAt: "2026-11-01");
        var groceries = await app.Category("Groceries");
        var rent = await app.Category("Rent");
        await app.SetNeed(groceries, "weekly", 2_500);
        await app.SetNeed(rent, "monthly", 90_000);
        await app.Allocate("2026-11", groceries, 70_000);
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-10", amountCents = -10_000, categoryId = groceries });

        Assert.Equal(50_000, SpareOf(await app.Month("2026-11"), groceries));
        var result = await app.Api.Ok(FundFrom(app.Api, groceries, month: "2026-11"));
        Assert.Equal([(rent, 50_000L)], Pairs(result.GetProperty("funded")));
        Assert.Equal(0, (await app.Month("2026-12")).Figures(groceries).Cents("underfundedCents"));
    }

    [Fact]
    public async Task A_need_offers_only_what_its_allocation_is_above_its_target()
    {
        var (app, _, rent, power) = await HouseholdAsync(holidayCents: 0);
        using var _ = app;
        await app.Allocate("2026-12", rent, 26_000);

        var month = await app.Month("2026-12");
        Assert.Equal(6_000, SpareOf(month, rent));
        // Not overfundedCents, which is allocated less Needed (the same here only because nothing was carried in).
        var result = await app.Api.Ok(FundFrom(app.Api, rent));
        Assert.Equal([(power, 6_000L)], Pairs(result.GetProperty("funded")));
        Assert.Equal(0, result.GetProperty("month").Figures(rent).Cents("underfundedCents"));
    }

    [Fact]
    public async Task Nothing_spare_answers_200_saves_nothing_and_records_no_step()
    {
        // 420.00 a quarter by 19 January: the cycle runs November to January, so December asks 210.00. 140.00 is allocated,
        // so it holds money but none above its target.
        using var app = new FixedDateApp(Today);
        await app.Api.CreateAccount("Everyday", openingCents: 100_000, asAt: "2026-11-01");
        var rates = await app.Category("Rates");
        var rent = await app.Category("Rent");
        await app.SetNeed(rent, "monthly", 20_000);
        await app.CreateScheduled(new
        {
            kind = "bill", name = "Rates", amountCents = 42_000, categoryId = rates, startDate = "2027-01-19",
            schedule = new { pattern = "monthlyOnDay", dayOfMonth = 19, everyN = 3, anchor = "2027-01-01" },
        });
        await app.Allocate("2026-12", rates, 14_000);
        var before = await app.Month("2026-12");
        Assert.Equal(0, SpareOf(before, rates));
        var steps = await StepsAsync(app);

        var result = await app.Api.Ok(FundFrom(app.Api, rates));

        Assert.Equal(0, result.Cents("allocatedCents"));
        Assert.Empty(result.GetProperty("funded").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("undoStepId").ValueKind);
        Assert.Equal(steps, await StepsAsync(app));
        Assert.Equal(before.GetRawText(), (await app.Month("2026-12")).GetRawText());
    }

    [Fact]
    public async Task The_source_is_never_a_target_even_when_category_ids_name_its_parent()
    {
        using var app = new FixedDateApp(Today);
        await app.Api.CreateAccount("Everyday", openingCents: 0, asAt: "2026-12-01");
        var group = await app.Api.CreateGroup("Home");
        var house = await app.Api.CreateCategory(group, "House");
        var repairs = await app.Api.CreateCategory(group, "Repairs", parentId: house);
        var garden = await app.Api.CreateCategory(group, "Garden", parentId: house);
        await app.SetNeed(repairs, "monthly", 15_000);
        await app.SetNeed(garden, "monthly", 5_000);
        await app.Allocate("2026-12", repairs, 10_000);

        // Repairs is short itself, so it has nothing spare: nothing is funded, and it is not listed as left short either.
        var result = await app.Api.Ok(FundFrom(app.Api, repairs, categoryIds: new[] { house }));

        Assert.Empty(result.GetProperty("funded").EnumerateArray());
        Assert.Equal([(garden, 5_000L)], Pairs(result.GetProperty("leftShort")));
    }

    [Fact]
    public async Task A_line_item_with_spare_funds_its_sibling_when_category_ids_name_their_parent()
    {
        using var app = new FixedDateApp(Today);
        await app.Api.CreateAccount("Everyday", openingCents: 50_000, asAt: "2026-12-01");
        var group = await app.Api.CreateGroup("Home");
        var house = await app.Api.CreateCategory(group, "House");
        var repairs = await app.Api.CreateCategory(group, "Repairs", parentId: house);
        var garden = await app.Api.CreateCategory(group, "Garden", parentId: house);
        await app.SetNeed(garden, "monthly", 5_000);
        await app.Allocate("2026-12", repairs, 30_000);

        var result = await app.Api.Ok(FundFrom(app.Api, repairs, categoryIds: new[] { house }));

        Assert.Equal([(garden, 5_000L)], Pairs(result.GetProperty("funded")));
        Assert.Equal(25_000, result.GetProperty("month").Figures(repairs).Cents("allocatedCents"));
    }

    // ---- The monthly buffer as a source: no exception ----

    private static async Task<(FixedDateApp App, Guid Buffer, Guid Groceries)> BufferAsync()
    {
        var app = new FixedDateApp("2026-12-02");
        await app.Api.Ok(app.Api.Put("/api/settings", new { weekCountWeekday = "friday" }));
        await app.Api.CreateAccount("Everyday", openingCents: 500_000, asAt: "2026-11-01");
        var groceries = await app.Category("Groceries");
        var rent = await app.Category("Rent");
        var buffer = await app.Category("Buffer");
        await app.SetNeed(groceries, "weekly", 2_500);
        await app.SetNeed(rent, "fortnightly", 12_000);
        await app.Api.Ok(app.Api.Patch($"/api/categories/{buffer}", new { isMonthlyBuffer = true }));
        return (app, buffer, groceries);
    }

    [Fact]
    public async Task The_buffer_in_a_long_month_offers_its_release_amount()
    {
        var (app, buffer, groceries) = await BufferAsync();
        using var _ = app;
        await app.Allocate("2026-12", buffer, 10_000);

        var january = await app.Month("2027-01");
        Assert.Equal(5_667, january.GetProperty("buffer").Cents("releaseCents"));
        Assert.Equal(5_667, SpareOf(january, buffer));

        var result = await app.Api.Ok(FundFrom(app.Api, buffer, month: "2027-01"));
        // Groceries comes first and asks 125.00 in January's five Fridays, so it takes all 56.67.
        Assert.Equal([(groceries, 5_667L)], Pairs(result.GetProperty("funded")));
        Assert.Equal(0, result.GetProperty("month").GetProperty("buffer").Cents("releaseCents"));
    }

    [Fact]
    public async Task The_buffer_in_a_short_month_offers_only_what_it_holds_above_its_Needed()
    {
        var (app, buffer, _) = await BufferAsync();
        using var _ = app;
        await app.Allocate("2026-12", buffer, 5_000);

        var december = await app.Month("2026-12");
        Assert.Equal(2_833, december.Figures(buffer).Cents("monthNeededCents"));
        Assert.Equal(5_000 - 2_833, SpareOf(december, buffer));
    }

    // ---- Who is a source ----

    [Fact]
    public async Task A_payment_category_and_a_hidden_category_have_nothing_spare_and_fund_nothing()
    {
        var (app, holiday, _, _) = await HouseholdAsync();
        using var _ = app;
        var card = await app.Api.CreateAccount("Coral Card", group: "credit", openingCents: 0, asAt: "2026-12-01");
        var payment = (await app.Api.Account(card)).GetProperty("paymentCategoryId").GetGuid();
        await app.Allocate("2026-12", payment, 20_000);
        await app.Api.Ok(app.Api.Patch($"/api/categories/{holiday}", new { isHidden = true }));
        var month = await app.Month("2026-12");
        Assert.Equal(0, SpareOf(month, payment));
        Assert.Equal(0, SpareOf(month, holiday));

        foreach (var source in new[] { payment, holiday })
        {
            var result = await app.Api.Ok(FundFrom(app.Api, source));
            Assert.Equal(0, result.Cents("allocatedCents"));
            Assert.Equal(JsonValueKind.Null, result.GetProperty("undoStepId").ValueKind);
        }
    }

    [Fact]
    public async Task Below_zero_with_a_source_is_refused_and_nothing_changes()
    {
        var (app, holiday, _, _) = await HouseholdAsync();
        using var _ = app;
        var before = (await app.Month("2026-12")).GetRawText();

        var detail = await TestApi.Problem(await FundFrom(app.Api, holiday, belowZero: true), HttpStatusCode.BadRequest);

        Assert.Equal("Choose a category to fund from or below zero, not both.", detail);
        Assert.Equal(before, (await app.Month("2026-12")).GetRawText());
    }

    [Fact]
    public async Task An_unknown_source_and_another_budgets_answer_alike_and_a_parent_is_the_moves_409()
    {
        var (app, _, _, _) = await HouseholdAsync();
        using var _ = app;
        var other = await BudgetKit.CreateBudgetAsync(app.Api.Client, BudgetKit.Name("Other"));
        var theirs = await app.Api.ForBudget(other).NewCategory("Theirs");
        var unknown = Guid.NewGuid();
        var group = await app.Api.CreateGroup("Home");
        var house = await app.Api.CreateCategory(group, "House");
        await app.Api.CreateCategory(group, "Repairs", parentId: house);
        var before = (await app.Month("2026-12")).GetRawText();

        Assert.Equal($"There is no category with id {unknown}.", await TestApi.Problem(await FundFrom(app.Api, unknown), HttpStatusCode.NotFound));
        var foreign = await TestApi.Problem(await FundFrom(app.Api, theirs), HttpStatusCode.NotFound);
        Assert.Equal($"There is no category with id {theirs}.", foreign);
        Assert.Equal("House holds line items. Allocate to its line items instead.",
            await TestApi.Problem(await FundFrom(app.Api, house), HttpStatusCode.Conflict));
        Assert.Equal(before, (await app.Month("2026-12")).GetRawText());
    }

    [Fact]
    public async Task A_null_source_is_Unallocated()
    {
        var (app, holiday, rent, power) = await HouseholdAsync();
        using var _ = app;

        var result = await app.Api.Ok(FundFrom(app.Api, null));

        Assert.Equal([(rent, 20_000L)], Pairs(result.GetProperty("funded")));
        Assert.Equal(30_000, result.GetProperty("month").Figures(holiday).Cents("allocatedCents"));
        Assert.Equal(0, result.GetProperty("month").Cents("unallocatedCents"));
        Assert.Contains((power, 15_000L), Pairs(result.GetProperty("leftShort")));
    }

    // ---- One undo step and the moves list ----

    private static List<string> Lines(JsonElement moves) => moves.GetProperty("lines").EnumerateArray()
        .Select(l => $"{l.Str("line")} {(l.GetProperty("kind").ValueKind == JsonValueKind.Null ? "-" : l.Str("kind"))} {l.Cents("beforeCents")}>{l.Cents("afterCents")} "
            + (l.GetProperty("otherCategoryId").ValueKind == JsonValueKind.Null ? "-" : l.Str("otherCategoryName"))).ToList();

    [Fact]
    public async Task One_undo_step_puts_back_the_source_and_every_target_and_the_moves_list_names_the_source()
    {
        using var app = new UndoApp();
        var (_, food) = await app.HouseholdAsync(openingCents: 100_000);
        var fuel = await app.Api.NewCategory("Fuel");
        var savings = await app.Api.NewCategory("Savings pot");
        await app.Api.Ok(app.Api.Put($"/api/categories/{food}/need", new { kind = "monthly", amountCents = 40_000 }));
        await app.Api.Ok(app.Api.Put($"/api/categories/{fuel}/need", new { kind = "monthly", amountCents = 20_000 }));
        await app.Api.Ok(app.Api.Put($"/api/budget/2026-11/categories/{savings}", new { allocatedCents = 90_000 }));
        await app.Api.Ok(app.Api.Put($"/api/budget/2026-11/categories/{fuel}", new { allocatedCents = 5_000 }));

        var funded = await app.Api.Ok(FundFrom(app.Api, savings, month: "2026-11"));
        Assert.Equal(55_000, funded.Cents("allocatedCents"));
        var november = funded.GetProperty("month");
        Assert.Equal((40_000L, 20_000L, 35_000L), (november.Figures(food).Cents("allocatedCents"), november.Figures(fuel).Cents("allocatedCents"), november.Figures(savings).Cents("allocatedCents")));
        Assert.Equal(["change fundedOthers 90000>35000 -", "change set 0>90000 -"], Lines(await app.Api.Get($"/api/budget/2026-11/categories/{savings}/moves")));
        Assert.Equal(["change fundedUnderfunded 0>40000 Savings pot"], Lines(await app.Api.Get($"/api/budget/2026-11/categories/{food}/moves")));
        Assert.Equal(["change fundedUnderfunded 5000>20000 Savings pot", "change set 0>5000 -"], Lines(await app.Api.Get($"/api/budget/2026-11/categories/{fuel}/moves")));

        await app.Undo(UndoApp.StepOf(funded));
        var undone = await app.Api.Get("/api/budget/2026-11");
        Assert.Equal((0L, 5_000L, 90_000L), (undone.Figures(food).Cents("allocatedCents"), undone.Figures(fuel).Cents("allocatedCents"), undone.Figures(savings).Cents("allocatedCents")));
        Assert.Equal(november.Cents("unallocatedCents"), undone.Cents("unallocatedCents"));
    }

    [Fact]
    public async Task From_a_category_round_trips_through_undo_and_redo()
    {
        using var app = new UndoApp();
        var (_, food) = await app.HouseholdAsync(openingCents: 100_000);
        var savings = await app.Api.NewCategory("Savings pot");
        await app.Api.Ok(app.Api.Put($"/api/categories/{food}/need", new { kind = "monthly", amountCents = 40_000 }));
        await app.Api.Ok(app.Api.Put($"/api/budget/2026-11/categories/{savings}", new { allocatedCents = 90_000 }));

        var step = await app.RoundTripAsync(() => app.Api.Ok(FundFrom(app.Api, savings, month: "2026-11")));

        Assert.Equal(["2026-11"], (await app.Redo(step)).GetProperty("months").EnumerateArray().Select(m => m.GetString()));
        Assert.Equal(50_000, (await app.Api.Get("/api/budget/2026-11")).Figures(savings).Cents("allocatedCents"));
    }

    [Fact]
    public async Task One_write_writes_one_row_per_category_it_changes()
    {
        using var app = new UndoApp();
        var (_, food) = await app.HouseholdAsync(openingCents: 100_000);
        var savings = await app.Api.NewCategory("Savings pot");
        await app.Api.Ok(app.Api.Put($"/api/categories/{food}/need", new { kind = "monthly", amountCents = 40_000 }));
        await app.Api.Ok(app.Api.Put($"/api/budget/2026-11/categories/{savings}", new { allocatedCents = 90_000 }));

        await app.Api.Ok(FundFrom(app.Api, savings, month: "2026-11"));

        await app.WithDbAsync(async db =>
        {
            var rows = await db.Set<AllocationChange>().Where(c => c.Kind == AllocationChangeKind.FundedOthers || c.Kind == AllocationChangeKind.FundedUnderfunded).ToListAsync();
            Assert.Equal(2, rows.Count);
            Assert.Equal((savings, (Guid?)null), rows.Where(r => r.Kind == AllocationChangeKind.FundedOthers).Select(r => (r.CategoryId, r.OtherCategoryId)).Single());
            Assert.Equal((food, (Guid?)savings), rows.Where(r => r.Kind == AllocationChangeKind.FundedUnderfunded).Select(r => (r.CategoryId, r.OtherCategoryId)).Single());
        });
    }

    /// <summary>
    /// A stale press (TODO.md, "A stale press can answer 'Nothing was underfunded.'"): the source has become the only
    /// underfunded category since the read, so nothing is funded and nothing is left short. The answer carries the source's
    /// own Underfunded as the write read it, so the client can say the source is short itself.
    /// </summary>
    [Fact]
    public async Task When_the_source_is_itself_the_only_underfunded_category_the_answer_says_how_short_it_is()
    {
        using var app = new FixedDateApp(Today);
        await app.Api.CreateAccount("Everyday", openingCents: 50_000, asAt: "2026-12-01");
        var groceries = await app.Category("Groceries");
        await app.SetNeed(groceries, "monthly", 40_000);
        await app.Allocate("2026-12", groceries, 10_000);

        var result = await app.Api.Ok(FundFrom(app.Api, groceries));

        Assert.Equal(0, result.Cents("allocatedCents"));
        Assert.Empty(result.GetProperty("funded").EnumerateArray());
        Assert.Empty(result.GetProperty("leftShort").EnumerateArray());
        Assert.Equal(30_000, result.Cents("sourceUnderfundedCents"));
    }

    [Fact]
    public async Task A_source_that_is_not_underfunded_answers_zero_and_funding_from_Unallocated_answers_null()
    {
        var (app, holiday, _, _) = await HouseholdAsync();
        using var _ = app;

        Assert.Equal(0, (await app.Api.Ok(FundFrom(app.Api, holiday))).Cents("sourceUnderfundedCents"));
        Assert.Equal(JsonValueKind.Null, (await app.Api.Ok(FundFrom(app.Api, null))).GetProperty("sourceUnderfundedCents").ValueKind);
    }

    [Fact]
    public void Every_change_kind_fits_its_column_of_twenty_characters()
    {
        foreach (var name in Enum.GetNames<AllocationChangeKind>())
            Assert.True(name.Length <= 20, $"{name} is longer than 20 characters");
    }
}
