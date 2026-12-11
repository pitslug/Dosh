using System.Net;
using System.Text.Json;
using Budgeting.Api.Tests.Budget;
using Budgeting.Api.Tests.Budgets;

namespace Budgeting.Api.Tests.Accounts;

/// <summary>A loan's rates over time (docs/SPEC.md 4.25): listing, adding, replacing and removing one, and today's rate after each.</summary>
public class LoanRatesTests
{
    private const string Today = "2026-12-10";

    /// <summary>A loan made with 6.00% from 2026-11-01.</summary>
    private static Task<Guid> LoanAsync(TestApi api) => api.CreateAccount("Invented loan", "loan", -1000000,
        loan: new { rateBasisPoints = 600, repaymentCents = 80000, frequency = "monthly", nextDue = "2026-12-21" });

    private static string Path(Guid account) => $"/api/accounts/{account}/loan-rates";

    private static (string From, int Rate)[] Read(JsonElement list) =>
        list.EnumerateArray().Select(r => (r.Str("fromDate")!, r.GetProperty("rateBasisPoints").GetInt32())).ToArray();

    private static async Task<(string, int)[]> Set(TestApi api, Guid loan, string from, int rate) =>
        Read(await api.Ok(api.Post(Path(loan), new { fromDate = from, rateBasisPoints = rate })));

    private static async Task<int?> TodaysRate(TestApi api, Guid loan) =>
        (await api.Account(loan)).GetProperty("loan").GetProperty("rateBasisPoints").GetInt32();

    private static async Task Refused(Task<HttpResponseMessage> sending, HttpStatusCode status, string detail)
    {
        var response = await sending;
        Assert.Equal((status, detail), (response.StatusCode, JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Str("detail")));
    }

    [Fact]
    public async Task Rates_are_listed_oldest_first_and_todays_is_the_latest_started()
    {
        using var app = new FixedDateApp(Today);
        var loan = await LoanAsync(app.Api);
        Assert.Equal([("2026-11-01", 600)], Read(await app.Api.Get(Path(loan))));

        Assert.Equal([("2025-03-01", 625), ("2026-11-01", 600)], await Set(app.Api, loan, "2025-03-01", 625));
        Assert.Equal(600, await TodaysRate(app.Api, loan));

        await Set(app.Api, loan, "2027-01-01", 525); // to come
        Assert.Equal(600, await TodaysRate(app.Api, loan));

        await Set(app.Api, loan, Today, 550);
        Assert.Equal(550, await TodaysRate(app.Api, loan));
        Assert.Equal([("2025-03-01", 625), ("2026-11-01", 600), (Today, 550), ("2027-01-01", 525)], Read(await app.Api.Get(Path(loan))));
    }

    [Fact]
    public async Task A_rate_starting_on_a_day_that_has_one_replaces_it()
    {
        using var app = new FixedDateApp(Today);
        var loan = await LoanAsync(app.Api);

        Assert.Equal([("2026-11-01", 575)], await Set(app.Api, loan, "2026-11-01", 575));
        Assert.Equal(575, await TodaysRate(app.Api, loan));
        // Even back to what the day before it had, which the PATCH's rate change would leave out.
        await Set(app.Api, loan, "2026-12-01", 575);
        Assert.Equal([("2026-11-01", 575), ("2026-12-01", 575)], Read(await app.Api.Get(Path(loan))));
    }

    [Fact]
    public async Task Removing_a_rate_gives_back_the_one_before_it_and_the_last_one_stays()
    {
        using var app = new FixedDateApp(Today);
        var loan = await LoanAsync(app.Api);
        await Set(app.Api, loan, "2026-12-01", 550);
        var ids = (await app.Api.Get(Path(loan))).EnumerateArray().Select(r => r.Id()).ToArray();

        Assert.Equal([("2026-11-01", 600)], Read(await app.Api.Ok(app.Api.Delete($"{Path(loan)}/{ids[1]}"))));
        Assert.Equal(600, await TodaysRate(app.Api, loan));
        await Refused(app.Api.Delete($"{Path(loan)}/{ids[0]}"), HttpStatusCode.Conflict, "A loan keeps at least one rate.");
        await Refused(app.Api.Delete($"{Path(loan)}/{ids[1]}"), HttpStatusCode.NotFound, "There is no such rate on this loan.");
        Assert.Equal([("2026-11-01", 600)], Read(await app.Api.Get(Path(loan))));
    }

    [Fact]
    public async Task Another_loans_rate_cannot_be_removed_through_this_one()
    {
        using var app = new FixedDateApp(Today);
        var loan = await LoanAsync(app.Api);
        await Set(app.Api, loan, "2026-12-01", 550);
        var other = await app.Api.CreateAccount("Other loan", "loan", -1000,
            loan: new { rateBasisPoints = 700, repaymentCents = 5000, frequency = "weekly", nextDue = "2026-12-21" });
        await Set(app.Api, other, "2026-12-01", 650);
        var id = (await app.Api.Get(Path(other))).EnumerateArray().First().Id();

        await Refused(app.Api.Delete($"{Path(loan)}/{id}"), HttpStatusCode.NotFound, "There is no such rate on this loan.");
        Assert.Equal(2, (await app.Api.Get(Path(other))).GetArrayLength());
    }

    [Fact]
    public async Task Only_a_loan_has_rates_and_each_is_between_0_and_100_per_cent_on_a_date_the_app_takes()
    {
        using var app = new FixedDateApp(Today);
        var loan = await LoanAsync(app.Api);
        var cash = await app.Api.CreateAccount("Invented cash");
        const string notLoan = "Only a loan account has rates.", bounds = "A loan rate must be between 0% and 100%.";

        await Refused(app.Api.GetResponse(Path(cash)), HttpStatusCode.BadRequest, notLoan);
        await Refused(app.Api.Post(Path(cash), new { fromDate = Today, rateBasisPoints = 500 }), HttpStatusCode.BadRequest, notLoan);
        await Refused(app.Api.Delete($"{Path(cash)}/{Guid.NewGuid()}"), HttpStatusCode.BadRequest, notLoan);
        await Refused(app.Api.Post(Path(loan), new { fromDate = Today, rateBasisPoints = -1 }), HttpStatusCode.BadRequest, bounds);
        await Refused(app.Api.Post(Path(loan), new { fromDate = Today, rateBasisPoints = 10001 }), HttpStatusCode.BadRequest, bounds);
        await Refused(app.Api.Post(Path(loan), new { fromDate = Today }), HttpStatusCode.BadRequest, "rateBasisPoints is required.");
        await Refused(app.Api.Post(Path(loan), new { rateBasisPoints = 1 }), HttpStatusCode.BadRequest, "fromDate is required.");
        await Refused(app.Api.Post(Path(loan), new { fromDate = "1899-12-31", rateBasisPoints = 1 }), HttpStatusCode.BadRequest,
            "fromDate must be between 1900-01-01 and 2999-12-31.");
        Assert.Equal([("2026-11-01", 600)], Read(await app.Api.Get(Path(loan))));

        await Set(app.Api, loan, "2026-12-01", 0);
        await Set(app.Api, loan, "2026-12-02", 10000);
        Assert.Equal(10000, await TodaysRate(app.Api, loan));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(10001)]
    public async Task The_account_paths_hold_a_rate_to_the_same_bound(int rate)
    {
        using var app = new FixedDateApp(Today);
        var loan = await LoanAsync(app.Api);
        object Terms(int basisPoints) => new { rateBasisPoints = basisPoints, repaymentCents = 80000, frequency = "monthly", nextDue = "2026-12-21" };
        const string bounds = "A loan rate must be between 0% and 100%.";

        await Refused(app.Api.Patch($"/api/accounts/{loan}", new { loan = Terms(rate) }), HttpStatusCode.BadRequest, bounds);
        await Refused(app.Api.Post("/api/accounts", new { name = "Bad loan", group = "loan", openingCents = 0, asAt = Today, loan = Terms(rate) }), HttpStatusCode.BadRequest, bounds);
        Assert.Equal([("2026-11-01", 600)], Read(await app.Api.Get(Path(loan))));
        Assert.DoesNotContain((await app.Api.Get("/api/accounts")).EnumerateArray(), a => a.Str("name") == "Bad loan");
        await app.Api.Ok(app.Api.Patch($"/api/accounts/{loan}", new { loan = Terms(10000) }));
    }

    [Fact]
    public async Task Adding_and_removing_each_run_serialisable()
    {
        var levels = new BankFeed.TransactionLevels();
        using var app = new FixedDateApp(Today, levels);
        var loan = await LoanAsync(app.Api);
        levels.Clear();
        await Set(app.Api, loan, "2026-12-01", 550);
        Assert.Equal([System.Data.IsolationLevel.Serializable], levels.Seen);
        levels.Clear();
        await app.Api.Ok(app.Api.Delete($"{Path(loan)}/{(await app.Api.Get(Path(loan))).EnumerateArray().Last().Id()}"));
        Assert.Equal([System.Data.IsolationLevel.Serializable], levels.Seen);
    }

    [Fact]
    public async Task Another_budgets_loan_answers_as_one_that_does_not_exist()
    {
        using var app = new FixedDateApp(Today);
        var loan = await LoanAsync(app.Api);
        var rate = (await app.Api.Get(Path(loan))).EnumerateArray().Single().Id();
        var other = app.Api.ForBudget(await BudgetKit.CreateBudgetAsync(app.Api.Client, "Rates B"));

        Assert.Equal(HttpStatusCode.NotFound, (await other.GetResponse(Path(loan))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Post(Path(loan), new { fromDate = Today, rateBasisPoints = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Delete($"{Path(loan)}/{rate}")).StatusCode);
        Assert.Equal([("2026-11-01", 600)], Read(await app.Api.Get(Path(loan))));
    }
}
