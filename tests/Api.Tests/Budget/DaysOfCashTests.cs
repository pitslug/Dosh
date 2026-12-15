using System.Text.Json;
using Budgeting.Api.Accounts;
using Budgeting.Api.Tests.Import;
using Budgeting.Api.Tests.Reports;
using Budgeting.Api.Transactions;

namespace Budgeting.Api.Tests.Budget;

/// <summary>
/// Days of cash on the month read (docs/SPEC.md 4.30): cash held as at today over open Cash and Credit accounts, divided by
/// Profit and loss's spending a day over at most the last 90 days. Today is 17 June 2026 throughout, so a 90-day window runs from
/// 20 March. All names and figures are invented.
/// </summary>
public class DaysOfCashTests
{
    private const string Today = "2026-06-17";

    private static JsonElement DaysOf(JsonElement month) => month.GetProperty("daysOfCash");

    private static void Figure(JsonElement month, long days, long daily, string from, string to = Today)
    {
        var d = DaysOf(month);
        Assert.True(d.ValueKind == JsonValueKind.Object, $"daysOfCash is {d}");
        Assert.Equal((days, daily, from, to), (d.Cents("days"), d.Cents("dailySpendCents"), d.Str("fromDate"), d.Str("toDate")));
    }

    private static void Nothing(JsonElement month) => Assert.Equal(JsonValueKind.Null, DaysOf(month).ValueKind);

    private static Task SetClosedAsync(FixedDateApp app, Guid account) => app.WithDbAsync(async db =>
    {
        (await db.Set<Account>().FindAsync(account))!.IsClosed = true;
        await db.SaveChangesAsync();
    });

    [Fact]
    public async Task A_young_budget_counts_from_its_earliest_transaction_whatever_month_is_viewed_and_writes_answer_it_too()
    {
        using var app = new FixedDateApp(Today);
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100_000, asAt: "2026-06-01");
        var groceries = await app.Api.NewCategory("Groceries");
        await app.StoreAsync(r => r.Add(cash, "2026-06-05", -3_000, t => t.CategoryId = groceries));

        // 17 days; 3,000 / 17 = 176.47 rounds to 176; 97,000 / 176 = 551.1 rounds down.
        Figure(await app.Month("2026-06"), 551, 176, "2026-06-01");
        Figure(await app.Month("2027-01"), 551, 176, "2026-06-01");
        Figure(await app.Month("2025-01"), 551, 176, "2026-06-01");
        var written = await app.Api.Ok(app.Api.Put($"/api/budget/2026-06/categories/{groceries}", new { allocatedCents = 1_000 }));
        Figure(written, 551, 176, "2026-06-01");
    }

    [Theory]
    [InlineData("2026-06-05", null, null)] // 13 days
    [InlineData("2026-06-04", 453L, 214L)] // 14 days: 3,000 / 14 = 214.3 rounds to 214; 97,000 / 214 = 453.3
    public async Task Fewer_than_fourteen_days_give_no_figure(string firstDate, long? days, long? daily)
    {
        using var app = new FixedDateApp(Today);
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100_000, asAt: firstDate);
        var groceries = await app.Api.NewCategory("Groceries");
        await app.StoreAsync(r => r.Add(cash, "2026-06-10", -3_000, t => t.CategoryId = groceries));

        var month = await app.Month("2026-06");
        if (days is null) Nothing(month);
        else Figure(month, days.Value, daily!.Value, firstDate);
    }

    [Fact]
    public async Task The_earliest_transaction_on_any_account_starts_the_window()
    {
        using var app = new FixedDateApp(Today);
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100_000, asAt: "2026-06-10");
        await app.Api.CreateAccount("Shares", group: "tracking", trackingKind: "investment", openingCents: 0, asAt: "2026-01-01");
        var loan = await app.Api.CreateAccount("Mortgage", group: "loan", openingCents: -1_000_000, asAt: "2026-06-01",
            loan: new { rateBasisPoints = 600, repaymentCents = 20_000, frequency = "monthly", nextDue = "2026-07-28" });
        var groceries = await app.Api.NewCategory("Groceries");
        await app.StoreAsync(r => r.Add(cash, "2026-06-10", -3_000, t => t.CategoryId = groceries));

        // The loan's starting balance on 1 June is the earliest transaction (a valuation is not one): 17 days.
        Assert.NotEqual(Guid.Empty, loan);
        Figure(await app.Month("2026-06"), 551, 176, "2026-06-01");
    }

    [Fact]
    public async Task No_transactions_or_only_future_ones_give_no_figure()
    {
        using var app = new FixedDateApp(Today);
        Nothing(await app.Month("2026-06"));

        var cash = await app.Api.CreateAccount("Everyday", openingCents: 0);
        var groceries = await app.Api.NewCategory("Groceries");
        await app.StoreAsync(r =>
        {
            r.Add(cash, "2026-07-01", 100_000, t => t.IsStartingBalance = true);
            r.Add(cash, "2026-07-02", -3_000, t => t.CategoryId = groceries);
        });
        Nothing(await app.Month("2026-06"));
    }

    [Theory]
    [InlineData(-500L, 0L)] // nothing spent but a refund
    [InlineData(-500L, 500L)] // spending of exactly nothing
    [InlineData(0L, 0L)] // income only
    public async Task Spending_of_nothing_or_less_gives_no_figure(long refund, long spent)
    {
        using var app = new FixedDateApp(Today);
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100_000, asAt: "2026-01-01");
        var groceries = await app.Api.NewCategory("Groceries");
        await app.StoreAsync(r =>
        {
            r.Add(cash, "2026-05-01", 300_000, t => t.IsIncome = true);
            if (refund != 0) r.Add(cash, "2026-05-02", -refund, t => t.CategoryId = groceries);
            if (spent != 0) r.Add(cash, "2026-05-03", -spent, t => t.CategoryId = groceries);
        });
        Nothing(await app.Month("2026-06"));
    }

    [Theory]
    [InlineData(44L, null, null)] // 0.49 a day rounds to 0: no figure
    [InlineData(45L, 909_955L, 1L)] // 0.5 a day rounds away from zero
    [InlineData(9_044L, 9_009L, 100L)] // 100.49 rounds to 100; 900,956 / 100 = 9,009.56 rounds down
    [InlineData(9_045L, 8_920L, 101L)] // 100.5 rounds to 101; 900,955 / 101 = 8,920.3 rounds down
    public async Task Spending_a_day_rounds_half_away_from_zero_over_ninety_days_and_days_round_down(long spent, long? days, long? daily)
    {
        using var app = new FixedDateApp(Today);
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 1_000_000, asAt: "2026-01-01");
        var groceries = await app.Api.NewCategory("Groceries");
        await app.StoreAsync(r =>
        {
            // The day before the window: held, never spent.
            r.Add(cash, "2026-03-19", -90_000, t => t.CategoryId = groceries);
            // The window's first and last days both count.
            r.Add(cash, "2026-03-20", -40, t => t.CategoryId = groceries);
            r.Add(cash, Today, -(spent - 40), t => t.CategoryId = groceries);
        });

        var month = await app.Month("2026-06");
        if (days is null) Nothing(month);
        else Figure(month, days.Value, daily!.Value, "2026-03-20");
    }

    [Theory]
    [InlineData(1_000L)] // held: 1,000 - 9,045 is below zero
    [InlineData(9_045L)] // held: exactly zero
    public async Task Cash_held_of_zero_or_less_gives_zero_days(long opening)
    {
        using var app = new FixedDateApp(Today);
        var cash = await app.Api.CreateAccount("Everyday", openingCents: opening, asAt: "2026-01-01");
        var groceries = await app.Api.NewCategory("Groceries");
        await app.StoreAsync(r => r.Add(cash, "2026-05-01", -9_045, t => t.CategoryId = groceries));

        Figure(await app.Month("2026-06"), 0, 101, "2026-03-20");
    }

    [Theory]
    [InlineData(null, 910L)] // no card: 91,000 / 100
    [InlineData(-20_000L, 710L)] // a card owed 20,000 takes it off
    [InlineData(20_000L, 1_110L)] // a card 20,000 in credit adds it
    public async Task What_a_card_is_owed_comes_off_cash_held_and_a_card_in_credit_adds(long? cardBalance, long days)
    {
        using var app = new FixedDateApp(Today);
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100_000, asAt: "2026-01-01");
        var card = await app.Api.CreateAccount("Visa", group: "credit", openingCents: 0, asAt: "2026-01-01");
        var groceries = await app.Api.NewCategory("Groceries");
        await app.StoreAsync(r =>
        {
            r.Add(cash, "2026-05-01", -9_000, t => t.CategoryId = groceries);
            if (cardBalance is long cents) r.Add(card, "2026-01-01", cents, t => t.IsStartingBalance = true);
        });

        Figure(await app.Month("2026-06"), days, 100, "2026-03-20");
    }

    [Fact]
    public async Task Cash_held_is_open_cash_and_card_accounts_as_at_today()
    {
        using var app = new FixedDateApp(Today);
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100_000, asAt: "2026-01-01");
        var closedCash = await app.Api.CreateAccount("Old savings", openingCents: 70_000, asAt: "2026-01-01");
        var card = await app.Api.CreateAccount("Visa", group: "credit", openingCents: 0, asAt: "2026-01-01");
        var closedCard = await app.Api.CreateAccount("Old card", group: "credit", openingCents: 0, asAt: "2026-01-01");
        await app.Api.CreateAccount("Mortgage", group: "loan", openingCents: -40_000_000, asAt: "2026-01-01",
            loan: new { rateBasisPoints = 600, repaymentCents = 200_000, frequency = "monthly", nextDue = "2026-07-28" });
        await app.Api.CreateAccount("Shares", group: "tracking", trackingKind: "investment", openingCents: 1_000_000, asAt: "2026-01-01");
        var groceries = await app.Api.NewCategory("Groceries");
        await app.StoreAsync(r =>
        {
            r.Add(cash, "2026-06-10", -9_000, t => t.CategoryId = groceries);
            // Dated after today: not yet held.
            r.Add(cash, "2026-07-01", 50_000, t => t.IsIncome = true);
            r.Add(card, "2026-06-05", -2_000, t => t.CategoryId = groceries);
            r.Add(closedCard, "2026-01-01", -4_000, t => t.IsStartingBalance = true);
        });
        await SetClosedAsync(app, closedCash);
        await SetClosedAsync(app, closedCard);

        // Spent 11,000 over 90 days: 122.2 rounds to 122. Held: 91,000 on cash less 2,000 owed on the card = 89,000; 729.5 rounds down.
        Figure(await app.Month("2026-06"), 729, 122, "2026-03-20");
    }

    [Fact]
    public async Task Spending_is_profit_and_losss_total_for_the_same_dates_refunds_and_card_purchases_as_it_counts_them()
    {
        using var app = new FixedDateApp(Today);
        var api = app.Api;
        var cash = await api.CreateAccount("Everyday", openingCents: 1_000_000, asAt: "2026-01-01");
        var closedCash = await api.CreateAccount("Old savings", openingCents: 50_000, asAt: "2026-01-01");
        var card = await api.CreateAccount("Visa", group: "credit", openingCents: 0, asAt: "2026-01-01");
        var loan = await api.CreateAccount("Mortgage", group: "loan", openingCents: -40_000_000, asAt: "2026-01-01",
            loan: new { rateBasisPoints = 600, repaymentCents = 200_000, frequency = "monthly", nextDue = "2026-07-28" });
        var loanPayment = (await api.Account(loan)).GetProperty("paymentCategoryId").GetGuid();
        var living = await api.CreateGroup("Living");
        var groceries = await api.CreateCategory(living, "Groceries");
        var rent = await api.CreateCategory(living, "Rent");
        await app.StoreAsync(r =>
        {
            r.Add(cash, "2026-04-15", 300_000, t => t.IsIncome = true);
            r.Add(cash, "2026-03-10", -99_999, t => t.CategoryId = groceries);
            // A card purchase counts on the day; paying the card counts nothing.
            r.Add(card, "2026-06-05", -3_000, t => t.CategoryId = groceries);
            r.Pair(cash, card, "2026-06-10", 3_000);
            // A refund takes spending down.
            r.Add(cash, "2026-05-12", 1_000, t => t.CategoryId = groceries);
            // A loan repayment counts in full; interest counts nothing.
            r.Pair(cash, loan, "2026-05-28", 200_000, fromLeg: t => t.CategoryId = loanPayment);
            r.Add(loan, "2026-05-31", -1_000);
            r.Add(cash, "2026-05-09", -700, t => t.State = TransactionState.Uncleared);
            r.Add(cash, "2026-05-30", 50, t => { t.IsIncome = true; t.IsBalancing = true; });
            var split = r.Add(cash, "2026-04-20", -9_000);
            r.Add(cash, "2026-04-20", -6_000, t => { t.SplitParentId = split.Id; t.CategoryId = groceries; });
            r.Add(cash, "2026-04-20", -3_000, t => { t.SplitParentId = split.Id; t.CategoryId = rent; });
            // Spending on an account closed since still counts, as Profit and loss with every account chosen counts it.
            r.Add(closedCash, "2026-04-10", -1_500, t => t.CategoryId = groceries);
            r.Add(cash, "2026-06-20", -5_000, t => t.CategoryId = groceries);
        });
        await SetClosedAsync(app, closedCash);

        var month = await app.Month("2026-06");
        var d = DaysOf(month);
        var pl = await api.Get($"/api/reports/profit-loss?range=custom&from={d.Str("fromDate")}&to={d.Str("toDate")}");
        var spending = pl.GetProperty("spending").Cents("totalCents");

        // 1,500 + 3,000 + 200,000 - 1,000 + 700 + 9,000.
        Assert.Equal(213_200, spending);
        Assert.Equal(Budgeting.Api.Reports.Rounding.HalfAwayFromZero(spending, 90), d.Cents("dailySpendCents"));
        // 213,200 / 90 = 2,368.9 rounds to 2,369. Held: 988,351 on cash, nothing on the card; 417.2 rounds down.
        Figure(month, 417, 2_369, "2026-03-20");
    }
}

/// <summary>Stored amounts whose cash held cannot be added up (docs/SPEC.md 4.30): the budget read's 409, as Net worth answers.</summary>
public class DaysOfCashOverflowTests
{
    private const string CouldNotWorkOut = "The budget could not be worked out from the stored data: an amount is beyond the largest amount the app can hold.";

    [Fact]
    public async Task Cash_held_that_cannot_be_added_up_answers_the_month_read_with_409_and_words_not_a_bare_500()
    {
        using var app = new FixedDateApp("2026-06-17");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100_000, asAt: "2026-01-01");
        var savingsA = await app.Api.CreateAccount("Savings A", openingCents: 0);
        var savingsB = await app.Api.CreateAccount("Savings B", openingCents: 0);
        var groceries = await app.Api.NewCategory("Groceries");
        // Stored past AmountBounds, as only old or hand-made data can be: transfers between cash accounts have no budget effect,
        // so the budget itself adds nothing up, but Everyday's balance passes the largest long.
        const long Huge = long.MaxValue / 2 + 1;
        await app.StoreAsync(r =>
        {
            r.Add(cash, "2026-05-01", -9_000, t => t.CategoryId = groceries);
            r.Pair(savingsA, cash, "2026-02-01", Huge);
            r.Pair(savingsB, cash, "2026-02-02", Huge);
        });

        Assert.Equal(CouldNotWorkOut, await TestApi.Problem(await app.Api.GetResponse("/api/budget/2026-06"), System.Net.HttpStatusCode.Conflict));
        var netWorth = await app.Api.GetResponse("/api/reports/net-worth?range=custom&from=2026-06-01&to=2026-06-17");
        Assert.Equal(CouldNotWorkOut, await TestApi.Problem(netWorth, System.Net.HttpStatusCode.Conflict));
    }
}

/// <summary>
/// How long a budget read takes over 50,000 transactions with Days of cash (docs/SPEC.md 4.30). A measurement, skipped unless
/// <c>DAYS_OF_CASH_MEASURE=1</c>.
/// </summary>
public class DaysOfCashMeasurement(Xunit.Abstractions.ITestOutputHelper output)
{
    [MeasurementFact("DAYS_OF_CASH_MEASURE")]
    public async Task A_budget_read_over_fifty_thousand_transactions()
    {
        using var app = new FixedDateApp("2026-12-10");
        await ReportReadCostTests.ArrangeAsync(app, 50_000, wide: true);
        output.WriteLine($"daysOfCash: {(await app.Month("2026-12")).GetProperty("daysOfCash")}");
        var times = new List<long>();
        for (var i = 0; i < 5; i++)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            await app.Month("2026-12");
            times.Add(clock.ElapsedMilliseconds);
        }
        output.WriteLine($"GET /budget/2026-12: {string.Join(", ", times)} ms (best {times.Min()} ms).");
    }
}

/// <summary>
/// The budget read's cost with Days of cash (docs/SPEC.md 4.30): the same database reads for 10 transactions as for 1,000 over more
/// accounts, categories, payees and months, and the transactions read once.
/// </summary>
public class DaysOfCashCostTests
{
    [Fact]
    public async Task The_budget_read_reads_the_same_for_ten_transactions_as_for_a_thousand_and_the_transactions_once()
    {
        async Task<(int Count, List<string> Commands, JsonElement Answer)> ReadsAsync(int rows)
        {
            var counter = new ReportReadCostTests.CommandCounter();
            using var app = new FixedDateApp("2026-12-10", counter);
            await ReportReadCostTests.ArrangeAsync(app, rows, wide: rows > 10);
            await app.Month("2026-12");
            counter.Commands.Clear();
            counter.Count = 0;
            counter.Counting = true;
            var answer = await app.Month("2026-12");
            counter.Counting = false;
            return (counter.Count, counter.Commands.ToList(), answer);
        }

        var few = await ReadsAsync(10);
        var many = await ReadsAsync(1_000);
        Assert.Equal(JsonValueKind.Object, few.Answer.GetProperty("daysOfCash").ValueKind);
        Assert.Equal(JsonValueKind.Object, many.Answer.GetProperty("daysOfCash").ValueKind);
        Assert.True(few.Count == many.Count, $"10 rows: {few.Count} reads; 1,000 rows: {many.Count} reads.\n" + string.Join("\n---\n", many.Commands));
        Assert.True(many.Commands.Count(c => c.Contains("FROM \"Transactions\"", StringComparison.Ordinal)) == 1, string.Join("\n---\n", many.Commands));
    }
}
