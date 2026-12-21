using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Budgeting.Api.Accounts;
using Budgeting.Api.Tests.Budget;
using Microsoft.EntityFrameworkCore;
using Budgeting.Api.Tests.Budgets;
using static Budgeting.Api.Tests.LoanSimulator.LoanSimKit;

namespace Budgeting.Api.Tests.LoanSimulator;

/// <summary>
/// <c>GET /accounts/{id}/loan-simulator/start</c> (docs/SPEC.md 4.27, "Starting from a loan"): the Simple inputs from what the
/// budget holds about a loan, on a fixed today (12 December 2026), and <c>missing</c> for the boxes it could not fill.
/// </summary>
public class LoanSimulatorStartTests
{
    private const string Today = "2026-12-12";

    private static string Start(Guid loan) => $"/api/accounts/{loan}/loan-simulator/start";

    private static async Task<Guid> LoanAsync(TestApi api, string name = "Home loan", long openingCents = -40_000_000, string frequency = "monthly",
        string nextDue = "2026-12-21", Guid? offset = null) =>
        await api.CreateAccount(name, group: "loan", openingCents: openingCents, loan: new
        {
            rateBasisPoints = 550, repaymentCents = 320_000, frequency, nextDue, offsetAccountId = offset,
        });

    private static string[] Missing(JsonElement answer) => answer.GetProperty("missing").EnumerateArray().Select(m => m.GetString()!).ToArray();

    [Fact]
    public async Task A_loan_with_every_detail_fills_the_Simple_inputs_from_its_rows_rates_terms_and_offset()
    {
        using var app = new FixedDateApp(Today);
        var api = app.Api;
        var spending = await api.Spending();
        // The offset account began on 15 June: July to November are its whole months among the last twelve.
        var offset = await api.CreateAccount("Offset", openingCents: 1_000_000, asAt: "2026-06-15");
        await api.CreateTransaction(new { accountId = offset, date = "2026-07-10", amountCents = 50_000, isIncome = true });
        await api.CreateTransaction(new { accountId = offset, date = "2026-08-10", amountCents = 40_000, isIncome = true });
        await api.CreateTransaction(new { accountId = offset, date = "2026-11-20", amountCents = -9_997, categoryId = spending });
        await api.CreateTransaction(new { accountId = offset, date = "2026-12-05", amountCents = 20_000, isIncome = true });
        await api.CreateTransaction(new { accountId = offset, date = "2026-12-20", amountCents = 99_999, isIncome = true }); // after today
        var loan = await LoanAsync(api, offset: offset);
        await api.CreateTransaction(new { accountId = loan, date = "2026-12-01", amountCents = 100_000 });
        await api.CreateTransaction(new { accountId = loan, date = "2026-12-30", amountCents = -500_000 }); // after today
        await api.Ok(api.Post($"/api/accounts/{loan}/loan-rates", new { fromDate = "2026-11-15", rateBasisPoints = 540 }));
        await api.Ok(api.Post($"/api/accounts/{loan}/loan-rates", new { fromDate = "2027-02-01", rateBasisPoints = 535 }));
        await api.Ok(api.Post($"/api/accounts/{loan}/loan-rates", new { fromDate = "2027-08-01", rateBasisPoints = 520 }));

        var answer = await api.Get(Start(loan));

        var inputs = answer.GetProperty("inputs");
        Assert.Equal(39_900_000, inputs.Cents("balanceCents"));
        Assert.Equal(540, inputs.GetProperty("rateBasisPoints").GetInt32());
        Assert.Equal("monthly", inputs.Str("frequency"));
        Assert.Equal(Today, inputs.Str("startDate"));
        Assert.Equal("2026-12-21", inputs.Str("firstRepayment"));
        Assert.Equal(JsonValueKind.Null, inputs.GetProperty("termMonths").ValueKind);
        Assert.Equal(320_000, inputs.Cents("minimumCents"));
        Assert.Equal(1_100_003, inputs.Cents("offsetCents"));
        // (50,000 + 40,000 - 9,997) / 5 = 16,000.6, rounded half away from zero; the starting balance is left out.
        Assert.Equal(16_001, inputs.Cents("offsetMonthlyCents"));
        Assert.Equal(JsonValueKind.Null, inputs.GetProperty("repaymentCents").ValueKind);
        Assert.False(inputs.GetProperty("advanced").GetBoolean());
        Assert.Equal(0, inputs.GetProperty("lumpSums").GetArrayLength());
        var rates = inputs.GetProperty("rateChanges").EnumerateArray()
            .Select(r => (r.Str("date"), r.GetProperty("rateBasisPoints").GetInt32(), r.GetProperty("fromLoan").GetBoolean())).ToList();
        Assert.Equal([("2027-02-01", 535, true), ("2027-08-01", 520, true)], rates);
        Assert.Empty(Missing(answer));

        // What it answers runs as it stands.
        await api.Ok(Run(api, JsonNode.Parse(inputs.GetRawText())!));
    }

    [Fact]
    public async Task The_accounts_read_gives_each_loan_the_owing_today_the_start_fills_in_and_nothing_for_other_kinds()
    {
        // Owner, 21 December 2026: the picker shows "Owing today", the start's figure, not the side panel's balance.
        using var app = new FixedDateApp(Today);
        var api = app.Api;
        var loan = await LoanAsync(api);
        await api.CreateTransaction(new { accountId = loan, date = "2026-12-01", amountCents = 100_000 });
        await api.CreateTransaction(new { accountId = loan, date = Today, amountCents = 20_000 }); // today counts
        await api.CreateTransaction(new { accountId = loan, date = "2026-12-30", amountCents = 500_000 }); // after today
        var cash = await api.CreateAccount("Everyday", openingCents: 5_000);

        var account = await api.Account(loan);
        var start = await api.Get(Start(loan));

        Assert.Equal(-39_380_000, account.Cents("balanceCents"));
        Assert.Equal(39_880_000, account.Cents("owingTodayCents"));
        Assert.Equal(start.GetProperty("inputs").Cents("balanceCents"), account.Cents("owingTodayCents"));
        Assert.Equal(JsonValueKind.Null, (await api.Account(cash)).GetProperty("owingTodayCents").ValueKind);
    }

    [Fact]
    public async Task A_loan_with_no_terms_and_no_rate_says_what_is_missing()
    {
        using var app = new FixedDateApp(Today);
        var loan = await LoanAsync(app.Api);
        await app.WithDbAsync(async db =>
        {
            db.RemoveRange(await db.Set<LoanTerms>().Where(t => t.AccountId == loan).ToListAsync());
            db.RemoveRange(await db.Set<LoanRate>().Where(r => r.AccountId == loan).ToListAsync());
            await db.SaveChangesAsync();
        });

        var answer = await app.Api.Get(Start(loan));

        var inputs = answer.GetProperty("inputs");
        Assert.Equal(40_000_000, inputs.Cents("balanceCents"));
        Assert.Equal(JsonValueKind.Null, inputs.GetProperty("rateBasisPoints").ValueKind);
        Assert.Equal("monthly", inputs.Str("frequency"));
        Assert.Equal(JsonValueKind.Null, inputs.GetProperty("minimumCents").ValueKind);
        Assert.Equal(JsonValueKind.Null, inputs.GetProperty("firstRepayment").ValueKind);
        Assert.Equal(JsonValueKind.Null, inputs.GetProperty("offsetCents").ValueKind);
        Assert.Equal(JsonValueKind.Null, inputs.GetProperty("offsetMonthlyCents").ValueKind);
        Assert.Equal(0, inputs.GetProperty("rateChanges").GetArrayLength());
        Assert.Equal(["rate", "repayment", "offset"], Missing(answer));
    }

    [Fact]
    public async Task A_loan_whose_first_rate_starts_after_today_has_no_rate_yet_and_lists_it_as_a_change()
    {
        using var app = new FixedDateApp(Today);
        var loan = await LoanAsync(app.Api);
        await app.WithDbAsync(async db =>
        {
            (await db.Set<LoanRate>().SingleAsync(r => r.AccountId == loan)).FromDate = new DateOnly(2027, 1, 15);
            await db.SaveChangesAsync();
        });

        var answer = await app.Api.Get(Start(loan));

        var inputs = answer.GetProperty("inputs");
        Assert.Equal(JsonValueKind.Null, inputs.GetProperty("rateBasisPoints").ValueKind);
        var change = Assert.Single(inputs.GetProperty("rateChanges").EnumerateArray());
        Assert.Equal(("2027-01-15", 550, true), (change.Str("date"), change.GetProperty("rateBasisPoints").GetInt32(), change.GetProperty("fromLoan").GetBoolean()));
        Assert.Equal(["rate", "offset"], Missing(answer));
    }

    [Fact]
    public async Task A_zero_repayment_is_no_minimum_and_a_young_offset_account_has_no_monthly_change()
    {
        using var app = new FixedDateApp(Today);
        var offset = await app.Api.CreateAccount("Offset", openingCents: 500_000, asAt: "2026-12-01");
        await app.Api.CreateTransaction(new { accountId = offset, date = "2026-12-03", amountCents = 7_000, isIncome = true });
        var loan = await LoanAsync(app.Api, frequency: "weekly", nextDue: "2026-12-16", offset: offset);
        await app.WithDbAsync(async db =>
        {
            (await db.Set<LoanTerms>().SingleAsync(t => t.AccountId == loan)).RepaymentCents = 0;
            await db.SaveChangesAsync();
        });

        var answer = await app.Api.Get(Start(loan));

        var inputs = answer.GetProperty("inputs");
        Assert.Equal("monthly", inputs.Str("frequency"));
        Assert.Equal(JsonValueKind.Null, inputs.GetProperty("minimumCents").ValueKind);
        Assert.Equal(507_000, inputs.Cents("offsetCents"));
        Assert.Equal(0, inputs.Cents("offsetMonthlyCents"));
        Assert.Equal(["repayment"], Missing(answer));
    }

    [Fact]
    public async Task The_average_monthly_change_rounds_half_away_from_zero_and_an_overdrawn_offset_is_zero()
    {
        using var app = new FixedDateApp(Today);
        var spending = await app.Api.Spending();
        // Opened on 1 October: October and November are whole months; -5 over two months is -2.5, rounded to -3.
        var offset = await app.Api.CreateAccount("Offset", openingCents: 2, asAt: "2026-10-01");
        await app.Api.CreateTransaction(new { accountId = offset, date = "2026-10-09", amountCents = -3, categoryId = spending });
        await app.Api.CreateTransaction(new { accountId = offset, date = "2026-11-09", amountCents = -2, categoryId = spending });
        var loan = await LoanAsync(app.Api, offset: offset);

        var inputs = (await app.Api.Get(Start(loan))).GetProperty("inputs");

        Assert.Equal(0, inputs.Cents("offsetCents"));
        Assert.Equal(-3, inputs.Cents("offsetMonthlyCents"));
    }

    [Fact]
    public async Task A_closed_offset_account_is_no_offset_and_a_closed_loan_still_starts()
    {
        using var app = new FixedDateApp(Today);
        var offset = await app.Api.CreateAccount("Offset", openingCents: 300_000, asAt: "2026-01-01");
        var loan = await LoanAsync(app.Api, offset: offset);
        await app.WithDbAsync(async db =>
        {
            (await db.Set<Account>().SingleAsync(a => a.Id == offset)).IsClosed = true;
            (await db.Set<Account>().SingleAsync(a => a.Id == loan)).IsClosed = true;
            await db.SaveChangesAsync();
        });

        var answer = await app.Api.Get(Start(loan));

        Assert.Equal(JsonValueKind.Null, answer.GetProperty("inputs").GetProperty("offsetCents").ValueKind);
        Assert.Equal(["offset"], Missing(answer));
    }

    [Fact]
    public async Task A_next_repayment_more_than_one_period_away_leaves_the_first_repayment_empty()
    {
        using var app = new FixedDateApp(Today);
        var loan = await LoanAsync(app.Api, frequency: "weekly", nextDue: "2026-12-20");

        var inputs = (await app.Api.Get(Start(loan))).GetProperty("inputs");

        Assert.Equal("weekly", inputs.Str("frequency"));
        Assert.Equal(JsonValueKind.Null, inputs.GetProperty("firstRepayment").ValueKind);
    }

    [Fact]
    public async Task A_next_repayment_due_today_leaves_the_first_repayment_empty_and_the_answer_runs()
    {
        // The loan's need by a date falls due today: its next date on or after today is today, not after it.
        using var app = new FixedDateApp(Today);
        var loan = await LoanAsync(app.Api, nextDue: Today);

        var inputs = (await app.Api.Get(Start(loan))).GetProperty("inputs");

        Assert.Equal(JsonValueKind.Null, inputs.GetProperty("firstRepayment").ValueKind);
        await app.Api.Ok(Run(app.Api, JsonNode.Parse(inputs.GetRawText())!));
    }

    [Fact]
    public async Task A_next_repayment_in_the_past_on_the_terms_leaves_the_first_repayment_empty_and_the_answer_runs()
    {
        // With no need by a date shown the terms hold the date (docs/SPEC.md 4.8), and nothing rolls it forward.
        using var app = new FixedDateApp(Today);
        var loan = await LoanAsync(app.Api);
        await app.WithDbAsync(async db =>
        {
            var category = (await db.Set<Account>().SingleAsync(a => a.Id == loan)).PaymentCategoryId;
            db.RemoveRange(await db.Set<Budgeting.Api.Scheduled.ScheduledItem>().Where(s => s.CategoryId == category).ToListAsync());
            (await db.Set<LoanTerms>().SingleAsync(t => t.AccountId == loan)).OwnNextDue = new DateOnly(2026, 12, 2);
            await db.SaveChangesAsync();
        });
        Assert.Equal("2026-12-02", (await app.Api.Account(loan)).GetProperty("loan").Str("nextDue"));

        var inputs = (await app.Api.Get(Start(loan))).GetProperty("inputs");

        Assert.Equal(JsonValueKind.Null, inputs.GetProperty("firstRepayment").ValueKind);
        await app.Api.Ok(Run(app.Api, JsonNode.Parse(inputs.GetRawText())!));
    }

    [Fact]
    public async Task More_than_fifty_future_rates_give_the_fifty_earliest_and_the_answer_runs()
    {
        using var app = new FixedDateApp(Today);
        var loan = await LoanAsync(app.Api);
        await app.WithDbAsync(async db =>
        {
            for (var i = 1; i <= 55; i++)
                db.Add(new LoanRate { AccountId = loan, FromDate = new DateOnly(2027, 1, 1).AddMonths(i), RateBasisPoints = 500 + i });
            await db.SaveChangesAsync();
        });

        var inputs = (await app.Api.Get(Start(loan))).GetProperty("inputs");

        var dates = inputs.GetProperty("rateChanges").EnumerateArray().Select(r => r.Str("date")).ToList();
        Assert.Equal(50, dates.Count);
        Assert.Equal(("2027-02-01", "2031-03-01"), (dates[0], dates[^1]));
        await app.Api.Ok(Run(app.Api, JsonNode.Parse(inputs.GetRawText())!));
    }

    [Fact]
    public async Task A_loan_with_nothing_owing_by_today_is_refused_and_another_kind_of_account_too()
    {
        using var app = new FixedDateApp(Today);
        var paid = await LoanAsync(app.Api, openingCents: 0);
        await app.Api.CreateTransaction(new { accountId = paid, date = "2026-12-20", amountCents = -100_000 }); // after today
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 1_000);

        Assert.Equal("This loan has nothing owing.", await Refusal(await app.Api.GetResponse(Start(paid)), HttpStatusCode.BadRequest, null));
        Assert.Equal("Only a loan can be simulated.", await Refusal(await app.Api.GetResponse(Start(cash)), HttpStatusCode.BadRequest, null));
    }

    [Fact]
    public async Task Another_budgets_loan_answers_exactly_as_one_that_does_not_exist()
    {
        using var app = new FixedDateApp(Today);
        var other = app.Api.ForBudget(await BudgetKit.CreateBudgetAsync(app.Api.Client, "Elsewhere"));
        var theirs = await LoanAsync(other);

        var foreign = await app.Api.GetResponse(Start(theirs));
        var unknown = await app.Api.GetResponse(Start(Guid.NewGuid()));

        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal(await BudgetKit.RefusalAsync(unknown), await BudgetKit.RefusalAsync(foreign));
    }
}
