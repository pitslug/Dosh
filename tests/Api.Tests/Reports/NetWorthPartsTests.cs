using System.Text.Json;
using Budgeting.Api.Accounts;
using Budgeting.Api.Tests.Budget;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Reports;

/// <summary>
/// The parts Net worth's table folds (docs/SPEC.md 4.28, "Folding Net worth's table"): under Assets cash, tracking and closed;
/// under Debts open and closed; each listed only when it holds a chosen account, its figures the sum of its accounts' as their
/// side shows them. All names and figures are invented.
/// </summary>
public class NetWorthPartsTests
{
    private const string Range = "range=custom&from=2026-04-10&to=2026-06-17";

    private sealed record World(Guid Everyday, Guid Offset, Guid Super, Guid OldSave, Guid OldShares, Guid Visa, Guid Mortgage, Guid OldCard);

    private static async Task<World> ArrangeAsync(FixedDateApp app)
    {
        var api = app.Api;
        var everyday = await api.CreateAccount("Everyday", openingCents: 1_000_000, asAt: "2026-01-01");
        var offset = await api.CreateAccount("Offset", openingCents: -5_000, asAt: "2026-01-01");
        var super = await api.CreateAccount("Super", group: "tracking", trackingKind: "super", openingCents: 7_000_000, asAt: "2026-01-01");
        var oldSave = await api.CreateAccount("Old savings", openingCents: 30_000, asAt: "2026-01-01");
        var oldShares = await api.CreateAccount("Old shares", group: "tracking", trackingKind: "investment", openingCents: 400_000, asAt: "2026-01-01");
        var visa = await api.CreateAccount("Visa", group: "credit", openingCents: -20_000, asAt: "2026-01-01");
        var mortgage = await api.CreateAccount("Mortgage", group: "loan", openingCents: -40_000_000, asAt: "2026-01-01",
            loan: new { rateBasisPoints = 600, repaymentCents = 200_000, frequency = "monthly", nextDue = "2026-07-28" });
        var oldCard = await api.CreateAccount("Old card", group: "credit", openingCents: -1_200, asAt: "2026-01-01");
        var food = await api.NewCategory("Groceries");
        await app.StoreAsync(r =>
        {
            r.Add(everyday, "2026-05-10", -1_000, t => t.CategoryId = food);
            r.Add(visa, "2026-06-01", -500, t => t.CategoryId = food);
            r.Add(oldSave, "2026-05-03", -10_000, t => t.CategoryId = food);
            r.Valuation(super, "2026-05-31", 7_100_000);
            r.Valuation(oldShares, "2026-05-31", 410_000);
        });
        // Closed with money still in them, as old data can be: their figures still count, under Closed.
        await app.WithDbAsync(async db =>
        {
            foreach (var a in await db.Set<Account>().Where(a => a.Id == oldSave || a.Id == oldShares || a.Id == oldCard).ToListAsync())
                a.IsClosed = true;
            await db.SaveChangesAsync();
        });
        return new World(everyday, offset, super, oldSave, oldShares, visa, mortgage, oldCard);
    }

    private sealed record Part(string Side, string Part_, Guid[] AccountIds, long Opening, long[] Months);

    private static List<Part> Parts(JsonElement worth) => worth.GetProperty("parts").EnumerateArray()
        .Select(p => new Part(p.Str("side")!, p.Str("part")!, p.GetProperty("accountIds").EnumerateArray().Select(x => x.GetGuid()).ToArray(),
            p.Cents("openingCents"), p.CentsArray("months")))
        .ToList();

    [Fact]
    public async Task Each_side_has_its_parts_in_order_with_its_accounts_and_their_summed_figures()
    {
        using var app = new FixedDateApp("2026-06-17");
        var w = await ArrangeAsync(app);
        var worth = await app.Api.Get($"/api/reports/net-worth?{Range}");
        var parts = Parts(worth);

        Assert.Equal([("assets", "cash"), ("assets", "tracking"), ("assets", "closed"), ("debts", "open"), ("debts", "closed")],
            parts.Select(p => (p.Side, p.Part_)).ToArray());
        Assert.Equal([w.Everyday, w.Offset], parts[0].AccountIds);
        Assert.Equal([w.Super], parts[1].AccountIds);
        // A closed account of each side sits in that side's Closed part, in the accounts' order.
        var accounts = worth.GetProperty("accounts").EnumerateArray().Select(a => a.GetProperty("accountId").GetGuid()).ToList();
        Assert.Equal(accounts.Where(id => id == w.OldSave || id == w.OldShares).ToArray(), parts[2].AccountIds);
        Assert.Equal([w.Visa, w.Mortgage], parts[3].AccountIds);
        Assert.Equal([w.OldCard], parts[4].AccountIds);

        // Each part's figures are its accounts' as their side shows them.
        var rows = worth.GetProperty("accounts").EnumerateArray().ToDictionary(a => a.GetProperty("accountId").GetGuid());
        foreach (var p in parts)
        {
            Assert.Equal(p.AccountIds.Sum(id => rows[id].Cents("openingCents")), p.Opening);
            for (var i = 0; i < p.Months.Length; i++) Assert.Equal(p.AccountIds.Sum(id => rows[id].CentsArray("months")[i]), p.Months[i]);
        }
        Assert.Equal((1_000_000L - 5_000, 7_000_000L, 20_000L + 40_000_000), (parts[0].Opening, parts[1].Opening, parts[3].Opening));
        Assert.Equal((430_000L, 1_200L), (parts[2].Opening, parts[4].Opening));
        Assert.Equal([30_000L + 400_000, 20_000 + 410_000, 20_000 + 410_000], parts[2].Months.Select(x => x).ToArray());

        // A side's parts add up to its figures.
        var opening = worth.GetProperty("opening");
        var months = worth.GetProperty("months").EnumerateArray().ToList();
        foreach (var (side, key) in new[] { ("assets", "assetsCents"), ("debts", "debtsCents") })
        {
            var mine = parts.Where(p => p.Side == side).ToList();
            Assert.Equal(opening.Cents(key), mine.Sum(p => p.Opening));
            for (var i = 0; i < months.Count; i++) Assert.Equal(months[i].Cents(key), mine.Sum(p => p.Months[i]));
        }
    }

    [Fact]
    public async Task A_part_is_listed_only_when_it_holds_a_chosen_account()
    {
        using var app = new FixedDateApp("2026-06-17");
        var w = await ArrangeAsync(app);

        var two = Parts(await app.Api.Get($"/api/reports/net-worth?{Range}&accounts={w.Everyday},{w.Visa}"));
        Assert.Equal([("assets", "cash"), ("debts", "open")], two.Select(p => (p.Side, p.Part_)).ToArray());

        var closedOnly = Parts(await app.Api.Get($"/api/reports/net-worth?{Range}&accounts={w.OldCard},{w.Super}"));
        Assert.Equal([("assets", "tracking"), ("debts", "closed")], closedOnly.Select(p => (p.Side, p.Part_)).ToArray());

        Assert.Empty(Parts(await app.Api.Get($"/api/reports/net-worth?{Range}&accounts=")));
    }
}
