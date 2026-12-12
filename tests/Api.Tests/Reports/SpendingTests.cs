using System.Text.Json;
using Budgeting.Api.Tests.Budget;

namespace Budgeting.Api.Tests.Reports;

/// <summary>
/// Spending by category or by payee (docs/SPEC.md 4.28): items above zero by total, then the rest, shares of the items above
/// zero in basis points, the 15 largest and the rest, and one item month by month. All names and figures are invented.
/// </summary>
public class SpendingTests
{
    private const string Range = "range=custom&from=2026-04-01&to=2026-06-17";

    private sealed record World(Guid Rent, Guid Fuel, Guid Refunds, Guid Even, Guid Shares, List<Guid> Cats);

    private static async Task<World> ArrangeAsync(FixedDateApp app)
    {
        var api = app.Api;
        var cash = await api.CreateAccount("Everyday", openingCents: 1_000_000, asAt: "2026-01-01");
        var shares = await api.CreateAccount("Shares", group: "tracking", trackingKind: "investment", openingCents: 0, asAt: "2026-01-01");
        var group = await api.CreateGroup("Spend");
        var rent = await api.CreateCategory(group, "Rent");
        var car = await api.CreateCategory(group, "Car");
        var fuel = await api.CreateCategory(group, "Fuel", car);
        var apple = await api.CreateCategory(group, "Apple");
        var banana = await api.CreateCategory(group, "banana");
        var refunds = await api.CreateCategory(group, "Refunds");
        var even = await api.CreateCategory(group, "Even");
        var cats = new List<Guid>();
        for (var i = 1; i <= 14; i++) cats.Add(await api.CreateCategory(group, $"Cat {i:00}"));

        await app.StoreAsync(r =>
        {
            var landlord = r.Payee("Landlord");
            var servo = r.Payee("Servo");
            r.Add(cash, "2026-04-02", -50_000, t => { t.CategoryId = rent; t.PayeeId = landlord.Id; });
            r.Add(cash, "2026-05-02", -50_000, t => { t.CategoryId = rent; t.PayeeId = landlord.Id; });
            r.Add(cash, "2026-06-02", -30_000, t => { t.CategoryId = fuel; t.PayeeId = servo.Id; });
            r.Add(cash, "2026-05-03", -20_000);
            for (var i = 0; i < 13; i++) r.Add(cash, "2026-05-04", -1_000 * (14 - i), t => t.CategoryId = cats[i]);
            // The smallest is a transfer to the tracking account with a category and no payee.
            r.Pair(cash, shares, "2026-05-05", 1_000, fromLeg: t => t.CategoryId = cats[13]);
            r.Add(cash, "2026-05-06", -5_000, t => t.CategoryId = apple);
            r.Add(cash, "2026-05-06", -5_000, t => t.CategoryId = banana);
            r.Add(cash, "2026-05-07", 2_000, t => t.CategoryId = refunds);
            r.Add(cash, "2026-05-08", 500, t => t.CategoryId = even);
            r.Add(cash, "2026-05-08", -500, t => t.CategoryId = even);
            // Out of the range.
            r.Add(cash, "2026-03-31", -77_777, t => t.CategoryId = rent);
        });
        return new World(rent, fuel, refunds, even, shares, cats);
    }

    [Fact]
    public async Task By_category_items_above_zero_come_by_total_then_the_rest_with_shares_and_the_fifteen_largest()
    {
        using var app = new FixedDateApp("2026-06-17");
        var w = await ArrangeAsync(app);
        var answer = await app.Api.Get($"/api/reports/spending?{Range}");

        var items = answer.GetProperty("items").EnumerateArray().ToList();
        string[] names =
        [
            "Rent", "Car: Fuel", "Uncategorised", "Cat 01", "Cat 02", "Cat 03", "Cat 04", "Cat 05", "Cat 06", "Cat 07", "Cat 08", "Cat 09",
            "Apple", "banana", "Cat 10", "Cat 11", "Cat 12", "Cat 13", "Cat 14", "Even", "Refunds",
        ];
        Assert.Equal(names, items.Select(i => i.Str("name")).ToArray());
        Assert.Equal([w.Rent.ToString(), w.Fuel.ToString(), "uncategorised"], items.Take(3).Select(i => i.Str("key")).ToArray());
        Assert.Equal([100_000L, 30_000, 20_000, 14_000], items.Take(4).Select(i => i.Cents("totalCents")).ToArray());
        Assert.Equal([0L, -2_000], items.TakeLast(2).Select(i => i.Cents("totalCents")).ToArray());
        Assert.Equal(263_000, answer.Cents("totalCents"));

        // Shares of the 265,000 above zero, rounded half away from zero; nothing at or below zero has a share.
        Assert.Equal([3_774L, 1_132, 755], items.Take(3).Select(i => i.Cents("shareBp")).ToArray());
        Assert.Equal(38, items.Single(i => i.Str("name") == "Cat 14").Cents("shareBp"));
        Assert.Equal([0L, 0], items.TakeLast(2).Select(i => i.Cents("shareBp")).ToArray());

        // After the 15 largest above zero: Cat 11 to Cat 14.
        Assert.Equal((10_000L, 4L), (answer.Cents("restCents"), answer.Cents("restCount")));
        Assert.Equal(JsonValueKind.Null, answer.GetProperty("focus").ValueKind);
    }

    [Fact]
    public async Task By_payee_items_are_named_as_profit_and_loss_names_them()
    {
        using var app = new FixedDateApp("2026-06-17");
        var w = await ArrangeAsync(app);
        var answer = await app.Api.Get($"/api/reports/spending?{Range}&by=payee");
        var items = answer.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(["No payee", "Landlord", "Servo", "Shares (transfer)"], items.Select(i => i.Str("name")).ToArray());
        Assert.Equal("no-payee", items[0].Str("key"));
        Assert.Equal($"transfer:{w.Shares}", items[3].Str("key"));
        Assert.Equal([132_000L, 100_000, 30_000, 1_000], items.Select(i => i.Cents("totalCents")).ToArray());
        Assert.Equal([5_019L, 3_802, 1_141, 38], items.Select(i => i.Cents("shareBp")).ToArray());
        Assert.Equal((263_000L, 0L, 0L), (answer.Cents("totalCents"), answer.Cents("restCents"), answer.Cents("restCount")));
    }

    [Fact]
    public async Task Focus_on_an_item_gives_it_month_by_month_with_its_whole_month_average()
    {
        using var app = new FixedDateApp("2026-06-17");
        var w = await ArrangeAsync(app);

        var rent = (await app.Api.Get($"/api/reports/spending?{Range}&focus={w.Rent}")).GetProperty("focus");
        Assert.Equal((w.Rent.ToString(), "Rent"), (rent.Str("key"), rent.Str("name")));
        var months = rent.GetProperty("months").EnumerateArray().ToList();
        Assert.Equal([("2026-04", true, 50_000L), ("2026-05", true, 50_000L), ("2026-06", false, 0L)],
            months.Select(m => (m.Str("month"), m.GetProperty("whole").GetBoolean(), m.Cents("cents"))).ToArray());
        Assert.Equal(50_000, rent.Cents("averageCents"));

        var fuel = (await app.Api.Get($"/api/reports/spending?{Range}&focus={w.Fuel}")).GetProperty("focus");
        Assert.Equal(("Car: Fuel", 0L), (fuel.Str("name"), fuel.Cents("averageCents")));

        var refunds = (await app.Api.Get($"/api/reports/spending?{Range}&focus={w.Refunds}")).GetProperty("focus");
        Assert.Equal(-1_000, refunds.Cents("averageCents"));

        var none = (await app.Api.Get($"/api/reports/spending?{Range}&by=payee&focus=no-payee")).GetProperty("focus");
        Assert.Equal(("No payee", 66_000L), (none.Str("name"), none.Cents("averageCents")));

        // A key that is not an item of this answer gives no focus.
        foreach (var key in new[] { w.Rent.ToString() + "&by=payee", "nonsense", Guid.NewGuid().ToString() })
            Assert.Equal(JsonValueKind.Null, (await app.Api.Get($"/api/reports/spending?{Range}&focus={key}")).GetProperty("focus").ValueKind);
        var thisMonth = (await app.Api.Get($"/api/reports/spending?range=this-month&focus={w.Rent}")).GetProperty("focus");
        Assert.Equal(JsonValueKind.Null, thisMonth.ValueKind);
    }

    [Fact]
    public async Task A_split_lines_payee_is_its_parents()
    {
        using var app = new FixedDateApp("2026-06-17");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100_000, asAt: "2026-01-01");
        var food = await app.Api.NewCategory("Groceries");
        var fuel = await app.Api.NewCategory("Fuel");
        await app.StoreAsync(r =>
        {
            var servo = r.Payee("Servo");
            // The payee is on the parent only; the lines carry none.
            var split = r.Add(cash, "2026-06-04", -9_000, t => t.PayeeId = servo.Id);
            r.Add(cash, "2026-06-04", -6_000, t => { t.SplitParentId = split.Id; t.CategoryId = fuel; });
            r.Add(cash, "2026-06-04", -3_000, t => { t.SplitParentId = split.Id; t.CategoryId = food; });
        });
        var answer = await app.Api.Get("/api/reports/spending?range=this-month&by=payee");
        var item = Assert.Single(answer.GetProperty("items").EnumerateArray());
        Assert.Equal(("Servo", 9_000L), (item.Str("name"), item.Cents("totalCents")));
    }

    [Fact]
    public async Task A_focus_given_twice_is_refused()
    {
        using var app = new FixedDateApp("2026-06-17");
        var response = await app.Api.GetResponse("/api/reports/spending?focus=no-payee&focus=uncategorised");
        Assert.Equal("focus must be given once.", await TestApi.Problem(response, System.Net.HttpStatusCode.BadRequest));
        Assert.Equal("bad_query", JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Str("code"));
    }
}
