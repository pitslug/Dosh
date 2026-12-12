using System.Text.Json;
using Budgeting.Api.Accounts;
using Budgeting.Api.Tests.Budget;

namespace Budgeting.Api.Tests.Reports;

/// <summary>
/// Net worth and Balance over time (docs/SPEC.md 4.28): balances at a date from <c>AccountBalances.AsAt</c>, a tracking account's
/// from its valuations, assets and debts by group. All names and figures are invented.
/// </summary>
public class NetWorthTests
{
    private const string Range = "range=custom&from=2026-04-10&to=2026-06-17";
    private static readonly Guid LowId = new("00000000-0000-0000-0000-000000000001");
    private static readonly Guid HighId = new("ffffffff-0000-0000-0000-000000000001");

    private sealed record World(Guid Everyday, Guid Offset, Guid Visa, Guid Store, Guid Mortgage, Guid House, Guid OldCard);

    private static async Task<World> ArrangeAsync(FixedDateApp app, bool future = true)
    {
        var api = app.Api;
        var everyday = await api.CreateAccount("Everyday", openingCents: 1_000_000, asAt: "2026-01-01");
        var offset = await api.CreateAccount("Offset", openingCents: -5_000, asAt: "2026-01-01");
        var visa = await api.CreateAccount("Visa", group: "credit", openingCents: -20_000, asAt: "2026-01-01");
        var store = await api.CreateAccount("Store card", group: "credit", openingCents: 1_500, asAt: "2026-01-01");
        var mortgage = await api.CreateAccount("Mortgage", group: "loan", openingCents: -40_000_000, asAt: "2026-01-01",
            loan: new { rateBasisPoints = 600, repaymentCents = 200_000, frequency = "monthly", nextDue = "2026-07-28" });
        var house = await api.CreateAccount("House", group: "tracking", trackingKind: "property", openingCents: 50_000_000, asAt: "2026-01-01");
        var oldCard = await api.CreateAccount("Old card", group: "credit", openingCents: 0, asAt: "2026-01-01");
        await api.Ok(api.Post($"/api/accounts/{oldCard}/close", new { }));
        var food = await api.NewCategory("Groceries");
        var payment = (await api.Account(mortgage)).GetProperty("paymentCategoryId").GetGuid();

        await app.StoreAsync(r =>
        {
            r.Add(everyday, "2026-04-20", -1_000, t => t.CategoryId = food);
            r.Add(everyday, "2026-05-10", 2_000, t => t.IsIncome = true);
            // Two rows that cancel out on one day: the balance does not change that day.
            r.Add(everyday, "2026-05-15", 300, t => t.IsIncome = true);
            r.Add(everyday, "2026-05-15", -300, t => t.CategoryId = food);
            r.Pair(everyday, mortgage, "2026-05-28", 200_000, fromLeg: t => t.CategoryId = payment);
            r.Add(visa, "2026-06-01", -500, t => t.CategoryId = food);
            r.Add(visa, "2026-06-17", -100, t => t.CategoryId = food);
            // A card payment between two chosen accounts: each balance changes that day, their total does not.
            r.Pair(everyday, visa, "2026-06-05", 5_000);
            // Two valuations on one date: the one with the greatest id is the value.
            r.Valuation(house, "2026-05-20", 52_000_000, HighId);
            r.Valuation(house, "2026-05-20", 51_000_000, LowId);
            // A tracking account's rows are never summed.
            r.Add(house, "2026-05-02", 999_999);
            if (future)
            {
                r.Add(everyday, "2026-06-30", -7_000, t => t.CategoryId = food);
                r.Valuation(house, "2026-07-01", 60_000_000);
            }
        });
        return new World(everyday, offset, visa, store, mortgage, house, oldCard);
    }

    [Fact]
    public async Task Assets_and_debts_by_group_with_an_opening_column_and_a_column_per_month()
    {
        using var app = new FixedDateApp("2026-06-17");
        var w = await ArrangeAsync(app);
        var worth = await app.Api.Get($"/api/reports/net-worth?{Range}");

        var opening = worth.GetProperty("opening");
        Assert.Equal("2026-04-09", opening.Str("date"));
        Assert.Equal((50_995_000L, 40_018_500L, 10_976_500L), (opening.Cents("assetsCents"), opening.Cents("debtsCents"), opening.Cents("netCents")));
        var months = worth.GetProperty("months").EnumerateArray().ToList();
        Assert.Equal(["2026-04", "2026-05", "2026-06"], months.Select(m => m.Str("month")).ToArray());
        Assert.Equal([50_994_000L, 52_796_000L, 52_791_000L], months.Select(m => m.Cents("assetsCents")).ToArray());
        Assert.Equal([40_018_500L, 39_818_500L, 39_814_100L], months.Select(m => m.Cents("debtsCents")).ToArray());
        Assert.Equal([10_975_500L, 12_977_500L, 12_976_900L], months.Select(m => m.Cents("netCents")).ToArray());
        Assert.Equal(2_000_400, worth.Cents("changeCents"));

        var accounts = worth.GetProperty("accounts").EnumerateArray().ToList();
        // Ordered as the side panel orders them: open accounts by group, then closed ones.
        var listed = (await app.Api.Get("/api/accounts")).EnumerateArray().ToList();
        string[] groupOrder = ["cash", "credit", "loan", "tracking"];
        var panel = groupOrder.SelectMany(g => listed.Where(a => !a.GetProperty("isClosed").GetBoolean() && a.Str("group") == g))
            .Concat(listed.Where(a => a.GetProperty("isClosed").GetBoolean())).Select(a => a.Id()).ToList();
        Assert.Equal(panel, accounts.Select(a => a.GetProperty("accountId").GetGuid()).ToList());
        Assert.Equal(w.OldCard, accounts[^1].GetProperty("accountId").GetGuid());
        Assert.True(accounts[^1].GetProperty("isClosed").GetBoolean());

        JsonElement Row(Guid id) => accounts.Single(a => a.GetProperty("accountId").GetGuid() == id);
        void Expect(Guid id, string name, string group, string side, long open, long[] figures)
        {
            var row = Row(id);
            Assert.Equal((name, group, side), (row.Str("name"), row.Str("group"), row.Str("side")));
            Assert.Equal(open, row.Cents("openingCents"));
            Assert.Equal(figures, row.CentsArray("months"));
        }
        Expect(w.Everyday, "Everyday", "cash", "assets", 1_000_000, [999_000, 801_000, 796_000]);
        // An overdrawn bank account lowers the assets; a card in credit lowers the debts.
        Expect(w.Offset, "Offset", "cash", "assets", -5_000, [-5_000, -5_000, -5_000]);
        Expect(w.Visa, "Visa", "credit", "debts", 20_000, [20_000, 20_000, 15_600]);
        Expect(w.Store, "Store card", "credit", "debts", -1_500, [-1_500, -1_500, -1_500]);
        Expect(w.Mortgage, "Mortgage", "loan", "debts", 40_000_000, [40_000_000, 39_800_000, 39_800_000]);
        Expect(w.House, "House", "tracking", "assets", 50_000_000, [50_000_000, 52_000_000, 52_000_000]);
        Expect(w.OldCard, "Old card", "credit", "debts", 0, [0, 0, 0]);
    }

    [Fact]
    public async Task The_last_column_at_today_equals_each_accounts_side_panel_balance()
    {
        using var app = new FixedDateApp("2026-06-17");
        await ArrangeAsync(app, future: false);
        var worth = await app.Api.Get("/api/reports/net-worth?range=this-year");
        Assert.Equal("2026-06-17", worth.Str("to"));
        var listed = (await app.Api.Get("/api/accounts")).EnumerateArray().ToList();
        Assert.Equal(7, listed.Count);
        foreach (var account in worth.GetProperty("accounts").EnumerateArray())
        {
            var last = account.CentsArray("months")[^1];
            var balance = last * (account.Str("side") == "debts" ? -1 : 1);
            Assert.Equal(listed.Single(a => a.Id() == account.GetProperty("accountId").GetGuid()).Cents("balanceCents"), balance);
        }
    }

    [Fact]
    public async Task A_future_dated_row_stays_in_the_side_panel_balance_and_out_of_a_report_at_today()
    {
        using var app = new FixedDateApp("2026-06-17");
        var w = await ArrangeAsync(app);
        var everyday = await app.Api.Account(w.Everyday);
        Assert.Equal(796_000 - 7_000, everyday.Cents("balanceCents"));
        var house = await app.Api.Account(w.House);
        Assert.Equal(60_000_000, house.Cents("balanceCents"));

        var worth = await app.Api.Get("/api/reports/net-worth?range=this-month");
        var rows = worth.GetProperty("accounts").EnumerateArray().ToList();
        Assert.Equal(796_000, rows.Single(a => a.GetProperty("accountId").GetGuid() == w.Everyday).CentsArray("months")[^1]);
        Assert.Equal(52_000_000, rows.Single(a => a.GetProperty("accountId").GetGuid() == w.House).CentsArray("months")[^1]);
    }

    [Fact]
    public async Task The_side_panel_takes_the_valuation_with_the_greatest_id_on_its_latest_date()
    {
        using var app = new FixedDateApp("2026-06-17");
        var house = await app.Api.CreateAccount("House", group: "tracking", trackingKind: "property", openingCents: 1_000, asAt: "2026-01-01");
        await app.StoreAsync(r =>
        {
            r.Valuation(house, "2026-05-20", 7_000, HighId);
            r.Valuation(house, "2026-05-20", 6_000, LowId);
        });
        Assert.Equal(7_000, (await app.Api.Account(house)).Cents("balanceCents"));
    }

    [Fact]
    public async Task A_tracking_account_is_zero_before_its_first_valuation()
    {
        using var app = new FixedDateApp("2026-06-17");
        var house = await app.Api.CreateAccount("House", group: "tracking", trackingKind: "property", openingCents: 1_000_000, asAt: "2026-05-15");
        var worth = await app.Api.Get("/api/reports/net-worth?range=custom&from=2026-04-01&to=2026-06-17");
        var row = Assert.Single(worth.GetProperty("accounts").EnumerateArray());
        Assert.Equal(house, row.GetProperty("accountId").GetGuid());
        Assert.Equal(0, row.Cents("openingCents"));
        Assert.Equal([0L, 1_000_000L, 1_000_000L], row.CentsArray("months"));

        var balances = await app.Api.Get($"/api/reports/balances?range=custom&from=2026-04-01&to=2026-06-17&accounts={house}");
        var points = Assert.Single(balances.GetProperty("accounts").EnumerateArray()).GetProperty("points").EnumerateArray()
            .Select(p => (p.Str("date"), p.Cents("cents"))).ToArray();
        Assert.Equal([("2026-03-31", 0L), ("2026-05-15", 1_000_000L), ("2026-06-17", 1_000_000L)], points);
    }

    [Fact]
    public async Task Balance_over_time_has_a_point_the_day_before_on_every_day_the_balance_changes_and_at_the_end()
    {
        using var app = new FixedDateApp("2026-06-17");
        var w = await ArrangeAsync(app);
        var balances = await app.Api.Get($"/api/reports/balances?{Range}");
        Assert.Equal(("2026-04-10", "2026-06-17"), (balances.Str("from"), balances.Str("to")));

        // Left out, the accounts are every open Cash and Credit account.
        var accounts = balances.GetProperty("accounts").EnumerateArray().ToList();
        var listed = (await app.Api.Get("/api/accounts")).EnumerateArray().ToList();
        var panel = new[] { "cash", "credit" }.SelectMany(g => listed.Where(a => !a.GetProperty("isClosed").GetBoolean() && a.Str("group") == g)).Select(a => a.Id()).ToList();
        Assert.Equal(new HashSet<Guid> { w.Everyday, w.Offset, w.Visa, w.Store }, panel.ToHashSet());
        Assert.Equal(panel, accounts.Select(a => a.GetProperty("accountId").GetGuid()).ToList());
        Assert.Equal(accounts.Select(a => a.GetProperty("accountId").GetString()).ToArray(),
            balances.GetProperty("accountIds").EnumerateArray().Select(x => x.GetString()).ToArray());
        (string?, long)[] Points(JsonElement e) => e.GetProperty("points").EnumerateArray().Select(p => (p.Str("date"), p.Cents("cents"))).ToArray();
        JsonElement Row(Guid id) => accounts.Single(a => a.GetProperty("accountId").GetGuid() == id);

        Assert.Equal(("Everyday", "cash"), (Row(w.Everyday).Str("name"), Row(w.Everyday).Str("group")));
        Assert.Equal([("2026-04-09", 1_000_000L), ("2026-04-20", 999_000L), ("2026-05-10", 1_001_000L), ("2026-05-28", 801_000L), ("2026-06-05", 796_000L), ("2026-06-17", 796_000L)],
            Points(Row(w.Everyday)));
        Assert.Equal([("2026-04-09", -5_000L), ("2026-06-17", -5_000L)], Points(Row(w.Offset)));
        // A change on the last day is one point, not two.
        Assert.Equal([("2026-04-09", -20_000L), ("2026-06-01", -20_500L), ("2026-06-05", -15_500L), ("2026-06-17", -15_600L)], Points(Row(w.Visa)));
        // The card payment on 5 June moves both accounts and not their total: no combined point that day.
        Assert.DoesNotContain(Points(balances.GetProperty("combined")), p => p.Item1 == "2026-06-05");
        Assert.Equal([("2026-04-09", 976_500L), ("2026-04-20", 975_500L), ("2026-05-10", 977_500L), ("2026-05-28", 777_500L), ("2026-06-01", 777_000L), ("2026-06-17", 776_900L)],
            Points(balances.GetProperty("combined")));

        // A tracking account's points are its valuations, never its rows.
        var house = await app.Api.Get($"/api/reports/balances?{Range}&accounts={w.House}");
        Assert.Equal([("2026-04-09", 50_000_000L), ("2026-05-20", 52_000_000L), ("2026-06-17", 52_000_000L)],
            Points(Assert.Single(house.GetProperty("accounts").EnumerateArray())));
    }
}
