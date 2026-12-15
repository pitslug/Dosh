using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Budgeting.Api.Accounts;
using Budgeting.Api.Categories;
using Budgeting.Api.Tests.Budget;
using Microsoft.EntityFrameworkCore;
using static Budgeting.Api.Tests.LoanSimulator.LoanSimKit;

namespace Budgeting.Api.Tests.Reports;

/// <summary>
/// The web fixtures answer every report with the server's own answer (docs/SPEC.md 4.28, "Building 4.28", W): a synthetic budget
/// built with the fixture seed's accounts, categories and names (src/web/src/api/fixtures/seed.ts), on the fixtures' day
/// (10 December 2026), read through the real endpoints. Every id the server made is written as the seed's id, so the fixtures'
/// account picker and the answers name the same accounts. This test fails when an answer changes; with <c>RECORD_FIXTURES=1</c>
/// it writes the files and still fails, so a recording run never passes. All names and figures are invented.
/// </summary>
public class ReportFixtureTests
{
    private const string Today = "2026-12-10";
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public static TheoryData<string, string> Files => new()
    {
        { "/api/reports/profit-loss", "reports.profitLoss.json" },
        { "/api/reports/net-worth", "reports.netWorth.json" },
        { "/api/reports/spending", "reports.spending.json" },
        { "/api/reports/spending?by=payee", "reports.spendingByPayee.json" },
        { "/api/reports/spending?focus=groceries", "reports.spendingFocus.json" },
        { "/api/reports/spending?focus=groceries&month=2026-06", "reports.spendingFocusMonth.json" },
        { "/api/reports/balances", "reports.balances.json" },
    };

    [Theory]
    [MemberData(nameof(Files))]
    public async Task The_recorded_answer_is_the_servers_answer_for_the_fixture_budget(string url, string file)
    {
        using var app = new FixedDateApp(Today);
        var ids = await BuildAsync(app);
        // The focus names the seed's id; the server knows the category by the id it made.
        var asked = Regex.Replace(url, "focus=([a-z-]+)", m => "focus=" + ids.Single(x => x.Value == m.Groups[1].Value).Key);
        var answer = await app.Api.Get(asked);
        var text = JsonNode.Parse(answer.GetRawText())!.ToJsonString(Indented).Replace("\r\n", "\n") + "\n";
        foreach (var (made, seedId) in ids) text = text.Replace(made.ToString("D"), seedId, StringComparison.Ordinal);
        Assert.DoesNotMatch("[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}", text);
        var path = Path.Combine(RepoRoot(), "src", "web", "src", "api", "fixtures", file);

        if (Environment.GetEnvironmentVariable("RECORD_FIXTURES") == "1")
        {
            await File.WriteAllTextAsync(path, text);
            Assert.Fail($"{file} recorded; run again without RECORD_FIXTURES.");
        }

        Assert.True(File.Exists(path), $"{file} is missing: run this test with RECORD_FIXTURES=1 to write it.");
        var recorded = (await File.ReadAllTextAsync(path)).Replace("\r\n", "\n");
        Assert.True(recorded == text, $"The server's answer has changed: re-record {file} with RECORD_FIXTURES=1 and check the web fixtures.");
    }

    /// <summary>The fixture budget; answers every id the server made with the seed's id for it.</summary>
    private static async Task<Dictionary<Guid, string>> BuildAsync(FixedDateApp app)
    {
        var api = app.Api;
        var ids = new Dictionary<Guid, string>();
        async Task<Guid> Account(string id, string name, string group, long opening, object? loan = null, string? trackingKind = null)
        {
            var made = await api.CreateAccount(name, group, opening, "2025-12-31", loan, trackingKind);
            ids[made] = id;
            return made;
        }

        var everyday = await Account("everyday", "Everyday", "cash", 400_000);
        var bills = await Account("bills", "Bills account", "cash", 200_000);
        var offset = await Account("offset", "Offset", "cash", 1_500_000);
        var card = await Account("card", "Credit card", "credit", -150_000);
        var mortgage = await Account("mortgage", "Home loan", "loan", -42_600_000,
            loan: new { rateBasisPoints = 550, repaymentCents = 320_000, frequency = "monthly", offsetAccountId = offset, nextDue = "2026-12-21" });
        var superA = await Account("super-a", "Super, Alex", "tracking", 7_800_000, trackingKind: "super");
        var superJ = await Account("super-j", "Super, Jordan", "tracking", 5_700_000, trackingKind: "super");
        var home = await Account("home", "Home, valuation", "tracking", 75_000_000, trackingKind: "property");
        var oldsave = await Account("oldsave", "Old savings", "cash", 620_000);

        var cats = new Dictionary<string, Guid>();
        async Task Group(string id, string name, params (string Id, string Name, (string Id, string Name)[]? Items)[] categories)
        {
            var group = await api.CreateGroup(name);
            ids[group] = id;
            foreach (var (cid, cname, items) in categories)
            {
                var made = await api.CreateCategory(group, cname);
                ids[made] = cid;
                cats[cid] = made;
                foreach (var (iid, iname) in items ?? [])
                {
                    var item = await api.CreateCategory(group, iname, made);
                    ids[item] = iid;
                    cats[iid] = item;
                }
            }
        }

        await Group("bills", "Bills",
            ("utilities", "Utilities", [("power", "Electricity"), ("gas", "Gas"), ("water", "Water"), ("internet", "Internet")]),
            ("rates", "Council rates", null), ("insurance", "Home and car insurance", null), ("streaming", "Streaming", null),
            ("phones", "Phones", null), ("rego", "Car registration", null));
        await Group("living", "Living",
            ("groceries", "Groceries", null), ("fuel", "Fuel", null), ("eating", "Eating out", null), ("household", "Household", null), ("cleaner", "Cleaner", null));
        await Group("later", "Later",
            ("holiday", "Holiday", null), ("buffer", "Rainy day", null), ("gifts", "Christmas and gifts", null), ("monthly-buffer", "Monthly buffer", null));

        // The card's and the loan's payment categories, named and grouped as the seed has them: one group, Loans and cards,
        // placed after Living and before Later as on the budget page.
        await app.WithDbAsync(async db =>
        {
            var cardPay = await db.Set<Account>().Where(a => a.Id == card).Select(a => a.PaymentCategoryId!.Value).SingleAsync();
            var loanPay = await db.Set<Account>().Where(a => a.Id == mortgage).Select(a => a.PaymentCategoryId!.Value).SingleAsync();
            var payments = await db.Set<Category>().Where(c => c.Id == cardPay || c.Id == loanPay).ToListAsync();
            var debtId = payments.Single(c => c.Id == cardPay).GroupId;
            var debt = await db.Set<CategoryGroup>().SingleAsync(g => g.Id == debtId);
            debt.Name = "Loans and cards";
            var living = await db.Set<CategoryGroup>().SingleAsync(g => g.Name == "Living");
            var later = await db.Set<CategoryGroup>().SingleAsync(g => g.Name == "Later");
            debt.SortOrder = living.SortOrder + 1;
            later.SortOrder = living.SortOrder + 2;
            foreach (var c in payments) c.GroupId = debt.Id;
            payments.Single(c => c.Id == cardPay).Name = "Credit card payment";
            payments.Single(c => c.Id == loanPay).Name = "Home loan repayment";
            await db.SaveChangesAsync();
            ids[debt.Id] = "debt";
            ids[cardPay] = "cardpay";
            ids[loanPay] = "homeloan";
            cats["homeloan"] = loanPay;
            // Any other group the accounts made is left empty by the move: removed, as the seed has none.
            var used = (await db.Set<Category>().Select(c => c.GroupId).ToListAsync()).ToHashSet();
            foreach (var other in (await db.Set<CategoryGroup>().ToListAsync()).Where(g => !used.Contains(g.Id)))
                db.Remove(other);
            await db.SaveChangesAsync();
        });

        var today = DateOnly.Parse(Today, CultureInfo.InvariantCulture);
        await app.StoreAsync(r =>
        {
            var payees = new Dictionary<string, Guid>();
            Guid Payee(string name)
            {
                if (payees.TryGetValue(name, out var id)) return id;
                var p = r.Payee(name);
                payees[name] = p.Id;
                ids[p.Id] = "payee-" + Regex.Replace(name.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
                return p.Id;
            }
            bool Past(string date) => DateOnly.Parse(date, CultureInfo.InvariantCulture) <= today;
            var cardSpent = new long[13];
            void Spend(Guid account, string date, string? category, string? payee, long cents)
            {
                if (!Past(date)) return;
                r.Add(account, date, -cents, t => { t.CategoryId = category is null ? null : cats[category]; t.PayeeId = payee is null ? null : Payee(payee); });
                if (account == card) cardSpent[int.Parse(date[5..7], CultureInfo.InvariantCulture)] += cents;
            }
            void Earn(Guid account, string date, string payee, long cents)
            {
                if (Past(date)) r.Add(account, date, cents, t => { t.IsIncome = true; t.PayeeId = Payee(payee); });
            }
            void Move(Guid from, Guid to, string date, long cents, string? category = null)
            {
                if (Past(date)) r.Pair(from, to, date, cents, fromLeg: t => t.CategoryId = category is null ? null : cats[category]);
            }
            string D(int m, int d) => $"2026-{m:00}-{d:00}";

            // One-off spending first, so each month's card payment pays all of the month before.
            Spend(bills, "2026-02-15", "rates", "Bayside Council", 114_000);
            Spend(bills, "2026-08-15", "rates", "Bayside Council", 114_000);
            Spend(bills, "2026-05-03", "rego", "Transport department", 78_000);
            Spend(card, "2026-04-11", "holiday", "Skyways Airline", 684_500);
            Spend(card, "2026-07-04", "holiday", "Harbourside Hotel", 486_400);
            Spend(everyday, "2026-05-20", "buffer", "Gearbox Mechanics", 148_000);
            Spend(everyday, "2026-10-15", "buffer", "Bayside Dental", 118_000);
            Spend(card, "2026-11-21", "gifts", "Driftwood Gifts", 48_900);
            Spend(card, "2026-12-06", "gifts", "Driftwood Gifts", 21_480);
            // A refund, spending with no category and no payee, and card spending waiting for a category.
            Spend(card, "2026-06-18", "household", "Bayside Aquatic Centre", -2_450);
            Spend(everyday, "2026-06-12", null, null, 4_200);
            Spend(card, "2026-12-08", null, "Online shop", 8_640);
            for (var m = 1; m <= 12; m++)
            {
                int last = DateTime.DaysInMonth(2026, m);
                Earn(everyday, D(m, 2), "Pay, Alex", 790_000);
                Earn(everyday, D(m, 3), "Pay, Jordan", 245_000);
                Earn(everyday, D(m, 17), "Pay, Jordan", 245_000);
                if (m < 12) Earn(bills, D(m, last), "Bayside Bank", 300 + m * 37);
                Move(everyday, card, D(m, 2), m == 1 ? 150_000 : cardSpent[m - 1]);
                Move(everyday, bills, D(m, 1), 104_000);
                Move(everyday, mortgage, D(m, 21), 320_000, "homeloan");
                if (Past(D(m, 20))) r.Add(mortgage, D(m, 20), -(195_000 - m * 300));
                Move(everyday, offset, D(m, 27), 150_000);

                foreach (var d in new[] { 3, 10, 17, 24 }) Spend(card, D(m, d), "groceries", "Harvest Lane Grocer", 18_000 + ((m * 731) + (d * 97)) % 9_000);
                Spend(everyday, D(m, 8), "groceries", "Corner Fruit Shop", 3_000 + m * 45);
                Spend(card, D(m, 7), "fuel", "Coastline Fuel", 6_000 + (m * 311) % 2_000);
                Spend(card, D(m, 21), "fuel", "Coastline Fuel", 6_400 + (m * 173) % 1_500);
                Spend(everyday, D(m, 5), "eating", "Saltbush Kitchen", 4_000 + (m * 523) % 6_000);
                Spend(everyday, D(m, 19), "eating", "Pier Fish and Chips", 5_850);
                Spend(card, D(m, 14), "household", "Bayside Aquatic Centre", 2_450);
                Spend(card, D(m, 28), "household", "Bayside Aquatic Centre", 2_450);
                Spend(everyday, D(m, 4), "cleaner", "Sparkle Cleaning", 12_000);
                Spend(everyday, D(m, 18), "cleaner", "Sparkle Cleaning", 12_000);
                Spend(bills, D(m, 18), "internet", "Wattle Broadband", 8_900);
                Spend(bills, D(m, 28), "insurance", "Harbour Insurance", 18_600);
                Spend(card, D(m, 14), "streaming", "Reelhouse", 2_299);
                Spend(bills, D(m, 9), "phones", "Southern Mobile", 6_500);
                if (m % 3 == 1) Spend(bills, D(m, 19), "power", "Wattle Energy", 36_000 + m * 1_150);
                if (m % 2 == 0) Spend(bills, D(m, 22), "gas", "Evergas", 13_000 + m * 420);
                if (m % 3 == 2) Spend(bills, D(m, 8), "water", "Bayside Water", 28_000 + m * 260);
                if (Past(D(m, last)))
                {
                    r.Valuation(superA, D(m, last), 7_800_000 + m * 52_000 + (m % 4 == 0 ? -90_000 : 0));
                    r.Valuation(superJ, D(m, last), 5_700_000 + m * 38_000 + (m % 4 == 0 ? -60_000 : 0));
                }
            }
            // Old savings emptied into the Offset, then closed; the home valued twice.
            Move(oldsave, offset, "2026-03-14", 620_000);
            r.Valuation(home, "2026-03-31", 76_200_000);
            r.Valuation(home, "2026-09-30", 78_000_000);
        });
        await app.WithDbAsync(async db =>
        {
            var old = await db.Set<Account>().SingleAsync(a => a.Id == oldsave);
            old.IsClosed = true;
            await db.SaveChangesAsync();
            // Rows of one date are listed in the order of their ids, which are new on every run: a recorded focus with two lines
            // on one date would record a different order each time. The seed keeps each focus's lines on dates of their own.
            var focused = Files.Select(row => (string)row[0]).SelectMany(url => Regex.Matches(url, "focus=([a-z-]+)").Select(m => m.Groups[1].Value))
                .Distinct().Select(seedId => cats[seedId]).ToList();
            foreach (var category in focused)
            {
                var dates = await db.Set<Budgeting.Api.Transactions.Transaction>().Where(t => t.CategoryId == category).Select(t => t.Date).ToListAsync();
                Assert.True(dates.Count == dates.Distinct().Count(),
                    $"Two lines of the recorded focus {ids[category]} share a date; their order would be random per run. Give each a date of its own.");
            }
            // Transactions are named in the order they were stored (each stored row is a minute later than the one before), so
            // a focus's rows name the same ids on every run.
            var stored = await db.Set<Budgeting.Api.Transactions.Transaction>().Select(t => new { t.Id, t.CreatedAt }).ToListAsync();
            var n = 0;
            foreach (var t in stored.OrderBy(t => t.CreatedAt).ThenBy(t => t.Id)) ids[t.Id] = $"txn-{++n}";
        });
        return ids;
    }
}
