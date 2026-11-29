using System.Net;
using System.Text.Json;
using Budgeting.Api.Tests.Budget;

namespace Budgeting.Api.Tests.Scheduled;

/// <summary>Real transactions settling bill and pay occurrences, and the expected rows they replace.</summary>
public class MatchingTests
{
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
