using System.Net;
using System.Text.Json;
using Budgeting.Api.Tests.Budget;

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
        Assert.Equal(JsonValueKind.Null, need.GetProperty("mode").ValueKind);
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
    [InlineData("""{"pattern":"everyNWeeks","anchor":"2026-12-04","everyN":0}""", "at least 1")]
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
        await TestApi.Problem(await app.Api.Put($"/api/categories/{billed}/need", new { kind = "monthly", amountCents = 100 }), HttpStatusCode.Conflict);
        await TestApi.Problem(await app.Api.Put($"/api/categories/{weekly}/need", new { kind = "bill", amountCents = 100 }), HttpStatusCode.BadRequest);
        // A category with a bill cannot take line items or be deleted.
        var group = (await app.Api.Get("/api/categories")).EnumerateArray()
            .Single(g => g.GetProperty("categories").EnumerateArray().Any(c => c.Id() == billed)).Id();
        await TestApi.Problem(await app.Api.Post("/api/categories", new { groupId = group, parentId = billed, name = "Peak" }), HttpStatusCode.Conflict);
        await TestApi.Problem(await app.Api.Client.DeleteAsync($"/api/categories/{billed}"), HttpStatusCode.Conflict);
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
        await Refused(new { kind = "bill", name = "Parent", amountCents = 100, categoryId = utilities, startDate = "2026-12-01", schedule = Monthly(1) });
        await Refused(new { kind = "bill", name = "Payment", amountCents = 100, categoryId = paymentCategory, startDate = "2026-12-01", schedule = Monthly(1) });
        await Refused(new { kind = "pay", name = "Pay", amountCents = 100, categoryId = plain, startDate = "2026-12-01", schedule = Monthly(1) });
        await Refused(new { kind = "pay", name = "Pay", amountCents = 100, accountId = card, startDate = "2026-12-01", schedule = Monthly(1) });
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
    public async Task Deleting_an_item_unlinks_the_transactions_that_settled_it()
    {
        using var app = new FixedDateApp("2026-11-30");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100000, asAt: "2026-11-01");
        var gym = await app.Category("Gym");
        var id = await app.MonthlyBill("Gym", gym, 3000, 20, "2026-11-01", cash);
        var paid = await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-20", amountCents = -3000, categoryId = gym });
        Assert.Equal(id, paid.GetProperty("scheduledItemId").GetGuid());

        Assert.Equal(HttpStatusCode.NoContent, (await app.Api.Client.DeleteAsync($"/api/scheduled-items/{id}")).StatusCode);

        var row = await app.Api.Transaction(cash, paid.Id());
        Assert.Equal(JsonValueKind.Null, row.GetProperty("scheduledItemId").ValueKind);
        Assert.Equal(JsonValueKind.Null, row.GetProperty("expectedAmountCents").ValueKind);
        Assert.Empty((await app.Api.Get("/api/scheduled-items")).EnumerateArray());
    }
}
