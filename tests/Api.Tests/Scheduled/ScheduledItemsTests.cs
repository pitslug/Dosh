using System.Net;
using System.Text.Json;
using Budgeting.Api.Scheduled;
using Budgeting.Api.Tests.Budget;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Scheduled;

public class ScheduledItemsTests
{
    private static object Monthly(int day) => new { pattern = "monthlyOnDay", dayOfMonth = day };

    [Fact]
    public async Task Bill_is_listed_with_its_schedule_unused_fields_null_and_its_next_due()
    {
        using var app = new FixedDateApp("2026-11-30");
        var internet = await app.Category("Internet");

        var bill = await app.CreateScheduled(new
        {
            kind = "bill", name = "Internet", amountCents = 8900, categoryId = internet, startDate = "2026-12-18",
            schedule = new { pattern = "monthlyOnDay", dayOfMonth = 18, nth = "first", weekday = "monday", weekendRule = "nextWeekday" },
        });

        Assert.Equal("bill", bill.Str("kind"));
        Assert.Equal("topUp", bill.Str("mode"));
        Assert.False(bill.TryGetProperty("accountId", out _));
        Assert.Equal("2026-12-18", bill.Str("nextDue"));
        var schedule = bill.GetProperty("schedule");
        Assert.Equal("monthlyOnDay", schedule.Str("pattern"));
        Assert.Equal(18, schedule.GetProperty("dayOfMonth").GetInt32());
        Assert.Equal(1, schedule.GetProperty("everyN").GetInt32());
        Assert.Equal(JsonValueKind.Null, schedule.GetProperty("nth").ValueKind);
        Assert.Equal(JsonValueKind.Null, schedule.GetProperty("weekday").ValueKind);
        Assert.Equal(JsonValueKind.Null, schedule.GetProperty("secondDayOfMonth").ValueKind);
        Assert.Equal("nextWeekday", schedule.Str("weekendRule"));
        Assert.True(bill.GetProperty("isActive").GetBoolean());

        var listed = Assert.Single((await app.Api.Get("/api/scheduled-items")).EnumerateArray());
        Assert.Equal(bill.Id(), listed.Id());

        // The category tree reports the bill as the category's need.
        var tree = await app.Api.Get("/api/categories");
        var need = tree.EnumerateArray().SelectMany(g => g.GetProperty("categories").EnumerateArray()).Single(c => c.Id() == internet).GetProperty("need");
        Assert.Equal("bill", need.Str("kind"));
        Assert.Equal(bill.Id(), need.GetProperty("scheduledItemId").GetGuid());
        // A need by a date has a mode like any other need (docs/SPEC.md 4.15).
        Assert.Equal("topUp", need.Str("mode"));
    }

    [Fact]
    public async Task Preview_lists_the_owners_pay_dates_from_the_engine()
    {
        using var app = new FixedDateApp("2026-11-30");
        var schedule = new { pattern = "monthlyNthWeekday", nth = "last", weekday = "friday", offsetDays = 5 };

        var preview = await app.Api.Ok(app.Api.Post("/api/scheduled-items/preview", new { startDate = "2026-11-05", schedule, count = 4 }));
        Assert.Equal(["2026-12-02", "2026-12-30", "2027-02-03", "2027-03-03"], preview.GetProperty("dates").EnumerateArray().Select(d => d.GetString()));

        // Counting from 1 November also catches 4 November (last Friday of October, 30 October, plus 5 days).
        var fromFirst = await app.Api.Ok(app.Api.Post("/api/scheduled-items/preview", new { startDate = "2026-11-01", schedule }));
        Assert.Equal(6, fromFirst.GetProperty("dates").GetArrayLength());
        Assert.Equal("2026-11-04", fromFirst.GetProperty("dates")[0].GetString());

        var clamped = await app.Api.Ok(app.Api.Post("/api/scheduled-items/preview", new { startDate = "2026-11-01", schedule, count = 500 }));
        Assert.Equal(24, clamped.GetProperty("dates").GetArrayLength());
        Assert.Empty((await app.Api.Get("/api/scheduled-items")).EnumerateArray());
    }

    [Fact]
    public async Task Preview_refuses_an_invalid_schedule_or_start_like_a_save()
    {
        using var app = new FixedDateApp("2026-11-30");
        var bad = await app.Api.Post("/api/scheduled-items/preview", new { startDate = "2026-11-01", schedule = new { pattern = "monthlyOnDay", dayOfMonth = 32 } });
        Assert.Contains("schedule is not valid", await TestApi.Problem(bad, HttpStatusCode.BadRequest));
        var noStart = await app.Api.Post("/api/scheduled-items/preview", new { schedule = new { pattern = "monthlyOnDay", dayOfMonth = 3 } });
        await TestApi.Problem(noStart, HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Start_date_and_anchor_outside_1900_to_2999_are_refused()
    {
        using var app = new FixedDateApp("2026-11-30");
        var early = new { kind = "pay", name = "Pay", amountCents = 100, startDate = "0001-01-01", schedule = Monthly(1) };
        Assert.Contains("startDate", await TestApi.Problem(await app.Api.Post("/api/scheduled-items", early), HttpStatusCode.BadRequest));
        var anchor = new { kind = "pay", name = "Pay", amountCents = 100, startDate = "2026-12-01", schedule = new { pattern = "everyNWeeks", anchor = "3000-01-02", everyN = 2 } };
        Assert.Contains("anchor", await TestApi.Problem(await app.Api.Post("/api/scheduled-items", anchor), HttpStatusCode.BadRequest));
    }

    [Fact]
    public async Task An_amount_above_what_the_app_can_hold_is_refused_with_the_words_a_needs_bound_uses_and_the_largest_is_kept()
    {
        using var app = new FixedDateApp("2026-11-30");
        var rates = await app.Category("Council rates");
        var tooMuch = Budgeting.Api.Import.ImportPlanner.MaxCents + 1;
        object Bill(long cents) => new { kind = "bill", name = "Rates", amountCents = cents, categoryId = rates, startDate = "2026-12-01", schedule = Monthly(1) };

        Assert.Equal("The amount is larger than the app can hold.",
            await TestApi.Problem(await app.Api.Post("/api/scheduled-items", Bill(tooMuch)), HttpStatusCode.BadRequest));
        Assert.Equal("The amount is larger than the app can hold.", await TestApi.Problem(await app.Api.Post("/api/scheduled-items",
            new { kind = "pay", name = "Pay", amountCents = tooMuch, startDate = "2026-12-01", schedule = Monthly(1) }), HttpStatusCode.BadRequest));

        var bill = await app.CreateScheduled(Bill(Budgeting.Api.Import.ImportPlanner.MaxCents));
        Assert.Equal("The amount is larger than the app can hold.",
            await TestApi.Problem(await app.Api.Patch($"/api/scheduled-items/{bill.Id()}", new { amountCents = tooMuch }), HttpStatusCode.BadRequest));
        Assert.Equal(Budgeting.Api.Import.ImportPlanner.MaxCents, Assert.Single((await app.Api.Get("/api/scheduled-items")).EnumerateArray()).Cents("amountCents"));
    }

    [Fact]
    public async Task Monthly_anchor_is_stored_as_the_first_of_its_month()
    {
        using var app = new FixedDateApp("2026-11-30");
        var rego = await app.Category("Rego");
        var bill = await app.CreateScheduled(new
        {
            kind = "bill", name = "Rego", amountCents = 78000, categoryId = rego, startDate = "2026-12-01",
            schedule = new { pattern = "monthlyOnDay", dayOfMonth = 3, everyN = 12, anchor = "2027-05-03" },
        });
        Assert.Equal("2027-05-01", bill.GetProperty("schedule").Str("anchor"));
        Assert.Equal("2027-05-03", bill.Str("nextDue"));
    }

    [Theory]
    [InlineData("""{"pattern":"everyNWeeks","anchor":"2026-12-04","everyN":0}""", "everyN must be from 1 to 104 weeks or 1 to 120 months.")]
    [InlineData("""{"pattern":"monthlyOnDay","dayOfMonth":32}""", "Day must be 1 to 31")]
    [InlineData("""{"pattern":"monthlyOnDay","dayOfMonth":15,"everyN":6}""", "anchor month")]
    [InlineData("""{"pattern":"twiceMonthly","dayOfMonth":15,"secondDayOfMonth":15}""", "must differ")]
    [InlineData("""{"pattern":"monthlyNthWeekday","weekday":"friday"}""", "nth")]
    public async Task Schedule_the_engine_refuses_is_a_400_with_its_reason(string schedule, string reason)
    {
        using var app = new FixedDateApp("2026-11-30");
        var json = $$"""{"kind":"pay","name":"Pay","amountCents":100,"startDate":"2026-12-01","schedule":{{schedule}}}""";

        var detail = await TestApi.Problem(await app.Api.Send(HttpMethod.Post, "/api/scheduled-items", json), HttpStatusCode.BadRequest);

        Assert.Contains("schedule is not valid", detail);
        Assert.Contains(reason, detail);
    }

    [Fact]
    public async Task A_category_has_one_need_counting_needed_amounts_and_bills_both_ways()
    {
        using var app = new FixedDateApp("2026-11-30");
        var weekly = await app.Category("Groceries");
        await app.SetNeed(weekly, "weekly", 20000);
        var billed = await app.Category("Power");
        await app.MonthlyBill("Power", billed, 30000, 5, "2026-12-05");

        var onNeed = new { kind = "bill", name = "Second", amountCents = 100, categoryId = weekly, startDate = "2026-12-01", schedule = Monthly(1) };
        await TestApi.Problem(await app.Api.Post("/api/scheduled-items", onNeed), HttpStatusCode.Conflict);
        var secondBill = new { kind = "bill", name = "Second", amountCents = 100, categoryId = billed, startDate = "2026-12-01", schedule = Monthly(1) };
        await TestApi.Problem(await app.Api.Post("/api/scheduled-items", secondBill), HttpStatusCode.Conflict);
        // The need window's write replaces a need by a date rather than refusing (CategoryNeedTests); "bill" is not one of its words.
        await TestApi.Problem(await app.Api.Put($"/api/categories/{weekly}/need", new { kind = "bill", amountCents = 100 }), HttpStatusCode.BadRequest);
        // A category with a bill cannot take line items or be deleted.
        var group = (await app.Api.Get("/api/categories")).EnumerateArray()
            .Single(g => g.GetProperty("categories").EnumerateArray().Any(c => c.Id() == billed)).Id();
        await TestApi.Problem(await app.Api.Post("/api/categories", new { groupId = group, parentId = billed, name = "Peak" }), HttpStatusCode.Conflict);
        await TestApi.Problem(await app.Api.Delete($"/api/categories/{billed}"), HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Bill_needs_a_normal_leaf_category_and_a_pay_takes_none()
    {
        using var app = new FixedDateApp("2026-11-30");
        var card = await app.Api.CreateAccount("Rewards card", group: "credit", asAt: "2026-11-01");
        var paymentCategory = (await app.Api.Account(card)).GetProperty("paymentCategoryId").GetGuid();
        var group = await app.Api.CreateGroup("Bills");
        var utilities = await app.Api.CreateCategory(group, "Utilities");
        await app.Api.CreateCategory(group, "Water", utilities);
        var plain = await app.Category("Plain");

        async Task Refused(object body) => await TestApi.Problem(await app.Api.Post("/api/scheduled-items", body), HttpStatusCode.BadRequest);
        await Refused(new { kind = "bill", name = "No category", amountCents = 100, startDate = "2026-12-01", schedule = Monthly(1) });
        // A category that cannot take a need is the need window's 409, whichever door is used (docs/SPEC.md 4.9).
        await TestApi.Problem(await app.Api.Post("/api/scheduled-items",
            new { kind = "bill", name = "Parent", amountCents = 100, categoryId = utilities, startDate = "2026-12-01", schedule = Monthly(1) }), HttpStatusCode.Conflict);
        await TestApi.Problem(await app.Api.Post("/api/scheduled-items",
            new { kind = "bill", name = "Payment", amountCents = 100, categoryId = paymentCategory, startDate = "2026-12-01", schedule = Monthly(1) }), HttpStatusCode.Conflict);
        await Refused(new { kind = "pay", name = "Pay", amountCents = 100, categoryId = plain, startDate = "2026-12-01", schedule = Monthly(1) });

        await Refused(new { kind = "pay", name = "Pay", amountCents = -100, startDate = "2026-12-01", schedule = Monthly(1) });
        await Refused(new { kind = "pay", name = "Pay", amountCents = 100, schedule = Monthly(1) });
        await Refused(new { kind = "pay", name = new string('n', 201), amountCents = 100, startDate = "2026-12-01", schedule = Monthly(1) });
    }

    [Fact]
    public async Task Patch_changes_fields_and_inactive_items_have_no_next_due()
    {
        using var app = new FixedDateApp("2026-11-30");
        var internet = await app.Category("Internet");
        var id = await app.MonthlyBill("Internet", internet, 8900, 18, "2026-12-01");

        var patched = await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{id}", new { amountCents = 9900, isActive = false }));

        Assert.Equal(9900, patched.Cents("amountCents"));
        Assert.False(patched.GetProperty("isActive").GetBoolean());
        Assert.Equal(JsonValueKind.Null, patched.GetProperty("nextDue").ValueKind);
        await TestApi.Problem(await app.Api.Patch($"/api/scheduled-items/{Guid.NewGuid()}", new { name = "x" }), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Deleting_an_item_with_transactions_in_its_category_changes_no_transaction_even_a_reconciled_one()
    {
        using var app = new FixedDateApp("2026-11-30");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100000, asAt: "2026-11-01");
        var gym = await app.Category("Gym");
        var id = await app.MonthlyBill("Gym", gym, 3000, 20, "2026-11-01");
        var paid = await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-20", amountCents = -3000, categoryId = gym, cleared = true });
        await app.Api.Ok(app.Api.Post($"/api/accounts/{cash}/reconcile", new { bankBalanceCents = 97000, addBalancingTransaction = false }));
        var before = (await app.Api.Get($"/api/accounts/{cash}/transactions")).GetRawText();
        var revision = 0;
        await app.WithDbAsync(async db => revision = (await db.Set<Transaction>().SingleAsync(t => t.Id == paid.Id())).Revision);

        Assert.Equal(HttpStatusCode.NoContent, (await app.Api.Delete($"/api/scheduled-items/{id}")).StatusCode);

        Assert.Equal(before, (await app.Api.Get($"/api/accounts/{cash}/transactions")).GetRawText());
        await app.WithDbAsync(async db => Assert.Equal(revision, (await db.Set<Transaction>().SingleAsync(t => t.Id == paid.Id())).Revision));
        Assert.Empty((await app.Api.Get("/api/scheduled-items")).EnumerateArray());
    }

    // ---- docs/SPEC.md 4.9 and 4.15: mode, no account, the everyN bound ----

    private static object Item(string kind, Guid? categoryId) => kind == "bill"
        ? new { kind, name = "Streaming", amountCents = 2800, categoryId, startDate = "2026-12-15", schedule = Monthly(15) }
        : (object)new { kind, name = "Pay, Alex", amountCents = 250000, startDate = "2026-12-03", schedule = Monthly(3) };

    [Fact]
    public async Task Mode_defaults_to_top_up_round_trips_and_is_null_on_a_pay()
    {
        using var app = new FixedDateApp("2026-11-30");
        var streaming = await app.Category("Streaming");
        var created = await app.CreateScheduled(new
        {
            kind = "bill", name = "Streaming", amountCents = 2800, categoryId = streaming, startDate = "2026-12-15", schedule = Monthly(15), mode = "setAside",
        });
        Assert.Equal("setAside", created.Str("mode"));
        Assert.Equal("setAside", (await app.Api.Get("/api/scheduled-items")).EnumerateArray().Single().Str("mode"));
        Assert.Equal("setAside", (await app.Month("2026-12")).CategoryIn(streaming).GetProperty("need").Str("mode"));

        var patched = await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{created.Id()}", new { mode = "topUp" }));
        Assert.Equal("topUp", patched.Str("mode"));

        var pay = await app.CreateScheduled(Item("pay", null));
        Assert.Equal(JsonValueKind.Null, pay.GetProperty("mode").ValueKind);
        await app.WithDbAsync(async db => Assert.Equal(Engine.Needs.NeedMode.TopUp, (await db.Set<ScheduledItem>().SingleAsync(s => s.Id == pay.Id())).Mode));
    }

    [Fact]
    public async Task A_mode_on_a_pay_and_an_empty_mode_on_a_need_by_a_date_are_refused_with_the_servers_words()
    {
        using var app = new FixedDateApp("2026-11-30");
        var streaming = await app.Category("Streaming");
        var bill = await app.CreateScheduled(Item("bill", streaming));
        var pay = await app.CreateScheduled(Item("pay", null));

        var onPay = await app.Api.Post("/api/scheduled-items", new { kind = "pay", name = "Pay, Sam", amountCents = 100, startDate = "2026-12-01", schedule = Monthly(1), mode = "setAside" });
        Assert.Equal("A pay has no mode.", await TestApi.Problem(onPay, HttpStatusCode.BadRequest));
        Assert.Equal("A pay has no mode.", await TestApi.Problem(await app.Api.Patch($"/api/scheduled-items/{pay.Id()}", new { mode = "topUp" }), HttpStatusCode.BadRequest));
        // A null mode on a pay changes nothing.
        Assert.Equal(JsonValueKind.Null, (await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{pay.Id()}", new { mode = (string?)null }))).GetProperty("mode").ValueKind);
        Assert.Equal("mode cannot be empty: topUp or setAside.",
            await TestApi.Problem(await app.Api.Patch($"/api/scheduled-items/{bill.Id()}", new { mode = (string?)null }), HttpStatusCode.BadRequest));
    }

    [Fact]
    public async Task Changing_kind_stores_top_up_for_a_pay_and_takes_the_patchs_mode_or_top_up_for_a_need_by_a_date()
    {
        using var app = new FixedDateApp("2026-11-30");
        var streaming = await app.Category("Streaming");
        var created = await app.CreateScheduled(new
        {
            kind = "bill", name = "Streaming", amountCents = 2800, categoryId = streaming, startDate = "2026-12-15", schedule = Monthly(15), mode = "setAside",
        });

        var asPay = await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{created.Id()}", new { kind = "pay", categoryId = (Guid?)null }));
        Assert.Equal(JsonValueKind.Null, asPay.GetProperty("mode").ValueKind);
        await app.WithDbAsync(async db => Assert.Equal(Engine.Needs.NeedMode.TopUp, (await db.Set<ScheduledItem>().SingleAsync(s => s.Id == created.Id())).Mode));

        var backToNeed = await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{created.Id()}", new { kind = "bill", categoryId = streaming }));
        Assert.Equal("topUp", backToNeed.Str("mode"));
        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{created.Id()}", new { kind = "pay", categoryId = (Guid?)null }));
        var withMode = await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{created.Id()}", new { kind = "bill", categoryId = streaming, mode = "setAside" }));
        Assert.Equal("setAside", withMode.Str("mode"));
        Assert.Equal("A pay has no mode.",
            await TestApi.Problem(await app.Api.Patch($"/api/scheduled-items/{created.Id()}", new { kind = "pay", categoryId = (Guid?)null, mode = "setAside" }), HttpStatusCode.BadRequest));
    }

    [Fact]
    public async Task An_account_sent_on_an_item_is_ignored()
    {
        using var app = new FixedDateApp("2026-11-30");
        var cash = await app.Api.CreateAccount("Everyday", asAt: "2026-11-01");
        var card = await app.Api.CreateAccount("Rewards card", group: "credit", asAt: "2026-11-01");
        var pay = await app.CreateScheduled(new { kind = "pay", name = "Pay, Alex", amountCents = 100, accountId = card, startDate = "2026-12-01", schedule = Monthly(1) });
        Assert.False(pay.TryGetProperty("accountId", out _));
        var patched = await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{pay.Id()}", new { accountId = cash, name = "Pay, Sam" }));
        Assert.Equal("Pay, Sam", patched.Str("name"));
        Assert.False(patched.TryGetProperty("accountId", out _));
    }

    [Theory]
    [InlineData("everyNWeeks", 105)]
    [InlineData("everyNWeeks", 0)]
    [InlineData("monthlyOnDay", 121)]
    [InlineData("monthlyLastDay", 121)]
    [InlineData("monthlyNthWeekday", 200)]
    public async Task EveryN_out_of_range_is_a_400_with_the_bounds_in_words(string pattern, int everyN)
    {
        using var app = new FixedDateApp("2026-11-30");
        var body = new
        {
            kind = "pay", name = "Pay", amountCents = 100, startDate = "2026-12-01",
            schedule = new { pattern, everyN, anchor = "2026-12-04", dayOfMonth = 4, nth = "first", weekday = "friday" },
        };
        Assert.Equal("The schedule is not valid: everyN must be from 1 to 104 weeks or 1 to 120 months.",
            await TestApi.Problem(await app.Api.Post("/api/scheduled-items", body), HttpStatusCode.BadRequest));
        Assert.Equal("The schedule is not valid: everyN must be from 1 to 104 weeks or 1 to 120 months.",
            await TestApi.Problem(await app.Api.Post("/api/scheduled-items/preview", new { startDate = "2026-12-01", body.schedule }), HttpStatusCode.BadRequest));
    }

    [Theory]
    [InlineData("everyNWeeks", 104)]
    [InlineData("monthlyOnDay", 120)]
    public async Task EveryN_at_the_bound_is_accepted(string pattern, int everyN)
    {
        using var app = new FixedDateApp("2026-11-30");
        var pay = await app.CreateScheduled(new
        {
            kind = "pay", name = "Pay", amountCents = 100, startDate = "2026-12-01",
            schedule = new { pattern, everyN, anchor = "2026-12-04", dayOfMonth = 4 },
        });
        Assert.Equal(everyN, pay.GetProperty("schedule").GetProperty("everyN").GetInt32());
    }

    [Theory]
    [InlineData(SchedulePatternKind.MonthlyOnDay)]
    [InlineData(SchedulePatternKind.EveryNWeeks)]
    public async Task A_stored_everyN_far_above_the_bound_still_reads_and_a_patch_that_leaves_the_schedule_alone_is_not_refused(SchedulePatternKind pattern)
    {
        using var app = new FixedDateApp("2026-11-30");
        var streaming = await app.Category("Streaming");
        var id = (await app.CreateScheduled(new
        {
            kind = "bill", name = "Streaming", amountCents = 2800, categoryId = streaming, startDate = "2026-12-04",
            schedule = pattern == SchedulePatternKind.EveryNWeeks
                ? (object)new { pattern = "everyNWeeks", anchor = "2026-12-04", everyN = 2 }
                : new { pattern = "monthlyOnDay", dayOfMonth = 4, everyN = 2, anchor = "2026-12-01" },
        })).Id();
        // An older row may hold a value the bound would now refuse.
        await app.WithDbAsync(async db =>
        {
            var row = await db.Set<ScheduledItem>().SingleAsync(s => s.Id == id);
            row.EveryN = 100_000;
            await db.SaveChangesAsync();
        });

        Assert.Equal(100_000, (await app.Api.Get("/api/scheduled-items")).EnumerateArray().Single().GetProperty("schedule").GetProperty("everyN").GetInt32());
        foreach (var month in new[] { "2026-11", "2026-12", "2027-01" })
        {
            Assert.Equal(HttpStatusCode.OK, (await app.Api.GetResponse($"/api/budget/{month}")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await app.Api.GetResponse($"/api/budget/{month}/runway")).StatusCode);
        }
        Assert.Equal(2800, (await app.Month("2026-12")).Figures(streaming).Cents("monthNeededCents"));

        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{id}", new { name = "Streaming plan" }));
        Assert.False((await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{id}", new { isActive = false }))).GetProperty("isActive").GetBoolean());
        var resent = pattern == SchedulePatternKind.EveryNWeeks
            ? (object)new { pattern = "everyNWeeks", anchor = "2026-12-04", everyN = 100_000 }
            : new { pattern = "monthlyOnDay", dayOfMonth = 4, everyN = 100_000, anchor = "2026-12-01" };
        await TestApi.Problem(await app.Api.Patch($"/api/scheduled-items/{id}", new { schedule = resent }), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Next_due_is_the_same_in_the_item_list_and_the_budget_even_for_a_stored_everyN_far_above_the_bound()
    {
        using var app = new FixedDateApp("2026-12-10");
        var rent = await app.Category("Rent");
        var id = (await app.CreateScheduled(new
        {
            kind = "bill", name = "Rent", amountCents = 150000, categoryId = rent, startDate = "2026-12-04",
            schedule = new { pattern = "everyNWeeks", anchor = "2026-12-04", everyN = 2 },
        })).Id();
        await app.WithDbAsync(async db =>
        {
            (await db.Set<ScheduledItem>().SingleAsync(s => s.Id == id)).EveryN = 100_000;
            await db.SaveChangesAsync();
        });

        var listed = (await app.Api.Get("/api/scheduled-items")).EnumerateArray().Single().GetProperty("nextDue");
        var budget = (await app.Month("2026-12")).CategoryIn(rent).GetProperty("bill").GetProperty("nextDue");
        Assert.Equal(JsonValueKind.String, listed.ValueKind);
        Assert.Equal(budget.GetString(), listed.GetString());
    }

    [Fact]
    public async Task Next_due_rolls_on_by_itself_once_the_clock_passes_the_date()
    {
        using (var before = new FixedDateApp("2026-12-15"))
        {
            var streaming = await before.Category("Streaming");
            var bill = await before.CreateScheduled(Item("bill", streaming));
            Assert.Equal("2026-12-15", bill.Str("nextDue"));
        }
        using var after = new FixedDateApp("2026-12-16");
        var category = await after.Category("Streaming");
        var item = await after.CreateScheduled(Item("bill", category));
        Assert.Equal("2027-01-15", item.Str("nextDue"));
        Assert.Equal("2027-01-15", (await after.Month("2026-12")).CategoryIn(category).GetProperty("bill").Str("nextDue"));
    }
}
