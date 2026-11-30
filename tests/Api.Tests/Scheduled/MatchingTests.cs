using System.Net;
using System.Text.Json;
using Budgeting.Api.Tests.Budget;

namespace Budgeting.Api.Tests.Scheduled;

/// <summary>Real transactions settling bill and pay occurrences, and the expected rows they replace.</summary>
public class MatchingTests
{
    [Fact]
    public async Task Moving_a_payments_date_out_of_its_occurrences_window_moves_the_link()
    {
        using var app = new FixedDateApp("2026-11-20");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100000, asAt: "2026-10-01");
        var phone = await app.Category("Phone");
        await app.MonthlyBill("Phone plan", phone, 8000, 14, "2026-10-14", cash);
        await app.Allocate("2026-10", phone, 8000);
        var paid = await app.Api.CreateTransaction(new { accountId = cash, date = "2026-10-14", amountCents = -8000, categoryId = phone });
        Assert.Equal("2026-10-14", paid.Str("scheduledDate"));

        var moved = await app.Api.Ok(app.Api.Patch($"/api/transactions/{paid.Id()}", new { date = "2026-11-14" }));

        Assert.Equal("2026-11-14", moved.Str("scheduledDate"));
        // November's figure is fixed at the start of November (SPEC 2.2): no transaction dated before then settles
        // anything now, so 14 October and 14 November are both owed, less the 80.00 carried from October.
        var november = (await app.Month("2026-11")).Figures(phone);
        Assert.Equal(8000, november.Cents("neededCents"));
        Assert.Equal(8000, november.Cents("underfundedCents"));
        // 14 October, the first occurrence, is unpaid, so nothing is paid up to (SPEC 4.15), though 14 November is paid.
        Assert.Equal(JsonValueKind.Null, (await app.Month("2026-11")).CategoryIn(phone).GetProperty("bill").GetProperty("paidThrough").ValueKind);
    }

    [Fact]
    public async Task An_edit_that_keeps_the_date_keeps_a_link_chosen_outside_the_window()
    {
        using var app = new FixedDateApp("2026-11-20");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100000, asAt: "2026-10-01");
        var phone = await app.Category("Phone");
        var bill = await app.MonthlyBill("Phone plan", phone, 8000, 14, "2026-08-14", cash);
        var paid = await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-10", amountCents = -8000, categoryId = phone });
        await app.Api.Ok(app.Api.Patch($"/api/transactions/{paid.Id()}", new { scheduledItemId = bill, scheduledDate = "2026-08-14" }));

        var edited = await app.Api.Ok(app.Api.Patch($"/api/transactions/{paid.Id()}", new { amountCents = -8100 }));

        Assert.Equal("2026-08-14", edited.Str("scheduledDate"));
    }

    [Fact]
    public async Task An_explicit_link_must_fit_the_item_and_take_a_free_occurrence()
    {
        using var app = new FixedDateApp("2026-11-30");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100000, asAt: "2026-11-01");
        var water = await app.Category("Water");
        var other = await app.Category("Other");
        var bill = await app.MonthlyBill("Water", water, 5000, 10, "2026-11-10", cash);
        var settled = await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-10", amountCents = -5000, categoryId = water });
        Assert.Equal("2026-11-10", settled.Str("scheduledDate"));
        var elsewhere = await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-12", amountCents = -5000, categoryId = other });
        var refund = await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-12", amountCents = 5000, categoryId = water });
        var second = await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-25", amountCents = -5000, categoryId = water });

        await TestApi.Problem(await app.Api.Patch($"/api/transactions/{elsewhere.Id()}", new { scheduledItemId = bill, scheduledDate = "2026-12-10" }), HttpStatusCode.BadRequest);
        await TestApi.Problem(await app.Api.Patch($"/api/transactions/{refund.Id()}", new { scheduledItemId = bill, scheduledDate = "2026-12-10" }), HttpStatusCode.BadRequest);
        await TestApi.Problem(await app.Api.Patch($"/api/transactions/{second.Id()}", new { scheduledItemId = bill, scheduledDate = "2026-11-10" }), HttpStatusCode.Conflict);
        var linked = await app.Api.Ok(app.Api.Patch($"/api/transactions/{second.Id()}", new { scheduledItemId = bill, scheduledDate = "2026-12-10" }));
        Assert.Equal("2026-12-10", linked.Str("scheduledDate"));
    }

    [Fact]
    public async Task Changing_a_bill_moves_or_unlinks_its_payments_by_the_re_fit()
    {
        using var app = new FixedDateApp("2026-11-30");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100000, asAt: "2026-10-01");
        var gym = await app.Category("Gym");
        var fitness = await app.Category("Fitness");
        var bill = await app.MonthlyBill("Gym", gym, 3000, 20, "2026-10-20", cash);
        var october = await app.Api.CreateTransaction(new { accountId = cash, date = "2026-10-20", amountCents = -3000, categoryId = gym });
        var november = await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-20", amountCents = -3000, categoryId = gym });
        Assert.Equal("2026-11-20", november.Str("scheduledDate"));

        // Moving the start past October keeps the October link as history: nothing before the start is owed, so it
        // counts for nothing, and a reconciled payment never blocks the change. November still fits.
        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{bill}", new { startDate = "2026-11-01" }));
        Assert.Equal("2026-10-20", (await app.Api.Transaction(cash, october.Id())).Str("scheduledDate"));
        Assert.Equal("2026-11-20", (await app.Api.Transaction(cash, november.Id())).Str("scheduledDate"));

        // Moving the day leaves the November link on no occurrence, so the re-fit moves it to the nearest one (SPEC
        // 4.15 R5). The October link is not a pattern date any more, takes nothing, and goes back to history.
        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{bill}", new { schedule = new { pattern = "monthlyOnDay", dayOfMonth = 25 } }));
        Assert.Equal("2026-11-25", (await app.Api.Transaction(cash, november.Id())).Str("scheduledDate"));
        Assert.Equal("2026-10-20", (await app.Api.Transaction(cash, october.Id())).Str("scheduledDate"));

        // Moving the bill to another category leaves the November payment in the wrong category.
        await app.Api.Ok(app.Api.Patch($"/api/scheduled-items/{bill}", new { categoryId = fitness }));
        Assert.Equal(JsonValueKind.Null, (await app.Api.Transaction(cash, november.Id())).GetProperty("scheduledItemId").ValueKind);
    }

    [Fact]
    public async Task Transaction_and_valuation_dates_outside_1900_to_2999_are_refused()
    {
        using var app = new FixedDateApp("2026-11-30");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 1000, asAt: "2026-11-01");
        var house = await app.Api.CreateAccount("House", group: "tracking", trackingKind: "property", openingCents: 100, asAt: "2026-11-01");

        var created = await app.Api.Post("/api/transactions", new { accountId = cash, date = "0001-01-01", amountCents = -100 });
        Assert.Contains("date", await TestApi.Problem(created, HttpStatusCode.BadRequest));
        var row = await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-02", amountCents = -100, categoryId = await app.Api.Spending() });
        await TestApi.Problem(await app.Api.Patch($"/api/transactions/{row.Id()}", new { date = "3000-01-01" }), HttpStatusCode.BadRequest);
        var ingest = await app.Api.Post($"/api/ingest/accounts/{cash}/transactions",
            new { source = "testbank", transactions = new[] { new { importId = "d:1", date = "1899-12-31", amountCents = -100, payeeName = "Old Shop" } } });
        Assert.Contains("date", await TestApi.Problem(ingest, HttpStatusCode.BadRequest));
        await TestApi.Problem(await app.Api.Post($"/api/accounts/{house}/valuations", new { date = "0001-01-01", amountCents = 1 }), HttpStatusCode.BadRequest);

        Assert.Equal("2026-11-02", (await app.Api.Transaction(cash, row.Id())).Str("date"));
    }

    [Fact]
    public async Task Changing_a_bill_cannot_unlink_a_reconciled_transaction()
    {
        using var app = new FixedDateApp("2026-11-30");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100000, asAt: "2026-10-01");
        var gym = await app.Category("Gym");
        var bill = await app.MonthlyBill("Gym", gym, 3000, 20, "2026-10-20", cash);
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-10-20", amountCents = -3000, categoryId = gym, cleared = true });
        await app.Api.Ok(app.Api.Post($"/api/accounts/{cash}/reconcile", new { bankBalanceCents = 97000, addBalancingTransaction = false }));

        var response = await app.Api.Patch($"/api/scheduled-items/{bill}", new { schedule = new { pattern = "monthlyOnDay", dayOfMonth = 21 } });

        await TestApi.Problem(response, HttpStatusCode.Conflict);
        var item = (await app.Api.Get("/api/scheduled-items")).EnumerateArray().Single();
        Assert.Equal(20, item.GetProperty("schedule").GetProperty("dayOfMonth").GetInt32());
    }

    [Fact]
    public async Task Expected_rows_disappear_once_a_real_transaction_settles_them_and_return_when_unlinked()
    {
        using var app = new FixedDateApp("2026-11-30");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100000, asAt: "2026-11-01");
        var water = await app.Category("Water");
        var bill = await app.MonthlyBill("Water", water, 5000, 10, "2026-12-10", cash);

        var expected = Assert.Single((await app.Expected(cash)).EnumerateArray());
        Assert.Equal("2026-12-10", expected.Str("date"));
        Assert.Equal(-5000, expected.Cents("amountCents"));
        Assert.Equal(water, expected.GetProperty("categoryId").GetGuid());
        Assert.Equal("bill", expected.Str("kind"));
        Assert.Equal(bill, expected.GetProperty("scheduledItemId").GetGuid());

        var paid = await app.Api.CreateTransaction(new { accountId = cash, date = "2026-12-09", amountCents = -5200, payeeName = "Water Board", categoryId = water });
        Assert.Equal("2026-12-10", paid.Str("scheduledDate"));
        Assert.Equal(-5000, paid.Cents("expectedAmountCents"));
        Assert.Empty((await app.Expected(cash)).EnumerateArray());

        await app.Api.Ok(app.Api.Send(HttpMethod.Patch, $"/api/transactions/{paid.Id()}", """{"scheduledItemId":null}"""));
        Assert.Single((await app.Expected(cash)).EnumerateArray());

        var relinked = await app.Api.Ok(app.Api.Patch($"/api/transactions/{paid.Id()}", new { scheduledItemId = bill, scheduledDate = "2026-12-10" }));
        Assert.Equal("2026-12-10", relinked.Str("scheduledDate"));
        Assert.Empty((await app.Expected(cash)).EnumerateArray());

        var wrongDate = await app.Api.Patch($"/api/transactions/{paid.Id()}", new { scheduledItemId = bill, scheduledDate = "2026-12-11" });
        await TestApi.Problem(wrongDate, HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Each_payment_settles_the_earliest_unsettled_occurrence_and_moving_category_away_unlinks()
    {
        using var app = new FixedDateApp("2026-11-30");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100000, asAt: "2026-10-01");
        var streaming = await app.Category("Streaming");
        var other = await app.Category("Other");
        await app.MonthlyBill("Streaming", streaming, 2299, 14, "2026-10-14", cash);

        var first = await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-08", amountCents = -2299, categoryId = streaming });
        var second = await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-12", amountCents = -2299, categoryId = streaming });

        Assert.Equal("2026-10-14", first.Str("scheduledDate"));
        Assert.Equal("2026-11-14", second.Str("scheduledDate"));

        var moved = await app.Api.Ok(app.Api.Patch($"/api/transactions/{second.Id()}", new { categoryId = other }));
        Assert.Equal(JsonValueKind.Null, moved.GetProperty("scheduledItemId").ValueKind);

        // A payment too long after any unsettled occurrence settles nothing.
        var stray = await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-01", amountCents = -2299, categoryId = streaming });
        Assert.Equal(JsonValueKind.Null, stray.GetProperty("scheduledDate").ValueKind);
    }

    [Fact]
    public async Task Imported_pay_matching_the_pay_name_settles_the_pay_and_ingested_bill_payments_settle_bills()
    {
        using var app = new FixedDateApp("2026-11-30");
        var cash = await app.Api.CreateAccount("Everyday", asAt: "2026-11-01");
        await app.CreateScheduled(new
        {
            kind = "pay", name = "Acme Payroll", amountCents = 520000, accountId = cash, startDate = "2026-12-01",
            schedule = new { pattern = "monthlyNthWeekday", nth = "last", weekday = "friday", offsetDays = 5 },
        });
        var power = await app.Category("Power");
        await app.MonthlyBill("Power", power, 12000, 20, "2026-12-20", cash);
        // Teach the payee its category, as a previous import would have.
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-03", amountCents = -100, payeeName = "Power Co", categoryId = power });

        var result = await app.Api.Ingest(cash,
            new { importId = "m:1", date = "2026-12-02", amountCents = 520000, payeeName = "ACME  payroll pty" },
            new { importId = "m:2", date = "2026-12-21", amountCents = -12000, payeeName = "Power Co" });

        var pay = await app.Api.Transaction(cash, result.GetProperty("results")[0].GetProperty("transactionId").GetGuid());
        Assert.Equal("2026-12-02", pay.Str("scheduledDate"));
        var powerRow = await app.Api.Transaction(cash, result.GetProperty("results")[1].GetProperty("transactionId").GetGuid());
        Assert.Equal("2026-12-20", powerRow.Str("scheduledDate"));
        var expected = (await app.Expected(cash)).EnumerateArray().Select(e => e.Str("date")).ToList();
        Assert.Equal(["2026-12-30"], expected);
    }
}
