using Budgeting.Api.Tests.Budget;

namespace Budgeting.Api.Tests.Reports;

/// <summary>
/// The server turns a range word into dates from today (docs/SPEC.md 4.28, "The filters"): each word on 1 January, 30 June,
/// 1 July, 31 December and 29 February, written out by hand. All names and figures are invented.
/// </summary>
public class ReportRangeTests
{
    // today | word | from | to
    private static readonly string[][] Table =
    [
        ["2026-01-01", "this-month", "2026-01-01", "2026-01-01"],
        ["2026-01-01", "last-month", "2025-12-01", "2025-12-31"],
        ["2026-01-01", "last-3-months", "2025-11-01", "2026-01-01"],
        ["2026-01-01", "last-6-months", "2025-08-01", "2026-01-01"],
        ["2026-01-01", "last-12-months", "2025-02-01", "2026-01-01"],
        ["2026-01-01", "this-year", "2026-01-01", "2026-01-01"],
        ["2026-01-01", "last-year", "2025-01-01", "2025-12-31"],
        ["2026-01-01", "this-fy", "2025-07-01", "2026-01-01"],
        ["2026-01-01", "last-fy", "2024-07-01", "2025-06-30"],

        ["2026-06-30", "this-month", "2026-06-01", "2026-06-30"],
        ["2026-06-30", "last-month", "2026-05-01", "2026-05-31"],
        ["2026-06-30", "last-3-months", "2026-04-01", "2026-06-30"],
        ["2026-06-30", "last-6-months", "2026-01-01", "2026-06-30"],
        ["2026-06-30", "last-12-months", "2025-07-01", "2026-06-30"],
        ["2026-06-30", "this-year", "2026-01-01", "2026-06-30"],
        ["2026-06-30", "last-year", "2025-01-01", "2025-12-31"],
        ["2026-06-30", "this-fy", "2025-07-01", "2026-06-30"],
        ["2026-06-30", "last-fy", "2024-07-01", "2025-06-30"],

        ["2026-07-01", "this-month", "2026-07-01", "2026-07-01"],
        ["2026-07-01", "last-month", "2026-06-01", "2026-06-30"],
        ["2026-07-01", "last-3-months", "2026-05-01", "2026-07-01"],
        ["2026-07-01", "last-6-months", "2026-02-01", "2026-07-01"],
        ["2026-07-01", "last-12-months", "2025-08-01", "2026-07-01"],
        ["2026-07-01", "this-year", "2026-01-01", "2026-07-01"],
        ["2026-07-01", "last-year", "2025-01-01", "2025-12-31"],
        ["2026-07-01", "this-fy", "2026-07-01", "2026-07-01"],
        ["2026-07-01", "last-fy", "2025-07-01", "2026-06-30"],

        ["2026-12-31", "this-month", "2026-12-01", "2026-12-31"],
        ["2026-12-31", "last-month", "2026-11-01", "2026-11-30"],
        ["2026-12-31", "last-3-months", "2026-10-01", "2026-12-31"],
        ["2026-12-31", "last-6-months", "2026-07-01", "2026-12-31"],
        ["2026-12-31", "last-12-months", "2026-01-01", "2026-12-31"],
        ["2026-12-31", "this-year", "2026-01-01", "2026-12-31"],
        ["2026-12-31", "last-year", "2025-01-01", "2025-12-31"],
        ["2026-12-31", "this-fy", "2026-07-01", "2026-12-31"],
        ["2026-12-31", "last-fy", "2025-07-01", "2026-06-30"],

        ["2028-02-29", "this-month", "2028-02-01", "2028-02-29"],
        ["2028-02-29", "last-month", "2028-01-01", "2028-01-31"],
        ["2028-02-29", "last-3-months", "2027-12-01", "2028-02-29"],
        ["2028-02-29", "last-6-months", "2027-09-01", "2028-02-29"],
        ["2028-02-29", "last-12-months", "2027-03-01", "2028-02-29"],
        ["2028-02-29", "this-year", "2028-01-01", "2028-02-29"],
        ["2028-02-29", "last-year", "2027-01-01", "2027-12-31"],
        ["2028-02-29", "this-fy", "2027-07-01", "2028-02-29"],
        ["2028-02-29", "last-fy", "2026-07-01", "2027-06-30"],
    ];

    [Theory]
    [InlineData("2026-01-01")]
    [InlineData("2026-06-30")]
    [InlineData("2026-07-01")]
    [InlineData("2026-12-31")]
    [InlineData("2028-02-29")]
    public async Task Each_range_word_gives_the_dates_written_out_for_that_day_on_every_report(string today)
    {
        using var app = new FixedDateApp(today);
        await app.Api.CreateAccount("Everyday", openingCents: 1_000, asAt: "2020-01-15");
        var rows = Table.Where(r => r[0] == today).ToList();
        Assert.Equal(9, rows.Count);
        foreach (var report in ReportKit.Reports)
        {
            foreach (var row in rows)
            {
                var answer = await app.Api.Get($"/api/reports/{report}?range={row[1]}");
                Assert.True((row[2], row[3]) == (answer.Str("from"), answer.Str("to")), $"{report} {row[1]} on {today}: {answer.Str("from")} to {answer.Str("to")}");
                Assert.False(answer.GetProperty("cut").GetBoolean());
            }

            // Left out, the range is the last 12 months.
            var last12 = rows.Single(r => r[1] == "last-12-months");
            var plain = await app.Api.Get($"/api/reports/{report}");
            Assert.Equal((last12[2], last12[3]), (plain.Str("from"), plain.Str("to")));
        }
    }

    [Fact]
    public async Task All_with_no_transactions_or_valuations_is_todays_month_up_to_today()
    {
        using var app = new FixedDateApp("2026-06-17");
        foreach (var report in ReportKit.Reports)
        {
            var answer = await app.Api.Get($"/api/reports/{report}?range=all");
            Assert.Equal(("2026-06-01", "2026-06-17", false), (answer.Str("from"), answer.Str("to"), answer.GetProperty("cut").GetBoolean()));
        }
    }

    [Fact]
    public async Task All_starts_on_the_first_of_the_month_of_the_earliest_transaction()
    {
        using var app = new FixedDateApp("2026-06-17");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 1_000, asAt: "2021-03-15");
        await app.StoreAsync(r => r.Add(cash, "2022-01-09", -100, t => t.IsIncome = true));
        foreach (var report in ReportKit.Reports)
        {
            var answer = await app.Api.Get($"/api/reports/{report}?range=all");
            Assert.Equal(("2021-03-01", "2026-06-17", false), (answer.Str("from"), answer.Str("to"), answer.GetProperty("cut").GetBoolean()));
        }
    }

    [Fact]
    public async Task All_starts_at_a_valuation_when_a_valuation_is_the_earliest_thing_stored()
    {
        using var app = new FixedDateApp("2026-06-17");
        // A tracking account holds only valuations, the first from its opening figure.
        await app.Api.CreateAccount("House", group: "tracking", trackingKind: "property", openingCents: 50_000_000, asAt: "2019-05-10");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 1_000, asAt: "2023-02-02");
        foreach (var report in ReportKit.Reports)
        {
            var answer = await app.Api.Get($"/api/reports/{report}?range=all");
            Assert.Equal(("2019-05-01", "2026-06-17"), (answer.Str("from"), answer.Str("to")));
        }
        Assert.NotEqual(Guid.Empty, cash);
    }

    [Fact]
    public async Task All_with_only_a_valuation_starts_at_its_month()
    {
        using var app = new FixedDateApp("2026-06-17");
        await app.Api.CreateAccount("House", group: "tracking", trackingKind: "property", openingCents: 50_000_000, asAt: "2024-11-30");
        foreach (var report in ReportKit.Reports)
        {
            var answer = await app.Api.Get($"/api/reports/{report}?range=all");
            Assert.Equal(("2024-11-01", "2026-06-17", false), (answer.Str("from"), answer.Str("to"), answer.GetProperty("cut").GetBoolean()));
        }
    }

    [Fact]
    public async Task All_is_cut_to_the_ten_years_ending_today_and_says_so()
    {
        using var app = new FixedDateApp("2026-06-17");
        await app.Api.CreateAccount("Everyday", openingCents: 1_000, asAt: "2009-08-20");
        foreach (var report in ReportKit.Reports)
        {
            var answer = await app.Api.Get($"/api/reports/{report}?range=all");
            Assert.Equal(("2016-06-17", "2026-06-17", true), (answer.Str("from"), answer.Str("to"), answer.GetProperty("cut").GetBoolean()));
        }
    }

    [Fact]
    public async Task All_never_reaches_past_today_when_everything_stored_is_dated_later()
    {
        using var app = new FixedDateApp("2026-06-17");
        await app.Api.CreateAccount("Everyday", openingCents: 1_000, asAt: "2026-09-03");
        var answer = await app.Api.Get("/api/reports/profit-loss?range=all");
        Assert.Equal(("2026-06-01", "2026-06-17"), (answer.Str("from"), answer.Str("to")));
    }

    [Fact]
    public async Task Custom_is_taken_as_given_even_past_today_and_ten_years_exactly_is_allowed()
    {
        using var app = new FixedDateApp("2026-06-17");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 0, asAt: "2026-01-01");
        var food = await app.Api.NewCategory("Groceries");
        await app.StoreAsync(r => r.Add(cash, "2026-08-04", -2_500, t => t.CategoryId = food));

        var answer = await app.Api.Get("/api/reports/profit-loss?range=custom&from=2026-07-01&to=2026-08-31");
        Assert.Equal(("2026-07-01", "2026-08-31"), (answer.Str("from"), answer.Str("to")));
        Assert.Equal(2_500, answer.GetProperty("spending").Cents("totalCents"));

        var ten = await app.Api.Get("/api/reports/net-worth?range=custom&from=2016-02-29&to=2026-02-28");
        Assert.Equal(("2016-02-29", "2026-02-28"), (ten.Str("from"), ten.Str("to")));
        var leap = await app.Api.Get("/api/reports/balances?range=custom&from=2018-02-28&to=2028-02-29");
        Assert.Equal(("2018-02-28", "2028-02-29"), (leap.Str("from"), leap.Str("to")));
    }
}
