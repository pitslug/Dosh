using System.Net;
using System.Text.Json;
using Budgeting.Api.Reports;
using Budgeting.Api.Tests.Budget;
using Budgeting.Api.Transactions;

namespace Budgeting.Api.Tests.Reports;

/// <summary>
/// The chosen item's transactions on Spending (docs/SPEC.md 4.28, "The chosen item's transactions"): every spending line of the
/// item in the range, or in the one column whose month is <c>month</c>, newest first, the listed rows capped while the count
/// and the total cover every line. All names and figures are invented.
/// </summary>
public class SpendingTransactionsTests
{
    private const string Range = "range=custom&from=2026-04-01&to=2026-06-17";

    private sealed record World(
        Guid Everyday, Guid Savings, Guid Household, Guid Fuel, Guid Hardware, Guid Pharmacy,
        Transaction Split, Transaction Refund, Transaction NoPayee, Transaction TransferLeg, Transaction April, Transaction May);

    private static async Task<World> ArrangeAsync(FixedDateApp app)
    {
        var api = app.Api;
        var everyday = await api.CreateAccount("Everyday", openingCents: 1_000_000, asAt: "2026-01-01");
        var savings = await api.CreateAccount("Shares", group: "tracking", trackingKind: "investment", openingCents: 0, asAt: "2026-01-01");
        var group = await api.CreateGroup("Living");
        var household = await api.CreateCategory(group, "Household");
        var rent = await api.CreateCategory(group, "Rent");
        var car = await api.CreateCategory(group, "Car");
        var fuel = await api.CreateCategory(group, "Fuel", car);

        Transaction split = null!, refund = null!, noPayee = null!, leg = null!, april = null!, may = null!;
        Guid hardware = default, pharmacy = default;
        await app.StoreAsync(r =>
        {
            var h = r.Payee("Hardware");
            var p = r.Payee("Pharmacy");
            hardware = h.Id;
            pharmacy = p.Id;
            april = r.Add(everyday, "2026-04-10", -5_000, t => { t.CategoryId = household; t.PayeeId = h.Id; t.Memo = "Nails"; });
            may = r.Add(everyday, "2026-05-12", -7_000, t => { t.CategoryId = household; t.PayeeId = p.Id; t.Memo = "Plasters"; });
            r.Add(everyday, "2026-05-20", -400, t => { t.PayeeId = p.Id; t.Memo = "Not yet sorted"; });
            // A split: the payee and memo on the parent, each line with a category and a memo of its own.
            split = r.Add(everyday, "2026-06-03", -9_000, t => { t.PayeeId = h.Id; t.Memo = "Parent memo"; });
            r.Add(everyday, "2026-06-03", -6_000, t => { t.SplitParentId = split.Id; t.CategoryId = household; t.Memo = "Paint"; });
            r.Add(everyday, "2026-06-03", -3_000, t => { t.SplitParentId = split.Id; t.CategoryId = fuel; t.Memo = "Petrol"; });
            r.Add(everyday, "2026-06-04", -50_000, t => t.CategoryId = rent);
            refund = r.Add(everyday, "2026-06-05", 2_500, t => { t.CategoryId = household; t.PayeeId = h.Id; t.Memo = "Returned lamp"; });
            noPayee = r.Add(everyday, "2026-06-05", -1_000, t => t.CategoryId = household);
            leg = r.Pair(everyday, savings, "2026-06-06", 1_500, fromLeg: t => t.CategoryId = household).From;
            // Out of the range.
            r.Add(everyday, "2026-03-31", -77_777, t => { t.CategoryId = household; t.PayeeId = h.Id; });
        });
        return new World(everyday, savings, household, fuel, hardware, pharmacy, split, refund, noPayee, leg, april, may);
    }

    private sealed record Row(string? TransactionId, string? AccountId, string? AccountName, string? Date, string? PayeeName, string? CategoryName, string? Memo, long Cents);

    private static List<Row> Rows(JsonElement transactions) => transactions.GetProperty("rows").EnumerateArray()
        .Select(x => new Row(x.Str("transactionId"), x.Str("accountId"), x.Str("accountName"), x.Str("date"), x.Str("payeeName"),
            x.Str("categoryName"), x.Str("memo"), x.Cents("cents")))
        .ToList();

    /// <summary>Two rows of one date, in the order the answer gives them: by the stored row's id, compared in memory.</summary>
    private static (Guid First, Guid Second) ByStoredId(Guid a, Guid b) => a.CompareTo(b) < 0 ? (a, b) : (b, a);

    [Fact]
    public async Task A_focus_lists_every_line_of_the_item_in_the_range_newest_first_with_its_count_and_total()
    {
        using var app = new FixedDateApp("2026-06-17");
        var w = await ArrangeAsync(app);
        var answer = await app.Api.Get($"/api/reports/spending?{Range}&focus={w.Household}");
        var item = answer.GetProperty("items").EnumerateArray().Single(i => i.Str("key") == w.Household.ToString());
        var t = answer.GetProperty("focus").GetProperty("transactions");

        Assert.Equal(JsonValueKind.Null, t.GetProperty("month").ValueKind);
        Assert.Equal(6, t.Cents("count"));
        Assert.Equal(18_000, t.Cents("totalCents"));
        Assert.Equal(item.Cents("totalCents"), t.Cents("totalCents"));

        var rows = Rows(t);
        var (tie1, tie2) = ByStoredId(w.Refund.Id, w.NoPayee.Id);
        Assert.Equal([w.TransferLeg.Id, tie1, tie2, w.Split.Id, w.May.Id, w.April.Id], rows.Select(r => Guid.Parse(r.TransactionId!)).ToArray());
        Assert.All(rows, r => Assert.Equal((w.Everyday.ToString(), "Everyday"), (r.AccountId, r.AccountName)));

        Assert.Equal(new Row(w.TransferLeg.Id.ToString(), w.Everyday.ToString(), "Everyday", "2026-06-06", "Shares" + ReportService.TransferSuffix, "Household", "", 1_500), rows[0]);
        var refund = rows.Single(r => r.TransactionId == w.Refund.Id.ToString());
        Assert.Equal(("Hardware", "Returned lamp", -2_500L), (refund.PayeeName, refund.Memo, refund.Cents));
        var noPayee = rows.Single(r => r.TransactionId == w.NoPayee.Id.ToString());
        Assert.Equal((ReportService.NoPayeeName, 1_000L), (noPayee.PayeeName, noPayee.Cents));
        // The split line: its parent's id (the row the register shows), its own memo, its parent's payee.
        Assert.Equal(new Row(w.Split.Id.ToString(), w.Everyday.ToString(), "Everyday", "2026-06-03", "Hardware", "Household", "Paint", 6_000), rows[3]);
        Assert.Equal(("2026-04-10", "Nails", 5_000L), (rows[5].Date, rows[5].Memo, rows[5].Cents));
    }

    [Fact]
    public async Task A_month_that_is_a_column_lists_only_that_columns_lines_and_its_total_is_the_columns_figure()
    {
        using var app = new FixedDateApp("2026-06-17");
        var w = await ArrangeAsync(app);
        // June is a partial column (to 17 June).
        var focus = (await app.Api.Get($"/api/reports/spending?{Range}&focus={w.Household}&month=2026-06")).GetProperty("focus");
        var t = focus.GetProperty("transactions");
        var june = focus.GetProperty("months").EnumerateArray().Single(m => m.Str("month") == "2026-06");
        Assert.False(june.GetProperty("whole").GetBoolean());
        Assert.Equal("2026-06", t.Str("month"));
        Assert.Equal((4L, 6_000L), (t.Cents("count"), t.Cents("totalCents")));
        Assert.Equal(june.Cents("cents"), t.Cents("totalCents"));
        Assert.All(Rows(t), r => Assert.StartsWith("2026-06-", r.Date!));

        var may = (await app.Api.Get($"/api/reports/spending?{Range}&focus={w.Household}&month=2026-05")).GetProperty("focus").GetProperty("transactions");
        Assert.Equal(("2026-05", 1L, 7_000L), (may.Str("month"), may.Cents("count"), may.Cents("totalCents")));
        Assert.Equal(("Pharmacy", "Plasters"), (Rows(may)[0].PayeeName, Rows(may)[0].Memo));
    }

    [Fact]
    public async Task A_month_outside_the_range_is_ignored_and_a_focus_naming_nothing_is_still_null()
    {
        using var app = new FixedDateApp("2026-06-17");
        var w = await ArrangeAsync(app);
        foreach (var month in new[] { "2026-03", "2026-07", "1999-01" })
        {
            var t = (await app.Api.Get($"/api/reports/spending?{Range}&focus={w.Household}&month={month}")).GetProperty("focus").GetProperty("transactions");
            Assert.Equal(JsonValueKind.Null, t.GetProperty("month").ValueKind);
            Assert.Equal((6L, 18_000L), (t.Cents("count"), t.Cents("totalCents")));
        }
        var none = await app.Api.Get($"/api/reports/spending?{Range}&focus=nonsense&month=2026-06");
        Assert.Equal(JsonValueKind.Null, none.GetProperty("focus").ValueKind);
        // A month with no focus changes nothing.
        var plain = await app.Api.Get($"/api/reports/spending?{Range}&month=2026-06");
        Assert.Equal(JsonValueKind.Null, plain.GetProperty("focus").ValueKind);
    }

    [Fact]
    public async Task A_line_item_is_named_with_its_parent_and_a_split_line_keeps_its_parents_id()
    {
        using var app = new FixedDateApp("2026-06-17");
        var w = await ArrangeAsync(app);
        var t = (await app.Api.Get($"/api/reports/spending?{Range}&focus={w.Fuel}")).GetProperty("focus").GetProperty("transactions");
        var row = Assert.Single(Rows(t));
        Assert.Equal(new Row(w.Split.Id.ToString(), w.Everyday.ToString(), "Everyday", "2026-06-03", "Hardware", "Car: Fuel", "Petrol", 3_000), row);
    }

    [Fact]
    public async Task By_payee_the_rows_name_their_categories_and_a_split_gives_a_row_per_line()
    {
        using var app = new FixedDateApp("2026-06-17");
        var w = await ArrangeAsync(app);
        var answer = await app.Api.Get($"/api/reports/spending?{Range}&by=payee&focus={w.Hardware}");
        var item = answer.GetProperty("items").EnumerateArray().Single(i => i.Str("key") == w.Hardware.ToString());
        var t = answer.GetProperty("focus").GetProperty("transactions");
        Assert.Equal((4L, 11_500L), (t.Cents("count"), t.Cents("totalCents")));
        Assert.Equal(item.Cents("totalCents"), t.Cents("totalCents"));
        var rows = Rows(t);
        Assert.Equal(["2026-06-05", "2026-06-03", "2026-06-03", "2026-04-10"], rows.Select(r => r.Date).ToArray());
        Assert.Equal(("Household", -2_500L), (rows[0].CategoryName, rows[0].Cents));
        // Both lines of the split are rows of their own under the parent's id.
        Assert.Equal([("Car: Fuel", 3_000L), ("Household", 6_000L)],
            rows.Skip(1).Take(2).Select(r => (r.CategoryName, r.Cents)).OrderBy(x => x.CategoryName, StringComparer.Ordinal).ToArray());
        Assert.All(rows.Skip(1).Take(2), r => Assert.Equal(w.Split.Id.ToString(), r.TransactionId));
        Assert.Equal(("Household", 5_000L), (rows[3].CategoryName, rows[3].Cents));

        var uncategorised = (await app.Api.Get($"/api/reports/spending?{Range}&by=payee&focus={w.Pharmacy}")).GetProperty("focus").GetProperty("transactions");
        Assert.Equal([ReportService.UncategorisedName, "Household"], Rows(uncategorised).Select(r => r.CategoryName).ToArray());

        var transfer = (await app.Api.Get($"/api/reports/spending?{Range}&by=payee&focus=transfer:{w.Savings}")).GetProperty("focus").GetProperty("transactions");
        Assert.Equal(("Shares (transfer)", 1_500L), (Assert.Single(Rows(transfer)).PayeeName, transfer.Cents("totalCents")));
    }

    [Fact]
    public async Task The_newest_two_hundred_are_listed_while_the_count_and_total_cover_every_line()
    {
        using var app = new FixedDateApp("2026-06-17");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 10_000_000, asAt: "2026-01-01");
        var food = await app.Api.NewCategory("Groceries");
        var stored = new List<Transaction>();
        await app.StoreAsync(r =>
        {
            // 205 rows, three to a day, so ties on a date are many.
            for (var i = 0; i < 205; i++)
                stored.Add(r.Add(cash, new DateOnly(2026, 4, 1).AddDays(i / 3).ToString("yyyy-MM-dd"), -(100 + i), t => t.CategoryId = food));
        });

        var answer = await app.Api.Get($"/api/reports/spending?{Range}&focus={food}");
        var t = answer.GetProperty("focus").GetProperty("transactions");
        Assert.Equal(205, t.Cents("count"));
        Assert.Equal(stored.Sum(s => -s.AmountCents), t.Cents("totalCents"));
        var rows = Rows(t);
        Assert.Equal(ReportService.TransactionsCap, rows.Count);
        var expected = stored.OrderByDescending(s => s.Date).ThenBy(s => s.Id).Take(ReportService.TransactionsCap).Select(s => s.Id.ToString()).ToArray();
        Assert.Equal(expected, rows.Select(r => r.TransactionId).ToArray());

        // One month is not cut: every line of it is listed.
        var may = (await app.Api.Get($"/api/reports/spending?{Range}&focus={food}&month=2026-05")).GetProperty("focus").GetProperty("transactions");
        Assert.Equal(may.Cents("count"), Rows(may).Count);
        Assert.Equal(93, may.Cents("count"));
    }

    [Fact]
    public async Task Two_lines_of_one_split_in_one_category_are_listed_by_their_own_ids()
    {
        using var app = new FixedDateApp("2026-06-17");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100_000, asAt: "2026-01-01");
        var food = await app.Api.NewCategory("Groceries");
        var lines = new List<Transaction>();
        await app.StoreAsync(r =>
        {
            var split = r.Add(cash, "2026-06-04", -9_000);
            // Same date, same register row, same category: only the lines' own ids order them.
            for (var i = 0; i < 4; i++)
                lines.Add(r.Add(cash, "2026-06-04", -(1_000 + i), t => { t.SplitParentId = split.Id; t.CategoryId = food; t.Memo = $"Line {i}"; }));
            r.Add(cash, "2026-06-04", -4_994, t => { t.SplitParentId = split.Id; t.CategoryId = food; t.Memo = "Rest"; });
        });
        var t = (await app.Api.Get($"/api/reports/spending?{Range}&focus={food}")).GetProperty("focus").GetProperty("transactions");
        List<Transaction> stored = [];
        await app.WithDbAsync(db => { stored = db.Set<Transaction>().Where(x => x.CategoryId == food).ToList(); return Task.CompletedTask; });
        Assert.Equal(5, stored.Count);
        var expected = stored.OrderBy(x => x.Id).Select(x => x.Memo).ToArray();
        Assert.Equal(expected, Rows(t).Select(r => r.Memo).ToArray());
    }

    [Fact]
    public async Task A_split_that_straddles_the_cut_keeps_its_line_with_the_lower_id()
    {
        using var app = new FixedDateApp("2026-06-17");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 10_000_000, asAt: "2026-01-01");
        var food = await app.Api.NewCategory("Groceries");
        Transaction split = null!;
        var splitLines = new List<Transaction>();
        await app.StoreAsync(r =>
        {
            for (var i = 0; i < ReportService.TransactionsCap - 1; i++)
                r.Add(cash, new DateOnly(2026, 4, 10).AddDays(i / 3).ToString("yyyy-MM-dd"), -(100 + i), t => t.CategoryId = food);
            // The oldest: a split of two lines, which the 200th place cuts between.
            split = r.Add(cash, "2026-04-02", -3_000);
            splitLines.Add(r.Add(cash, "2026-04-02", -1_000, t => { t.SplitParentId = split.Id; t.CategoryId = food; t.Memo = "A"; }));
            splitLines.Add(r.Add(cash, "2026-04-02", -2_000, t => { t.SplitParentId = split.Id; t.CategoryId = food; t.Memo = "B"; }));
        });
        var t = (await app.Api.Get($"/api/reports/spending?{Range}&focus={food}")).GetProperty("focus").GetProperty("transactions");
        Assert.Equal(ReportService.TransactionsCap + 1, t.Cents("count"));
        var rows = Rows(t);
        Assert.Equal(ReportService.TransactionsCap, rows.Count);
        var kept = splitLines.OrderBy(x => x.Id).First();
        Assert.Equal((split.Id.ToString(), kept.Memo, -kept.AmountCents), (rows[^1].TransactionId, rows[^1].Memo, rows[^1].Cents));
    }

    [Theory]
    [InlineData("2026-6")]
    [InlineData("2026-13")]
    [InlineData("2026-06-01")]
    [InlineData("June")]
    [InlineData("")]
    public async Task A_month_that_is_not_yyyy_MM_is_refused(string month)
    {
        using var app = new FixedDateApp("2026-06-17");
        var response = await app.Api.GetResponse($"/api/reports/spending?focus=no-payee&month={month}");
        Assert.Equal("month must be a month, as yyyy-MM.", await TestApi.Problem(response, HttpStatusCode.BadRequest));
        Assert.Equal("bad_query", JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Str("code"));
    }

    [Fact]
    public async Task A_month_given_twice_is_refused()
    {
        using var app = new FixedDateApp("2026-06-17");
        var response = await app.Api.GetResponse("/api/reports/spending?focus=no-payee&month=2026-05&month=2026-06");
        Assert.Equal("month must be given once.", await TestApi.Problem(response, HttpStatusCode.BadRequest));
    }
}
