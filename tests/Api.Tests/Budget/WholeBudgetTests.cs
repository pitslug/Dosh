using System.Net;
using System.Text.Json;
using Budgeting.Api.Budget;
using Budgeting.Api.Tests.Reports;

namespace Budgeting.Api.Tests.Budget;

/// <summary>
/// The whole budget's figures on the month read (docs/SPEC.md 4.46): what you make, spend by priority, save and have left, as the
/// viewed month, the plan and the average of the last whole months. Today is 10 December 2026 throughout. All names and figures
/// are invented.
/// </summary>
public class WholeBudgetTests
{
    private const string Today = "2026-12-10";
    private const string December = "2026-12";

    private static JsonElement Whole(JsonElement month) => month.GetProperty("wholeBudget");

    private static (long? Month, long? Plan, long? Average) F(JsonElement e) => (e.NullableCents("monthCents"), e.NullableCents("planCents"), e.NullableCents("averageCents"));

    private static JsonElement Level(JsonElement whole, string level) => whole.GetProperty("levels").EnumerateArray().Single(l => l.Str("level") == level);

    private static string[] Levels(JsonElement whole) => whole.GetProperty("levels").EnumerateArray().Select(l => l.Str("level")!).ToArray();

    private static List<(string Name, (long?, long?, long?) F)> Items(JsonElement level) =>
        level.GetProperty("items").EnumerateArray().Select(i => (i.Str("name")!, F(i))).ToList();

    private static Task Need(FixedDateApp app, Guid id, object body) => app.Api.Ok(app.Api.Put($"/api/categories/{id}/need", body));

    private static Task Pay(FixedDateApp app, long cents) => app.CreateScheduled(new
    {
        kind = "pay", name = "Pay", amountCents = cents, startDate = "2026-01-01", schedule = new { pattern = "monthlyOnDay", dayOfMonth = 1 },
    });

    /// <summary>Every level's items add up to it, the levels to the spending, and make less spend less save is what is left.</summary>
    private static void AddsUp(JsonElement w)
    {
        foreach (var column in new[] { "monthCents", "planCents", "averageCents" })
        {
            long Of(JsonElement e) => e.NullableCents(column) ?? 0;
            var levels = w.GetProperty("levels").EnumerateArray().ToList();
            Assert.Equal(Of(w.GetProperty("spend")), levels.Sum(Of));
            var save = w.GetProperty("save");
            if (save.ValueKind != JsonValueKind.Null) levels.Add(save);
            foreach (var level in levels)
            {
                Assert.Equal(Of(level), level.GetProperty("items").EnumerateArray().Sum(Of));
                Assert.All(level.GetProperty("items").EnumerateArray(), i => Assert.Equal(0, Of(i) % 100));
            }
            if (w.GetProperty("leftOver").NullableCents(column) is { } left)
                Assert.Equal(left, Of(w.GetProperty("make")) - Of(w.GetProperty("spend")) - (save.ValueKind == JsonValueKind.Null ? 0 : Of(save)));
        }
    }

    [Fact]
    public async Task It_says_what_you_make_spend_by_priority_save_and_have_left()
    {
        using var app = new FixedDateApp(Today);
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 500_000, asAt: "2026-10-01");
        await Pay(app, 500_000);
        var rent = await app.Category("Rent");
        var phone = await app.Category("Phone");
        var dining = await app.Category("Eating out");
        var rainy = await app.Category("Rainy day");
        var gifts = await app.Category("Gifts");
        await Need(app, rent, new { kind = "monthly", amountCents = 200_000, priority = "critical" });
        await Need(app, phone, new { kind = "monthly", amountCents = 5_000, priority = "important" });
        await Need(app, dining, new { kind = "monthly", amountCents = 30_000, priority = "flexible" });
        await Need(app, rainy, new { kind = "monthly", amountCents = 40_000, priority = "savings" });
        await app.StoreAsync(r =>
        {
            foreach (var month in new[] { "2026-10", "2026-11" })
            {
                r.Add(cash, month + "-02", 480_000, t => t.IsIncome = true);
                r.Add(cash, month + "-03", -200_000, t => t.CategoryId = rent);
                r.Add(cash, month + "-04", -60_000, t => t.CategoryId = dining);
            }
            // Spent from savings: counted when it was put away, never again.
            r.Add(cash, "2026-11-20", -70_000, t => t.CategoryId = rainy);
            r.Add(cash, "2026-12-02", 500_000, t => t.IsIncome = true);
            r.Add(cash, "2026-12-03", -25_000, t => t.CategoryId = dining);
            r.Add(cash, "2026-12-03", 5_000, t => t.CategoryId = dining); // a refund
            r.Add(cash, "2026-12-04", -9_000, t => t.CategoryId = gifts);
            r.Add(cash, "2026-12-05", -1_000);
        });
        await app.Allocate("2026-10", rainy, 40_000);
        await app.Allocate("2026-11", rainy, 60_000);
        await app.Allocate(December, rainy, 10_000);

        var w = Whole(await app.Month(December));

        Assert.Equal(2, w.GetProperty("averageMonths").GetInt32());
        Assert.Equal((500_000, 500_000, 480_000), F(w.GetProperty("make")));
        Assert.Equal((30_000, 235_000, 260_000), F(w.GetProperty("spend")));
        Assert.Equal(["critical", "important", "flexible", "noNeed"], Levels(w));
        Assert.Equal((0, 200_000, 200_000), F(Level(w, "critical")));
        Assert.Equal((0, 5_000, 0), F(Level(w, "important")));
        Assert.Equal([("Eating out", (20_000, 30_000, 60_000))], Items(Level(w, "flexible")));
        Assert.Equal([("Gifts", (9_000, 0, 0)), ("Uncategorised", (1_000, 0, 0))], Items(Level(w, "noNeed")));
        Assert.Equal((10_000, 40_000, 50_000), F(w.GetProperty("save")));
        Assert.Equal((null, 225_000, 170_000), F(w.GetProperty("leftOver")));
        AddsUp(w);

        // November: its own month in full, the plan and the average unmoved.
        var november = Whole(await app.Month("2026-11"));
        Assert.Equal((480_000, 500_000, 480_000), F(november.GetProperty("make")));
        Assert.Equal((260_000, 235_000, 260_000), F(november.GetProperty("spend")));
        Assert.Equal((60_000, 40_000, 50_000), F(november.GetProperty("save")));
        Assert.Equal((160_000, 225_000, 170_000), F(november.GetProperty("leftOver")));
        // A month to come has no left over either.
        Assert.Null(F(Whole(await app.Month("2027-01")).GetProperty("leftOver")).Month);
    }

    [Fact]
    public async Task Every_line_is_whole_dollars_and_adds_up_whatever_the_cents()
    {
        using var app = new FixedDateApp(Today);
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 500_000, asAt: "2026-09-01");
        await Pay(app, 123_451);
        var ids = new List<Guid>();
        string[] priorities = ["critical", "important", "flexible", "savings"];
        for (var i = 0; i < 12; i++)
        {
            var id = await app.Category($"Category {i:00}");
            ids.Add(id);
            await Need(app, id, new { kind = i % 2 == 0 ? "weekly" : "monthly", amountCents = 1_033 + i * 37, priority = priorities[i % 4] });
        }
        await app.StoreAsync(r =>
        {
            for (var i = 0; i < 12; i++)
                foreach (var date in new[] { "2026-09-05", "2026-10-05", "2026-11-05", "2026-12-05" })
                    r.Add(cash, date, i % 5 == 0 ? 349 + i : -(1_049 + i * 13), t => t.CategoryId = ids[i]);
            r.Add(cash, "2026-10-01", 98_765, t => t.IsIncome = true);
        });
        for (var i = 3; i < 12; i += 4) await app.Allocate("2026-10", ids[i], 3_333 + i);

        var month = await app.Month(December);
        var w = Whole(month);
        AddsUp(w);
        // The totals are the exact ones rounded once: not a sum of rounded parts.
        long Round(long cents) => Budgeting.Api.Reports.Rounding.HalfAwayFromZero(cents, 100) * 100;
        var plans = month.Leaves().ToDictionary(c => c.Id(), c => c.GetProperty("figures").Cents("planCents"));
        Assert.Equal(Round(month.Cents("planPayCents")), F(w.GetProperty("make")).Plan);
        Assert.Equal(Round(ids.Where((_, i) => i % 4 != 3).Sum(id => plans[id])), F(w.GetProperty("spend")).Plan);
        Assert.Equal(Round(ids.Where((_, i) => i % 4 == 3).Sum(id => plans[id])), F(w.GetProperty("save")).Plan);
        Assert.Equal(month.Cents("planCostsCents"), plans.Values.Sum());
    }

    [Theory]
    [InlineData(new long[] { 150, 150, 100 }, 1, new long[] { 200, 100, 100 })]
    [InlineData(new long[] { 133, 133, 134 }, 1, new long[] { 100, 100, 200 })]
    [InlineData(new long[] { -150, 250 }, 1, new long[] { -100, 200 })]
    [InlineData(new long[] { -30, -30, -40 }, 1, new long[] { 0, 0, -100 })]
    [InlineData(new long[] { 100, 100, 100 }, 3, new long[] { 100, 0, 0 })]
    [InlineData(new long[] { }, 1, new long[] { })]
    public void Parts_share_a_total_in_whole_dollars_with_the_largest_remainders_rounded_up(long[] cents, int months, long[] expected)
    {
        var total = WholeDollars.Round(cents.Sum(), months);
        var parts = WholeDollars.Split(total, cents, months);
        Assert.Equal(expected, parts);
        Assert.Equal(total, parts.Sum());
    }

    [Fact]
    public async Task With_no_pay_there_is_no_plan_to_make_or_to_have_left()
    {
        using var app = new FixedDateApp(Today);
        var rent = await app.Category("Rent");
        await Need(app, rent, new { kind = "monthly", amountCents = 200_000 });
        var w = Whole(await app.Month(December));
        Assert.Equal((0, null, null), F(w.GetProperty("make")));
        Assert.Equal((0, 200_000, null), F(w.GetProperty("spend")));
        Assert.Equal((null, null, null), F(w.GetProperty("leftOver")));
        Assert.Equal(JsonValueKind.Null, w.GetProperty("save").ValueKind);
    }

    [Theory]
    [InlineData("2026-12-01", 0, null)]
    [InlineData("2026-11-02", 0, null)]
    [InlineData("2026-11-01", 1, 30_000L)]
    [InlineData("2026-10-15", 1, 30_000L)]
    [InlineData("2026-10-01", 2, 15_000L)]
    [InlineData("2024-03-01", 12, 2_500L)]
    public async Task The_average_counts_whole_months_since_the_budget_began_twelve_at_most(string began, int months, long? average)
    {
        using var app = new FixedDateApp(Today);
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 500_000, asAt: began);
        // A loan or a tracking account from long before says nothing about when the budget began.
        await app.Api.CreateAccount("Super", group: "tracking", trackingKind: "super", openingCents: 100, asAt: "2020-01-01");
        await app.Api.CreateAccount("Car loan", group: "loan", openingCents: -100_000, asAt: "2020-01-01",
            loan: new { rateBasisPoints = 700, repaymentCents = 0, frequency = "monthly", nextDue = "2026-12-15" });
        var food = await app.Category("Food");
        await app.StoreAsync(r =>
        {
            if (string.CompareOrdinal(began, "2026-11-20") < 0) r.Add(cash, "2026-11-20", -30_000, t => t.CategoryId = food);
            r.Add(cash, "2026-12-02", -7_000, t => t.CategoryId = food);
        });
        var w = Whole(await app.Month(December));
        Assert.Equal((months, average), (w.GetProperty("averageMonths").GetInt32(), F(w.GetProperty("spend")).Average));
        Assert.Equal(7_000, F(w.GetProperty("spend")).Month);
    }

    [Fact]
    public async Task Hidden_categories_are_one_line_and_payments_and_an_idle_buffer_none()
    {
        using var app = new FixedDateApp(Today);
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 500_000, asAt: "2026-11-01");
        var card = await app.Api.CreateAccount("Card", group: "credit", asAt: "2026-11-01");
        var food = await app.Category("Food");
        await Need(app, food, new { kind = "weekly", amountCents = 10_000 });
        var old = await app.Category("Old hobby");
        var older = await app.Category("Older hobby");
        var buffer = await app.Category("Buffer");
        await app.Api.Ok(app.Api.Patch($"/api/categories/{buffer}", new { isMonthlyBuffer = true }));
        await app.StoreAsync(r =>
        {
            r.Add(cash, "2026-11-05", -4_000, t => t.CategoryId = old);
            r.Add(cash, "2026-11-06", -5_000, t => t.CategoryId = older);
            r.Add(card, "2026-12-05", -6_000, t => t.CategoryId = food);
            r.Pair(cash, card, "2026-12-06", 6_000);
        });
        await app.HideHoldingMoneyAsync(old, older);

        var w = Whole(await app.Month(December));
        Assert.Equal(["important", "noNeed"], Levels(w));
        Assert.Equal([("Food", (6_000, 43_300, 0))], Items(Level(w, "important")));
        var none = Level(w, "noNeed");
        Assert.Equal([("Hidden categories", (0, 0, 9_000))], Items(none));
        Assert.Equal(JsonValueKind.Null, none.GetProperty("items")[0].GetProperty("categoryId").ValueKind);
        AddsUp(w);
    }

    [Fact]
    public async Task Line_items_are_lines_of_their_own_and_a_hidden_categorys_are_hidden_with_it()
    {
        using var app = new FixedDateApp(Today);
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 500_000, asAt: "2026-12-01");
        var (car, house) = (await app.Category("Car"), await app.Category("House"));
        async Task<Guid> Item(Guid parent, string name)
        {
            var group = (await app.Api.Get("/api/categories")).EnumerateArray().Single(g => g.GetProperty("categories").EnumerateArray().Any(c => c.Id() == parent)).Id();
            return (await app.Api.Ok(app.Api.Post("/api/categories", new { groupId = group, parentId = parent, name }))).Id();
        }
        var (fuel, tyres, paint) = (await Item(car, "Fuel"), await Item(car, "Tyres"), await Item(house, "Paint"));
        await app.StoreAsync(r =>
        {
            r.Add(cash, "2026-12-02", -3_000, t => t.CategoryId = fuel);
            r.Add(cash, "2026-12-03", -2_000, t => t.CategoryId = tyres);
            r.Add(cash, "2026-12-04", -1_000, t => t.CategoryId = paint);
        });
        await app.HideHoldingMoneyAsync(house);
        Assert.Equal([("Fuel", (3_000, 0, 0)), ("Tyres", (2_000, 0, 0)), ("Hidden categories", (1_000, 0, 0))],
            Items(Level(Whole(await app.Month(December)), "noNeed")).Select(i => (i.Name, (i.F.Item1, i.F.Item2, i.F.Item3 ?? 0))).ToList());
    }

    [Fact]
    public async Task It_counts_the_shown_categories_overspent_and_short()
    {
        using var app = new FixedDateApp(Today);
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 500_000, asAt: "2026-12-01");
        var a = await app.Category("A");
        var b = await app.Category("B");
        var c = await app.Category("C");
        var hidden = await app.Category("D");
        foreach (var id in new[] { b, c, hidden }) await Need(app, id, new { kind = "monthly", amountCents = 1_000 });
        await app.StoreAsync(r => r.Add(cash, "2026-12-05", -4_000, t => t.CategoryId = a));
        await app.HideHoldingMoneyAsync(hidden);
        var w = Whole(await app.Month(December));
        Assert.Equal((1, 2), (w.GetProperty("overspentCount").GetInt32(), w.GetProperty("shortCount").GetInt32()));
    }

    [Fact]
    public async Task Spending_with_nothing_saved_is_profit_and_losss_and_writes_answer_it_too()
    {
        using var app = new FixedDateApp(Today);
        await ReportReadCostTests.ArrangeAsync(app, 300, wide: true);
        foreach (var month in new[] { "2026-09", "2026-10", "2026-11" })
        {
            var last = DateOnly.Parse(month + "-01", System.Globalization.CultureInfo.InvariantCulture).AddMonths(1).AddDays(-1);
            var report = await app.Api.Get($"/api/reports/profit-loss?range=custom&from={month}-01&to={last:yyyy-MM-dd}");
            var w = Whole(await app.Month(month));
            Assert.Equal(WholeDollars.Round(report.GetProperty("spending").Cents("totalCents"), 1), F(w.GetProperty("spend")).Month);
            Assert.Equal(WholeDollars.Round(report.GetProperty("income").Cents("totalCents"), 1), F(w.GetProperty("make")).Month);
            AddsUp(w);
        }
        var food = await app.Category("Food");
        var written = await app.Api.Ok(app.Api.Put($"/api/budget/{December}/categories/{food}", new { allocatedCents = 1_000 }));
        Assert.Equal(Whole(await app.Month(December)).GetRawText(), Whole(written).GetRawText());
    }

    [Fact]
    public async Task Amounts_that_cannot_be_added_up_answer_409()
    {
        using var app = new FixedDateApp(Today);
        await app.Api.CreateAccount("Everyday", openingCents: 100, asAt: "2026-07-01");
        var card = await app.Api.CreateAccount("Card", group: "credit", asAt: "2026-07-01");
        const long Huge = long.MaxValue / 2 + 1;
        // Card spending with no category, which the budget itself can work out: only the total over both months in the average's
        // window passes the largest long.
        await app.StoreAsync(r =>
        {
            r.Add(card, "2026-07-06", -Huge);
            r.Add(card, "2026-08-06", -Huge);
        });
        Assert.Equal("The budget could not be worked out from the stored data: an amount is beyond the largest amount the app can hold.",
            await TestApi.Problem(await app.Api.GetResponse($"/api/budget/{December}"), HttpStatusCode.Conflict));
    }
}
