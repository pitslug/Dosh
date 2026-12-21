using System.Net;
using System.Text.Json;
using Budgeting.Api.Categories;
using Budgeting.Api.Scheduled;
using Budgeting.Api.Tests.Budgets;
using Budgeting.Api.Tests.Undo;
using Budgeting.Engine.Needs;
using Microsoft.EntityFrameworkCore;
using NeedRow = Budgeting.Api.Categories.Need;

namespace Budgeting.Api.Tests.Budget;

/// <summary>
/// The monthly buffer through the API (docs/SPEC.md 2.2, 4.6, 4.9). Friday weeks, today Wednesday 2 December 2026:
/// December has four Fridays, January 2027 five. Groceries 25.00 a week (Plan 108.33) and Rent 120.00 a fortnight (Plan
/// 260.00) ask the buffer for 8.33 + 20.00 = 28.33 in December and give back 16.67 + 40.00 = 56.67 in January. Invented
/// figures.
/// </summary>
public class MonthlyBufferTests
{
    private const string Today = "2026-12-02";
    private const string Month = "2026-12";

    private sealed record Setup(FixedDateApp App, Guid Everyday, Guid Groceries, Guid Rent, Guid Buffer);

    /// <summary>5,000.00 in the bank from November, the two needs, and a category nominated as the buffer.</summary>
    private static async Task<Setup> ArrangeAsync(FixedDateApp app, bool nominate = true)
    {
        await app.Api.Ok(app.Api.Put("/api/settings", new { weekCountWeekday = "friday" }));
        var everyday = await app.Api.CreateAccount("Everyday", openingCents: 500000, asAt: "2026-11-01");
        var groceries = await app.Category("Groceries");
        var rent = await app.Category("Rent");
        var buffer = await app.Category("Buffer");
        await app.SetNeed(groceries, "weekly", 2500);
        await app.SetNeed(rent, "fortnightly", 12000);
        if (nominate) await Nominate(app.Api, buffer);
        return new Setup(app, everyday, groceries, rent, buffer);
    }

    private static Task<JsonElement> Nominate(TestApi api, Guid id, bool value = true) =>
        api.Ok(api.Patch($"/api/categories/{id}", new { isMonthlyBuffer = value }));

    private static JsonElement BufferOf(JsonElement month) => month.GetProperty("buffer");

    private static async Task<bool> FlagOf(TestApi api, Guid id) =>
        (await api.Get("/api/categories")).EnumerateArray().SelectMany(g => g.GetProperty("categories").EnumerateArray())
            .SelectMany(c => c.GetProperty("items").EnumerateArray().Prepend(c))
            .Single(c => c.Id() == id).GetProperty("isMonthlyBuffer").GetBoolean();

    // ---- The read ----

    [Fact]
    public async Task A_short_month_reads_the_buffer_asking_for_28_33_with_its_parts_and_outlook()
    {
        using var app = new FixedDateApp(Today);
        var s = await ArrangeAsync(app);

        var december = await app.Month("2026-12");
        var buffer = BufferOf(december);
        Assert.Equal(s.Buffer, buffer.GetProperty("categoryId").GetGuid());
        Assert.True(buffer.GetProperty("inEffect").GetBoolean());
        Assert.Equal(JsonValueKind.Null, buffer.GetProperty("notInEffect").ValueKind);
        Assert.Equal(2833, buffer.Cents("monthCents"));
        var parts = buffer.GetProperty("parts").EnumerateArray().Select(p =>
            (p.GetProperty("categoryId").GetGuid(), p.Cents("planCents"), p.Cents("baseCents"), p.Cents("differenceCents"))).ToList();
        Assert.Equal([(s.Groceries, 10833L, 10000L, 833L), (s.Rent, 26000L, 24000L, 2000L)], parts);
        Assert.Equal((0L, 0L, 0L), (buffer.Cents("releaseCents"), buffer.Cents("releaseSetToCents"), buffer.Cents("holdsCents")));

        var outlook = buffer.GetProperty("outlook").EnumerateArray().ToList();
        Assert.Equal(12, outlook.Count);
        Assert.Equal(("2026-12", 2833L, 2833L, false), (outlook[0].Str("month"), outlook[0].Cents("changeCents"), outlook[0].Cents("holdsAfterCents"), outlook[0].GetProperty("isLong").GetBoolean()));
        Assert.Equal(("2027-01", -5667L, -2834L, true), (outlook[1].Str("month"), outlook[1].Cents("changeCents"), outlook[1].Cents("holdsAfterCents"), outlook[1].GetProperty("isLong").GetBoolean()));
        Assert.Equal((-2837L, "2027-10"), (buffer.Cents("lowestCents"), buffer.Str("lowestMonth")));

        // The row: Needed 28.33 in the month, no Plan, no funded weeks; "Fund buffer" is its ordinary to-Needed option.
        var figures = december.Figures(s.Buffer);
        Assert.Equal((2833L, 2833L, 0L, "short"), (figures.Cents("monthNeededCents"), figures.Cents("underfundedCents"), figures.Cents("planCents"), figures.Str("status")));
        Assert.Equal(JsonValueKind.Null, figures.GetProperty("fundedWeeks").ValueKind);
        var need = december.CategoryIn(s.Buffer).GetProperty("need");
        Assert.Equal(("buffer", 2833L), (need.Str("kind"), need.Cents("amountCents")));
        Assert.Equal(2833, december.CategoryIn(s.Buffer).GetProperty("funding").Cents("toNeededCents"));
        Assert.Equal(0, december.CategoryIn(s.Buffer).GetProperty("funding").Cents("planAddCents"));
        Assert.Equal(0, december.Cents("planCostsCents") - (10833 + 26000));
    }

    [Fact]
    public async Task A_long_month_offers_to_release_the_difference_capped_at_what_the_buffer_holds()
    {
        using var app = new FixedDateApp(Today);
        var s = await ArrangeAsync(app);
        await app.Allocate("2026-12", s.Buffer, 10000);

        var january = await app.Month("2027-01");
        var buffer = BufferOf(january);
        Assert.Equal(-5667, buffer.Cents("monthCents"));
        Assert.Equal([(s.Groceries, 10833L, 12500L, -1667L), (s.Rent, 26000L, 30000L, -4000L)],
            buffer.GetProperty("parts").EnumerateArray().Select(p => (p.GetProperty("categoryId").GetGuid(), p.Cents("planCents"), p.Cents("baseCents"), p.Cents("differenceCents"))).ToList());
        Assert.Equal((5667L, -5667L, 10000L), (buffer.Cents("releaseCents"), buffer.Cents("releaseSetToCents"), buffer.Cents("holdsCents")));
        var first = buffer.GetProperty("outlook")[0];
        Assert.Equal((-5667L, 4333L, true), (first.Cents("changeCents"), first.Cents("holdsAfterCents"), first.GetProperty("isLong").GetBoolean()));
        Assert.Equal(0, january.Figures(s.Buffer).Cents("monthNeededCents"));

        // Release is the ordinary allocation; pressing it again releases nothing, and Unallocated rose by 56.67.
        await app.Allocate("2027-01", s.Buffer, buffer.Cents("releaseSetToCents"));
        var after = await app.Month("2027-01");
        Assert.Equal((0L, -5667L, 4333L), (BufferOf(after).Cents("releaseCents"), BufferOf(after).Cents("releaseSetToCents"), BufferOf(after).Cents("holdsCents")));
        Assert.Equal(january.Cents("unallocatedCents") + 5667, after.Cents("unallocatedCents"));

        // Holding only 28.33, release takes 28.33 and the buffer ends January at zero.
        using var small = new FixedDateApp(Today);
        var t = await ArrangeAsync(small);
        await small.Allocate("2026-12", t.Buffer, 2833);
        var held = BufferOf(await small.Month("2027-01"));
        Assert.Equal((2833L, -2833L, 2833L), (held.Cents("releaseCents"), held.Cents("releaseSetToCents"), held.Cents("holdsCents")));
    }

    [Fact]
    public async Task No_nominated_category_reads_buffer_null()
    {
        using var app = new FixedDateApp(Today);
        await ArrangeAsync(app, nominate: false);
        Assert.Equal(JsonValueKind.Null, (await app.Month("2026-12")).GetProperty("buffer").ValueKind);
    }

    [Fact]
    public async Task Hidden_categories_are_left_out_of_the_buffers_parts()
    {
        using var app = new FixedDateApp(Today);
        var s = await ArrangeAsync(app);
        await app.Api.Hide(s.Rent);
        var buffer = BufferOf(await app.Month("2026-12"));
        Assert.Equal(833, buffer.Cents("monthCents"));
        Assert.Equal([s.Groceries], buffer.GetProperty("parts").EnumerateArray().Select(p => p.GetProperty("categoryId").GetGuid()));
    }

    [Fact]
    public async Task Funded_ahead_and_the_Runway_read_the_same_before_and_after_nominating_a_buffer_that_holds_money()
    {
        using var app = new FixedDateApp(Today);
        var s = await ArrangeAsync(app, nominate: false);
        await app.Allocate("2026-12", s.Groceries, 10000);
        await app.Allocate("2026-12", s.Buffer, 50000);

        async Task<string> Picture()
        {
            var month = await app.Month("2026-12");
            var runway = await app.Api.Get("/api/budget/2026-12/runway?scale=week");
            return string.Join("\n", month.GetProperty("fundedAhead").GetRawText(), month.Figures(s.Groceries).GetRawText(),
                month.Figures(s.Buffer).GetProperty("fundedWeeks").GetRawText(), runway.GetRawText());
        }

        var before = await Picture();
        await Nominate(app.Api, s.Buffer);
        Assert.Equal(before, await Picture());
    }

    [Fact]
    public async Task A_budget_whose_only_need_is_the_buffer_shows_no_funded_ahead_as_before()
    {
        using var app = new FixedDateApp(Today);
        await app.Api.CreateAccount("Everyday", openingCents: 100000, asAt: "2026-11-01");
        var buffer = await app.Category("Buffer");
        await app.Allocate("2026-12", buffer, 20000);
        var before = await app.Month("2026-12");
        await Nominate(app.Api, buffer);
        var after = await app.Month("2026-12");

        Assert.Equal(JsonValueKind.Null, after.GetProperty("fundedAhead").ValueKind);
        Assert.Equal(before.GetProperty("fundedAhead").GetRawText(), after.GetProperty("fundedAhead").GetRawText());
        Assert.Equal(0, BufferOf(after).Cents("monthCents"));
        Assert.Empty((await app.Api.Get("/api/budget/2026-12/runway?scale=week")).GetProperty("rows").EnumerateArray());
    }

    // ---- After a release, nothing puts the money back ----

    [Fact]
    public async Task After_the_worked_example_release_no_funding_figure_or_button_puts_the_money_back()
    {
        // docs/SPEC.md 2.2: 100.00 allocated to the buffer in December, nothing spent; January released to -56.67.
        using var app = new FixedDateApp(Today);
        var s = await ArrangeAsync(app);
        await app.Allocate("2026-12", s.Buffer, 10000);
        var before = await app.Month("2027-01");
        await app.Allocate("2027-01", s.Buffer, BufferOf(before).Cents("releaseSetToCents"));

        // At both scales the read takes (owner, 3 December 2026: the month, and the week for the Runway).
        foreach (var scale in new[] { "week", "month" })
        {
            var month = await app.Month("2027-01", $"?scale={scale}");
            var figures = month.Figures(s.Buffer);
            var funding = month.CategoryIn(s.Buffer).GetProperty("funding");
            Assert.Equal((-5667L, 0L, "covered"), (figures.Cents("allocatedCents"), figures.Cents("underfundedCents"), figures.Str("status")));
            Assert.Equal((-5667L, -5667L, 0L, 0L), (funding.Cents("toNeededCents"), funding.Cents("toCoverShortfallCents"), funding.Cents("periodAddCents"), funding.Cents("planAddCents")));
            Assert.Equal(0, BufferOf(month).Cents("releaseCents"));
            if (scale is "week") Assert.Equal(0, figures.Cents("neededCents"));
        }

        // Underfunded totals are the same as before the release.
        var after = await app.Month("2027-01");
        long Total(JsonElement m) => m.GetProperty("groups").EnumerateArray().Sum(g => g.GetProperty("totals").Cents("underfundedCents"));
        Assert.Equal(Total(before), Total(after));
        Assert.Equal(before.Figures(s.Buffer).Cents("underfundedCents"), after.Figures(s.Buffer).Cents("underfundedCents"));

        // Fund underfunded with Unallocated above zero, then fund-period to Needed and to Plan: the buffer is left alone.
        Assert.True(after.Cents("unallocatedCents") > 0);
        var funded = await app.Api.Ok(app.Api.Post("/api/budget/2027-01/fund-underfunded", new { }));
        Assert.DoesNotContain(funded.GetProperty("funded").EnumerateArray(), f => f.GetProperty("categoryId").GetGuid() == s.Buffer);
        foreach (var scale in new[] { "week", "fortnight", "month" })
            foreach (var to in new[] { "needed", "plan" })
                Assert.Equal(0, (await app.Api.Ok(app.Api.Post("/api/budget/2027-01/fund-period", new { categoryId = s.Buffer, scale, to }))).Cents("allocatedCents"));

        var last = await app.Month("2027-01");
        Assert.Equal(-5667, last.Figures(s.Buffer).Cents("allocatedCents"));
        Assert.Equal(0, BufferOf(last).Cents("releaseCents"));
    }

    // ---- The release cap looks at later months ----

    [Fact]
    public async Task Releasing_April_then_January_never_takes_April_below_zero()
    {
        // 100.00 held from December. April 2027 has five Fridays: releasing it first leaves 43.33 from April on, so
        // January may then release only 43.33, not 56.67.
        using var app = new FixedDateApp(Today);
        var s = await ArrangeAsync(app);
        await app.Allocate("2026-12", s.Buffer, 10000);
        var april = BufferOf(await app.Month("2027-04"));
        Assert.Equal((5667L, -5667L), (april.Cents("releaseCents"), april.Cents("releaseSetToCents")));
        await app.Allocate("2027-04", s.Buffer, -5667);

        var january = BufferOf(await app.Month("2027-01"));
        Assert.Equal((4333L, -4333L, 10000L), (january.Cents("releaseCents"), january.Cents("releaseSetToCents"), january.Cents("holdsCents")));
        await app.Allocate("2027-01", s.Buffer, -4333);
        var afterApril = await app.Month("2027-04");
        Assert.Equal(0, afterApril.Figures(s.Buffer).Cents("availableCents"));
        Assert.Equal(0, afterApril.Cents("cashOverspentCents"));
    }

    [Fact]
    public async Task A_past_long_month_released_after_the_money_was_moved_out_later_releases_only_what_stayed()
    {
        // Today 10 March 2027. 100.00 held from December; 80.00 moved out of the buffer in February. January may
        // release only the 20.00 that is still there in February.
        using var app = new FixedDateApp("2027-03-10");
        var s = await ArrangeAsync(app);
        await app.Allocate("2026-12", s.Buffer, 10000);
        await app.Allocate("2027-02", s.Buffer, -8000);

        var january = BufferOf(await app.Month("2027-01"));
        Assert.Equal((2000L, -2000L, 10000L), (january.Cents("releaseCents"), january.Cents("releaseSetToCents"), january.Cents("holdsCents")));
    }

    [Fact]
    public async Task Money_added_in_a_later_month_does_not_change_the_release()
    {
        using var app = new FixedDateApp(Today);
        var s = await ArrangeAsync(app);
        await app.Allocate("2026-12", s.Buffer, 2833);
        await app.Allocate("2027-02", s.Buffer, 5000);
        var january = BufferOf(await app.Month("2027-01"));
        Assert.Equal((2833L, -2833L), (january.Cents("releaseCents"), january.Cents("releaseSetToCents")));
    }

    [Fact]
    public async Task On_the_buffer_a_malformed_need_is_refused_for_its_body_first()
    {
        using var app = new FixedDateApp(Today);
        var s = await ArrangeAsync(app);
        Assert.Equal("Choose what this category needs: nothing, an amount each week, fortnight or month, or an amount by a date.",
            await UndoApp.Refused(await app.Api.Put($"/api/categories/{s.Buffer}/need", new { amountCents = 100 }), HttpStatusCode.BadRequest, "need_invalid"));
    }

    [Fact]
    public async Task The_refusals_say_nominated_when_the_buffer_is_not_in_effect()
    {
        using var app = new FixedDateApp(Today);
        var s = await ArrangeAsync(app);
        var second = await app.Category("Second");
        await SetFlagDirectly(app, second);
        Assert.Equal("Buffer is the monthly buffer, so it takes no Needed amount.",
            await UndoApp.Refused(await app.Api.Put($"/api/categories/{s.Buffer}/need", new { kind = "monthly", amountCents = 100 }), HttpStatusCode.Conflict, "buffer_takes_no_need"));
    }

    // ---- Funding ----

    [Fact]
    public async Task Fund_underfunded_funds_the_buffers_Needed_in_a_short_month_and_ignores_it_in_a_long_month()
    {
        using var app = new FixedDateApp(Today);
        var s = await ArrangeAsync(app);

        var december = await app.Api.Ok(app.Api.Post("/api/budget/2026-12/fund-underfunded", new { }));
        Assert.Contains(december.GetProperty("funded").EnumerateArray(), f => f.GetProperty("categoryId").GetGuid() == s.Buffer && f.Cents("amountCents") == 2833);

        var january = await app.Api.Ok(app.Api.Post("/api/budget/2027-01/fund-underfunded", new { }));
        Assert.DoesNotContain(january.GetProperty("funded").EnumerateArray(), f => f.GetProperty("categoryId").GetGuid() == s.Buffer);
        Assert.Equal(0, (await app.Month("2027-01")).Figures(s.Buffer).Cents("allocatedCents"));
    }

    [Fact]
    public async Task Undoing_a_release_is_the_ordinary_allocation_undo()
    {
        using var app = new UndoApp();
        var groceries = await app.Api.NewCategory("Groceries");
        var buffer = await app.Api.NewCategory("Buffer");
        await app.Api.Ok(app.Api.Put($"/api/categories/{groceries}/need", new { kind = "weekly", amountCents = 2500 }));
        await Nominate(app.Api, buffer);
        await app.Api.Ok(app.Api.Put($"/api/budget/2026-12/categories/{buffer}", new { allocatedCents = 5000 }));

        var before = BufferOf(await app.Api.Get("/api/budget/2027-01"));
        Assert.Equal((1667L, -1667L), (before.Cents("releaseCents"), before.Cents("releaseSetToCents")));
        var released = await app.Api.Ok(app.Api.Put($"/api/budget/2027-01/categories/{buffer}", new { allocatedCents = -1667 }));
        Assert.Equal(0, BufferOf(released).Cents("releaseCents"));

        await app.Undo(UndoApp.StepOf(released));
        Assert.Equal(1667, BufferOf(await app.Api.Get("/api/budget/2027-01")).Cents("releaseCents"));
        await app.Redo(UndoApp.StepOf(released));
        Assert.Equal(0, BufferOf(await app.Api.Get("/api/budget/2027-01")).Cents("releaseCents"));
    }

    // ---- Nominating ----

    [Fact]
    public async Task The_category_read_returns_the_flag_and_nominating_another_clears_the_first()
    {
        using var app = new FixedDateApp(Today);
        var a = await app.Category("Buffer A");
        var b = await app.Category("Buffer B");

        var view = await Nominate(app.Api, a);
        Assert.True(view.GetProperty("isMonthlyBuffer").GetBoolean());
        Assert.True(await FlagOf(app.Api, a));

        await Nominate(app.Api, b);
        Assert.False(await FlagOf(app.Api, a));
        Assert.True(await FlagOf(app.Api, b));
        Assert.Equal(b, BufferOf(await app.Month("2026-12")).GetProperty("categoryId").GetGuid());

        // Nominating it again changes nothing; clearing it leaves no buffer.
        await Nominate(app.Api, b);
        Assert.True(await FlagOf(app.Api, b));
        await Nominate(app.Api, b, false);
        Assert.False(await FlagOf(app.Api, b));
        Assert.Equal(JsonValueKind.Null, (await app.Month("2026-12")).GetProperty("buffer").ValueKind);
    }

    [Fact]
    public async Task An_empty_flag_is_refused()
    {
        using var app = new FixedDateApp(Today);
        var a = await app.Category("Buffer A");
        var detail = await TestApi.Problem(await app.Api.Send(HttpMethod.Patch, $"/api/categories/{a}", "{\"isMonthlyBuffer\":null}"), HttpStatusCode.BadRequest);
        Assert.Equal("isMonthlyBuffer cannot be empty.", detail);
    }

    [Fact]
    public async Task Another_budgets_category_answers_as_an_unknown_one()
    {
        using var app = new FixedDateApp(Today);
        var other = await BudgetKit.CreateBudgetAsync(app.Api.Client, BudgetKit.Name("Other"));
        var theirs = await app.Api.ForBudget(other).NewCategory("Theirs");

        var foreign = await BudgetKit.RefusalAsync(await app.Api.Patch($"/api/categories/{theirs}", new { isMonthlyBuffer = true }));
        var unknown = await BudgetKit.RefusalAsync(await app.Api.Patch($"/api/categories/{Guid.NewGuid()}", new { isMonthlyBuffer = true }));
        Assert.Equal(unknown, foreign);
        Assert.StartsWith("404", foreign);
        Assert.False(await FlagOf(app.Api.ForBudget(other), theirs));
    }

    // ---- Refusals ----

    [Fact]
    public async Task Nominating_a_hidden_category_or_one_under_a_hidden_category_is_refused()
    {
        using var app = new FixedDateApp(Today);
        var hidden = await app.Category("Hidden");
        await app.Api.Hide(hidden);
        Assert.Equal("Hidden is hidden. Show it before making it the monthly buffer.",
            await UndoApp.Refused(await app.Api.Patch($"/api/categories/{hidden}", new { isMonthlyBuffer = true }), HttpStatusCode.Conflict, "buffer_not_allowed"));

        var group = await app.Api.CreateGroup("Spare");
        var parent = await app.Api.CreateCategory(group, "Holder");
        var item = await app.Api.CreateCategory(group, "Inside", parent);
        await app.Api.Hide(parent);
        Assert.Equal("Inside is under Holder, which is hidden. Show it before making it the monthly buffer.",
            await UndoApp.Refused(await app.Api.Patch($"/api/categories/{item}", new { isMonthlyBuffer = true }), HttpStatusCode.Conflict, "buffer_not_allowed"));
        Assert.False(await FlagOf(app.Api, hidden));
        Assert.False(await FlagOf(app.Api, item));
    }

    [Fact]
    public async Task Nominating_a_category_with_line_items_a_payment_category_or_one_with_a_need_is_refused()
    {
        using var app = new FixedDateApp(Today);
        var group = await app.Api.CreateGroup("Spare");
        var parent = await app.Api.CreateCategory(group, "Holder");
        await app.Api.CreateCategory(group, "Inside", parent);
        Assert.Equal("Holder holds line items, so it cannot be the monthly buffer.",
            await UndoApp.Refused(await app.Api.Patch($"/api/categories/{parent}", new { isMonthlyBuffer = true }), HttpStatusCode.Conflict, "buffer_not_allowed"));

        var card = await app.Api.CreateAccount("Visa", group: "credit");
        var payment = (await app.Api.Account(card)).GetProperty("paymentCategoryId").GetGuid();
        Assert.Equal("Visa is a payment category, so it cannot be the monthly buffer.",
            await UndoApp.Refused(await app.Api.Patch($"/api/categories/{payment}", new { isMonthlyBuffer = true }), HttpStatusCode.Conflict, "buffer_not_allowed"));

        var weekly = await app.Category("Weekly");
        await app.SetNeed(weekly, "weekly", 1000);
        Assert.Equal("Weekly has a Needed amount. Remove it before making it the monthly buffer: the buffer works out its own.",
            await UndoApp.Refused(await app.Api.Patch($"/api/categories/{weekly}", new { isMonthlyBuffer = true }), HttpStatusCode.Conflict, "buffer_not_allowed"));

        var dated = await app.Category("Dated");
        await app.MonthlyBill("Netflix", dated, 2800, 15, "2026-12-15");
        Assert.Equal("Dated has a need by a date. Move it to another category before making it the monthly buffer.",
            await UndoApp.Refused(await app.Api.Patch($"/api/categories/{dated}", new { isMonthlyBuffer = true }), HttpStatusCode.Conflict, "buffer_not_allowed"));

        foreach (var id in new[] { parent, payment, weekly, dated }) Assert.False(await FlagOf(app.Api, id));
    }

    [Fact]
    public async Task A_refusal_names_the_need_the_reads_show_beside_a_need_row_that_cannot_be_read()
    {
        using var app = new FixedDateApp(Today);
        var dated = await app.Category("Dated beside odd");
        await app.MonthlyBill("Streaming", dated, 2800, 15, "2026-12-15");
        // A Needs row of kind 7, stored before choices had to be words: no read shows it, so the refusal does not name it.
        await app.WithDbAsync(async db =>
        {
            db.Add(new NeedRow { CategoryId = dated, Kind = NeedKind.Weekly, AmountCents = 9_900, Mode = NeedMode.TopUp });
            await db.SaveChangesAsync();
        });
        await app.WithDbAsync(db => db.Database.ExecuteSqlRawAsync("UPDATE \"Needs\" SET \"Kind\" = {0} WHERE \"CategoryId\" = {1}", "7", dated));

        Assert.Equal("Dated beside odd has a need by a date. Move it to another category before making it the monthly buffer.",
            await UndoApp.Refused(await app.Api.Patch($"/api/categories/{dated}", new { isMonthlyBuffer = true }), HttpStatusCode.Conflict, "buffer_not_allowed"));
    }

    [Fact]
    public async Task The_buffer_takes_no_Needed_amount_and_no_need_by_a_date()
    {
        using var app = new FixedDateApp(Today);
        var s = await ArrangeAsync(app);
        Assert.Equal("Buffer is the monthly buffer, so it takes no Needed amount.",
            await UndoApp.Refused(await app.Api.Put($"/api/categories/{s.Buffer}/need", new { kind = "monthly", amountCents = 100 }), HttpStatusCode.Conflict, "buffer_takes_no_need"));
        Assert.Equal("Buffer is the monthly buffer, so it takes no need by a date.",
            await UndoApp.Refused(await app.Api.Post("/api/scheduled-items", new
            {
                kind = "bill", name = "Netflix", amountCents = 2800, categoryId = s.Buffer, startDate = "2026-12-15",
                schedule = new { pattern = "monthlyOnDay", dayOfMonth = 15 },
            }), HttpStatusCode.Conflict, "buffer_takes_no_need"));

        // Moving an existing need by a date onto it is refused the same way.
        var dated = await app.Category("Dated");
        var bill = await app.MonthlyBill("Netflix", dated, 2800, 15, "2026-12-15");
        Assert.Equal("Buffer is the monthly buffer, so it takes no need by a date.",
            await UndoApp.Refused(await app.Api.Patch($"/api/scheduled-items/{bill}", new { categoryId = s.Buffer }), HttpStatusCode.Conflict, "buffer_takes_no_need"));

        // Removing a need (an empty body) is not a need.
        await app.Api.Ok(app.Api.Put($"/api/categories/{s.Buffer}/need", null));
        Assert.True(BufferOf(await app.Month("2026-12")).GetProperty("inEffect").GetBoolean());
    }

    [Fact]
    public async Task The_buffer_takes_no_line_items_by_adding_or_moving()
    {
        using var app = new FixedDateApp(Today);
        var s = await ArrangeAsync(app);
        var group = (await app.Api.Get("/api/categories")).EnumerateArray()
            .Single(g => g.GetProperty("categories").EnumerateArray().Any(c => c.Id() == s.Buffer)).Id();
        Assert.Equal("Buffer is the monthly buffer, so it cannot hold line items.",
            await UndoApp.Refused(await app.Api.Post("/api/categories", new { groupId = group, parentId = s.Buffer, name = "Inside" }), HttpStatusCode.Conflict, "buffer_takes_no_items"));
        var spare = await app.Category("Spare");
        Assert.Equal("Buffer is the monthly buffer, so it cannot hold line items.",
            await UndoApp.Refused(await app.Api.Patch($"/api/categories/{spare}", new { parentId = s.Buffer }), HttpStatusCode.Conflict, "buffer_takes_no_items"));
    }

    [Fact]
    public async Task Hiding_the_buffer_is_refused_but_hiding_its_parent_and_deleting_it_are_allowed()
    {
        using var app = new FixedDateApp(Today);
        var s = await ArrangeAsync(app);
        Assert.Equal("Buffer is the monthly buffer. Choose another category as the buffer, or none, before hiding it.",
            await UndoApp.Refused(await app.Api.Post($"/api/budget/{Month}/hide", new { categoryId = s.Buffer }), HttpStatusCode.Conflict, "buffer_stays_shown"));

        // Once the flag is cleared it may be hidden.
        await app.Api.Ok(app.Api.Patch($"/api/categories/{s.Buffer}", new { isMonthlyBuffer = false }));
        await app.Api.Hide(s.Buffer, Month);
        await app.Api.Ok(app.Api.Patch($"/api/categories/{s.Buffer}", new { isHidden = false }));
        await Nominate(app.Api, s.Buffer);

        // A buffer that is a line item: hiding its parent is allowed and takes it out of effect.
        var group = await app.Api.CreateGroup("Spare");
        var parent = await app.Api.CreateCategory(group, "Holder");
        var item = await app.Api.CreateCategory(group, "Inside", parent);
        await Nominate(app.Api, item);
        await app.Api.Hide(parent);
        var buffer = BufferOf(await app.Month("2026-12"));
        Assert.Equal((item, false, "hidden"), (buffer.GetProperty("categoryId").GetGuid(), buffer.GetProperty("inEffect").GetBoolean(), buffer.Str("notInEffect")));

        Assert.Equal(HttpStatusCode.NoContent, (await app.Api.Delete($"/api/categories/{item}")).StatusCode);
        Assert.Equal(JsonValueKind.Null, (await app.Month("2026-12")).GetProperty("buffer").ValueKind);
    }

    // ---- In effect, for every stale route ----

    /// <summary>Reads the buffer object and checks nothing was synthesised: no need on the row and no Needed.</summary>
    private static async Task AssertNotInEffect(FixedDateApp app, Guid id, string word)
    {
        var month = await app.Month("2026-12");
        var buffer = BufferOf(month);
        Assert.Equal((id, false, word), (buffer.GetProperty("categoryId").GetGuid(), buffer.GetProperty("inEffect").GetBoolean(), buffer.Str("notInEffect")));
        Assert.Equal(JsonValueKind.Null, buffer.GetProperty("monthCents").ValueKind);
        Assert.Empty(buffer.GetProperty("parts").EnumerateArray());
        Assert.Empty(buffer.GetProperty("outlook").EnumerateArray());
        var row = month.AllCategories().Single(c => c.Id() == id);
        Assert.NotEqual("buffer", row.GetProperty("need").ValueKind == JsonValueKind.Null ? null : row.GetProperty("need").Str("kind"));
    }

    private static Task SetFlagDirectly(FixedDateApp app, Guid id) =>
        app.WithDbAsync(async db =>
        {
            (await db.Set<Category>().SingleAsync(c => c.Id == id)).IsMonthlyBuffer = true;
            await db.SaveChangesAsync();
        });

    [Fact]
    public async Task A_hidden_buffer_is_not_in_effect()
    {
        using var app = new FixedDateApp(Today);
        var s = await ArrangeAsync(app);
        await app.WithDbAsync(async db =>
        {
            (await db.Set<Category>().SingleAsync(c => c.Id == s.Buffer)).IsHidden = true;
            await db.SaveChangesAsync();
        });
        await AssertNotInEffect(app, s.Buffer, "hidden");
    }

    [Fact]
    public async Task A_buffer_holding_line_items_is_not_in_effect()
    {
        using var app = new FixedDateApp(Today);
        var s = await ArrangeAsync(app);
        await app.WithDbAsync(async db =>
        {
            var buffer = await db.Set<Category>().SingleAsync(c => c.Id == s.Buffer);
            db.Add(new Category { GroupId = buffer.GroupId, ParentId = buffer.Id, Name = BudgetKit.Name("Inside") });
            await db.SaveChangesAsync();
        });
        await AssertNotInEffect(app, s.Buffer, "hasItems");
    }

    [Fact]
    public async Task A_buffer_with_a_stored_need_is_not_in_effect()
    {
        using var app = new FixedDateApp(Today);
        var s = await ArrangeAsync(app);
        await app.WithDbAsync(async db =>
        {
            db.Add(new NeedRow { CategoryId = s.Buffer, Kind = NeedKind.Monthly, AmountCents = 1000, Mode = NeedMode.TopUp });
            await db.SaveChangesAsync();
        });
        await AssertNotInEffect(app, s.Buffer, "hasNeed");
    }

    [Fact]
    public async Task A_buffer_named_by_a_need_by_a_date_is_not_in_effect()
    {
        using var app = new FixedDateApp(Today);
        var s = await ArrangeAsync(app, nominate: false);
        await app.MonthlyBill("Netflix", s.Buffer, 2800, 15, "2026-12-15");
        await SetFlagDirectly(app, s.Buffer);
        await AssertNotInEffect(app, s.Buffer, "hasNeed");
    }

    [Fact]
    public async Task A_payment_category_flagged_as_the_buffer_is_not_in_effect()
    {
        using var app = new FixedDateApp(Today);
        await ArrangeAsync(app, nominate: false);
        var card = await app.Api.CreateAccount("Visa", group: "credit");
        var payment = (await app.Api.Account(card)).GetProperty("paymentCategoryId").GetGuid();
        await SetFlagDirectly(app, payment);
        await AssertNotInEffect(app, payment, "notNormal");
    }

    [Fact]
    public async Task Several_flagged_categories_put_none_in_effect()
    {
        using var app = new FixedDateApp(Today);
        var s = await ArrangeAsync(app);
        var second = await app.Category("Second");
        await SetFlagDirectly(app, second);
        await AssertNotInEffect(app, s.Buffer, "several");

        // Nominating one of them through the API clears the other.
        await Nominate(app.Api, second);
        Assert.False(await FlagOf(app.Api, s.Buffer));
        Assert.True(BufferOf(await app.Month("2026-12")).GetProperty("inEffect").GetBoolean());
    }

    // ---- A race ----

    /// <summary>
    /// The race below can only be shown on Postgres; what it rests on can be shown anywhere: a nomination, and clearing the
    /// flag, ask for a serialisable transaction, and a patch that touches neither asks for none.
    /// </summary>
    [Fact]
    public async Task A_nomination_and_clearing_the_flag_run_in_a_serialisable_transaction()
    {
        using var app = new UndoApp();
        var a = await app.Api.NewCategory("Serial buffer");

        app.Levels.Clear();
        await app.Api.Ok(app.Api.Patch($"/api/categories/{a}", new { priority = "critical" }));
        Assert.DoesNotContain(System.Data.IsolationLevel.Serializable, app.Levels.Seen);

        await app.Api.Ok(app.Api.Patch($"/api/categories/{a}", new { isMonthlyBuffer = true }));
        Assert.Equal([System.Data.IsolationLevel.Serializable], app.Levels.Seen);

        app.Levels.Clear();
        await app.Api.Ok(app.Api.Patch($"/api/categories/{a}", new { isMonthlyBuffer = false }));
        Assert.Equal([System.Data.IsolationLevel.Serializable], app.Levels.Seen);
    }

    [PostgresFact]
    public async Task Two_nominations_at_once_leave_exactly_one_buffer()
    {
        // Each nomination reads the budget's flagged categories and clears them; only the serialisable transaction stops
        // the one that read before the other saved from leaving two flagged.
        using var app = new UndoApp();
        var a = await app.Api.NewCategory("Buffer A");
        var b = await app.Api.NewCategory("Buffer B");
        HttpStatusCode? raced = null;
        app.Race.When = db => db.ChangeTracker.Entries<Category>().Any(e => e.Entity.Id == a && e.Entity.IsMonthlyBuffer && e.State == EntityState.Modified);
        app.Race.Race = async () => raced = (await app.Api.Patch($"/api/categories/{b}", new { isMonthlyBuffer = true })).StatusCode;
        app.Levels.Clear();

        var first = await app.Api.Patch($"/api/categories/{a}", new { isMonthlyBuffer = true });

        Assert.True(app.Race.Ran);
        // What the outcome rests on, checked first so the test fails here, plainly, if the guard is ever taken away: both
        // nominations (the raced one inside the first) ran in serialisable transactions.
        Assert.Equal([System.Data.IsolationLevel.Serializable, System.Data.IsolationLevel.Serializable], app.Levels.Seen);
        Assert.Equal(HttpStatusCode.OK, raced);
        Assert.Equal(HttpStatusCode.Conflict, first.StatusCode);
        var flagged = 0;
        await app.WithDbAsync(async db => flagged = await db.Set<Category>().CountAsync(c => c.IsMonthlyBuffer));
        Assert.Equal(1, flagged);
    }
}
