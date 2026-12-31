using System.Text.Json;
using System.Text.Json.Nodes;
using Budgeting.Api.Assistant;
using Budgeting.Api.Tests.Accounts;
using Budgeting.Api.Tests.Budgets;
using static Budgeting.Api.Tests.Assistant.AssistantKit;

namespace Budgeting.Api.Tests.Assistant;

/// <summary>What an assistant can read, and what it is never told (docs/SPEC.md 4.40).</summary>
public class AssistantToolsTests
{
    private const string Month = "2026-11";

    /// <summary>Texts that appear only as payees, notes or the names of pays, so any of them in an answer is a leak.</summary>
    private const string Shop = "Zqshop", Employer = "Zqemployer", PayName = "Zqpayname", Note = "Zqnote", LineNote = "Zqlinenote", RuleText = "Zqrule";
    private static readonly string[] Private = [Shop, Employer, PayName, Note, LineNote, RuleText];

    private sealed record Household(TestApi Api, Guid Cash, Guid Card, Guid Closed, Guid Food, Guid Fuel, Guid ShopId);

    private static async Task<Household> ArrangeAsync(TestHost host)
    {
        var api = new TestApi(host.CreateClient());
        var cash = await api.CreateAccount("Everyday", openingCents: 500_000);
        var card = await api.CreateAccount("Card", group: "credit", openingCents: -20_000);
        var closed = await api.CreateAccount("Old savings");
        var group = await api.CreateGroup("Living");
        var food = await api.CreateCategory(group, "Food");
        var fuel = await api.CreateCategory(group, "Fuel");
        await api.CreateTransaction(new { accountId = cash, date = "2026-11-02", amountCents = 300_000, payeeName = Employer, isIncome = true, memo = Note + " pay" });
        await api.CreateTransaction(new { accountId = cash, date = "2026-11-05", amountCents = -4_500, payeeName = Shop, categoryId = food, memo = Note });
        await api.CreateTransaction(new
        {
            accountId = card, date = "2026-11-06", amountCents = -9_000, payeeName = Shop, memo = Note + " split",
            splits = new[] { new { categoryId = food, amountCents = -6_000, memo = LineNote }, new { categoryId = fuel, amountCents = -3_000, memo = LineNote + " two" } },
        });
        await api.CreateTransaction(new { accountId = cash, date = "2026-11-07", amountCents = -10_000, transferAccountId = card, memo = Note + " transfer" });
        await api.CreateTransaction(new { accountId = closed, date = "2026-11-03", amountCents = -700, payeeName = Shop, categoryId = fuel });
        await api.CreateTransaction(new { accountId = closed, date = "2026-11-04", amountCents = 700, payeeName = Employer, isIncome = true });
        await api.Ok(api.Put($"/api/budget/{Month}/categories/{food}", new { allocatedCents = 20_000 }));
        await api.Ok(api.Post("/api/scheduled-items", new
        {
            kind = "pay", name = PayName, amountCents = 150_000, accountId = cash, startDate = "2026-11-02", schedule = new { pattern = "everyNWeeks", intervalWeeks = 2, anchor = "2026-11-02" },
        }));
        var shop = (await api.Get("/api/payees/all")).EnumerateArray().Single(p => p.Str("name") == Shop).Id();
        await api.Ok(api.Post($"/api/payees/{shop}/rules", new { kind = "contains", text = RuleText }));
        var close = await api.Post($"/api/accounts/{closed}/close", null);
        Assert.True(close.IsSuccessStatusCode, await close.Content.ReadAsStringAsync());
        return new Household(api, cash, card, closed, food, fuel, shop);
    }

    /// <summary>Every tool with a spread of the arguments a key without payees may send.</summary>
    private static IEnumerable<(string Tool, object Arguments)> Reads(Household h)
    {
        yield return ("get_budget", new { });
        yield return ("get_budget", new { month = Month });
        yield return ("list_accounts", new { });
        yield return ("search_transactions", new { });
        yield return ("search_transactions", new { from = "2026-11-01", to = "2026-11-30", limit = 200 });
        yield return ("search_transactions", new { category = "income" });
        yield return ("search_transactions", new { category = "none" });
        yield return ("search_transactions", new { category = h.Food, transfers = "hide" });
        yield return ("search_transactions", new { accountId = h.Card, offset = 1 });
        foreach (var report in new[] { "get_profit_and_loss", "get_spending", "get_net_worth", "get_account_balances" })
        {
            yield return (report, new { });
            yield return (report, new { range = "all" });
            yield return (report, new { range = "custom", from = "2026-11-01", to = "2026-11-30", accounts = new[] { h.Cash, h.Closed } });
        }
        yield return ("get_budget", new { month = Month, includeHidden = true });
        yield return ("get_spending", new { range = "all", focus = h.Food });
    }

    [Fact]
    public async Task Without_payees_no_payee_note_or_pays_name_is_in_any_answer_and_nothing_can_be_asked_about_one()
    {
        using var host = new TestHost();
        var h = await ArrangeAsync(host);
        var (key, _) = await TurnOnAsync((await AdminAsync(host)).Client);
        var client = Outside(host);
        foreach (var (tool, arguments) in Reads(h))
        {
            var (text, isError) = await CallAsync(client, key, tool, arguments);
            Assert.False(isError, $"{tool} {JsonSerializer.Serialize(arguments)}: {text}");
            foreach (var secret in Private.Append(h.ShopId.ToString()))
                Assert.False(text.Contains(secret, StringComparison.OrdinalIgnoreCase), $"{tool} {JsonSerializer.Serialize(arguments)} tells {secret}: {text}");
        }

        // Not in the list, and refused in the same words as an argument that does not exist, whatever they would have found.
        var listed = (await OkAsync(OlderAsync(client, key, "tools/list"))).ToJsonString();
        foreach (var name in new[] { "\"search\"", "\"payeeId\"", "\"by\"" }) Assert.DoesNotContain(name, listed);
        var unknown = await CallAsync(client, key, "search_transactions", new { invented = 1 });
        Assert.True(unknown.IsError);
        foreach (object arguments in new object[] { new { search = Shop }, new { search = "nothing has this" }, new { payeeId = h.ShopId }, new { payeeId = Guid.NewGuid() } })
            Assert.Equal(unknown, await CallAsync(client, key, "search_transactions", arguments));
        foreach (var by in new[] { "payee", "category" })
            Assert.Equal((true, "This takes only range, from, to, accounts, focus."), Flip(await CallAsync(client, key, "get_spending", new { by })));
        var nothing = await CallAsync(client, key, "get_spending", new { range = "all", focus = "invented" });
        Assert.Equal((AssistantTools.NothingUnderThatKey, true), nothing);
        foreach (var focus in new[] { h.ShopId.ToString(), "no-payee", $"transfer:{h.Card}" })
            Assert.Equal(nothing, await CallAsync(client, key, "get_spending", new { range = "all", focus }));
        var income = (await ReadAsync(client, key, "get_profit_and_loss", new { range = "all" }))["income"]!;
        Assert.Null(income["rows"]);
        Assert.Equal(300_700, (long)income["totalCents"]!);
    }

    private static (bool, string) Flip((string Text, bool IsError) answer) => (answer.IsError, answer.Text);

    [Fact]
    public async Task With_payees_each_appears_where_it_belongs_and_can_be_searched()
    {
        using var host = new TestHost();
        var h = await ArrangeAsync(host);
        var (key, _) = await TurnOnAsync((await AdminAsync(host)).Client, payees: true);
        var client = Outside(host);

        var found = await ReadAsync(client, key, "search_transactions", new { search = Note + " split" });
        var split = Assert.Single(found["transactions"]!.AsArray())!;
        Assert.Equal((Shop, Note + " split"), ((string)split["payee"]!, (string)split["note"]!));
        Assert.Equal([LineNote, LineNote + " two"], split["splits"]!.AsArray().Select(s => (string)s!["note"]!));
        Assert.Equal(2, (int)(await ReadAsync(client, key, "search_transactions", new { payeeId = h.ShopId }))["totalCount"]!);
        Assert.Contains(PayName, (await ReadAsync(client, key, "get_budget"))["asAtToday"]!["pays"]!.ToJsonString());
        Assert.Equal([Employer], (await ReadAsync(client, key, "get_profit_and_loss", new { range = "all" }))["income"]!["rows"]!.AsArray().Select(r => (string)r!["name"]!));
        var byPayee = await ReadAsync(client, key, "get_spending", new { range = "all", by = "payee" });
        Assert.Contains(byPayee["items"]!.AsArray(), i => (string)i!["key"]! == h.ShopId.ToString() && (string)i["name"]! == Shop);
        // Bank rules are offered to no key.
        foreach (var (tool, arguments) in Reads(h)) Assert.DoesNotContain(RuleText, (await CallAsync(client, key, tool, arguments)).Text);
    }

    [Fact]
    public async Task Every_figure_is_the_one_the_apps_own_page_is_given()
    {
        using var host = new TestHost();
        var h = await ArrangeAsync(host);
        var (key, _) = await TurnOnAsync((await AdminAsync(host)).Client, payees: true);
        var client = Outside(host);
        async Task<JsonNode> Page(string url) => JsonNode.Parse((await h.Api.Get(url)).GetRawText())!;
        static void Same(JsonNode page, JsonNode given, params string[] names)
        {
            foreach (var name in names) Assert.True(JsonNode.DeepEquals(page[name], given[name]), $"{name}: {page[name]} and {given[name]}");
        }

        var month = await Page($"/api/budget/{Month}");
        var budget = await ReadAsync(client, key, "get_budget", new { month = Month });
        Same(month, budget, "month", "unallocatedCents", "incomeCents", "cashOverspentCents", "uncategorisedCents");
        Assert.Equal((long)month["fund"]!["underfundedCents"]!, (long)budget["underfundedCents"]!);
        var pageGroups = month["groups"]!.AsArray();
        Assert.Equal(pageGroups.Select(g => (string)g!["name"]!), budget["groups"]!.AsArray().Select(g => (string)g!["name"]!));
        for (var g = 0; g < pageGroups.Count; g++)
        {
            Same(pageGroups[g]!["totals"]!, budget["groups"]![g]!, "allocatedCents", "activityCents", "availableCents", "underfundedCents");
            var categories = pageGroups[g]!["categories"]!.AsArray();
            for (var c = 0; c < categories.Count; c++)
            {
                var given = budget["groups"]![g]!["categories"]![c]!;
                Same(categories[c]!, given, "id", "name");
                Same(categories[c]!["figures"]!, given, "allocatedCents", "activityCents", "availableCents", "underfundedCents", "status");
                Assert.Equal((long)categories[c]!["figures"]!["monthNeededCents"]!, (long)given["neededCents"]!);
                Assert.Null(given["snoozedCents"]);
            }
        }

        // A category snoozed for the month says what it would be underfunded by (4.47).
        var leaf = pageGroups.SelectMany(g => g!["categories"]!.AsArray()).First(c => c!["items"]!.AsArray().Count == 0 && (string)c["kind"]! == "normal" && !(bool)c["isHidden"]!)!;
        var id = (string)leaf["id"]!;
        await h.Api.Ok(h.Api.Put($"/api/categories/{id}/need", new { kind = "monthly", amountCents = 90_000_000 }));
        await h.Api.Ok(h.Api.Put($"/api/budget/{Month}/categories/{id}/snooze", new { snoozed = true }));
        var figures = (await Page($"/api/budget/{Month}"))["groups"]!.AsArray().SelectMany(g => g!["categories"]!.AsArray()).Single(c => (string)c!["id"]! == id)!["figures"]!;
        var told = (await ReadAsync(client, key, "get_budget", new { month = Month }))["groups"]!.AsArray().SelectMany(g => g!["categories"]!.AsArray()).Single(c => (string)c!["id"]! == id)!;
        Assert.True((long)figures["snoozedCents"]! > 0);
        Same(figures, told, "snoozedCents", "underfundedCents");

        var accounts = (await Page("/api/accounts")).AsArray();
        var listed = (await ReadAsync(client, key, "list_accounts"))["accounts"]!.AsArray();
        Assert.Equal(accounts.Count, listed.Count);
        for (var i = 0; i < accounts.Count; i++)
        {
            Same(accounts[i]!, listed[i]!, "id", "name", "group", "balanceCents", "clearedBalanceCents");
            Assert.Equal((bool)accounts[i]!["isClosed"]!, (bool?)listed[i]!["closed"] == true);
        }

        var rows = await Page($"/api/transactions?category={h.Food}");
        var searched = await ReadAsync(client, key, "search_transactions", new { category = h.Food });
        Same(rows, searched, "totalCount", "outCents", "inCents");
        Assert.Equal(rows["transactions"]!.AsArray().Select(t => ((string)t!["date"]!, (long)t["amountCents"]!)),
            searched["transactions"]!.AsArray().Select(t => ((string)t!["date"]!, (long)t["amountCents"]!)));
        var transfer = (await ReadAsync(client, key, "search_transactions", new { accountId = h.Cash }))["transactions"]!.AsArray().Single(t => t!["transferWith"] is not null)!;
        Assert.Equal("Card", (string?)transfer["transferWith"]);

        const string range = "range=custom&from=2026-11-01&to=2026-11-30";
        object dates = new { range = "custom", from = "2026-11-01", to = "2026-11-30" };
        var page = await Page($"/api/reports/profit-loss?{range}");
        var given1 = await ReadAsync(client, key, "get_profit_and_loss", dates);
        Same(page, given1, "from", "to", "months");
        Same(page["income"]!, given1["income"]!, "months", "totalCents", "averageCents");
        Same(page["spending"]!, given1["spending"]!, "months", "totalCents", "averageCents");
        Same(page["net"]!, given1["net"]!, "months", "totalCents", "averageCents");
        var spending = await Page($"/api/reports/spending?{range}&focus={h.Food}");
        var given2 = await ReadAsync(client, key, "get_spending", new { range = "custom", from = "2026-11-01", to = "2026-11-30", focus = h.Food });
        Same(spending, given2, "totalCents");
        Assert.Equal(spending["items"]!.AsArray().Select(i => ((string)i!["key"]!, (long)i["totalCents"]!, (long)i["shareBp"]!)),
            given2["items"]!.AsArray().Select(i => ((string)i!["key"]!, (long)i["totalCents"]!, (long)i["shareBasisPoints"]!)));
        Same(spending["focus"]!, given2["focus"]!, "name", "averageCents", "months");
        Assert.Null(given2["focus"]!["transactions"]);
        var worth = await Page($"/api/reports/net-worth?{range}");
        var given3 = await ReadAsync(client, key, "get_net_worth", dates);
        Same(worth, given3, "changeCents");
        Same(worth["opening"]!, given3["opening"]!, "assetsCents", "debtsCents", "netCents");
        Assert.Equal((long)worth["months"]![0]!["netCents"]!, (long)given3["months"]![0]!["netCents"]!);
        var balances = await Page($"/api/reports/balances?{range}&accounts={h.Cash},{h.Card}");
        var given4 = await ReadAsync(client, key, "get_account_balances", new { range = "custom", from = "2026-11-01", to = "2026-11-30", accounts = new[] { h.Cash, h.Card } });
        Assert.True(JsonNode.DeepEquals(balances["combined"]!["points"], given4["combined"]));
        for (var i = 0; i < 2; i++) Same(balances["accounts"]![i]!, given4["accounts"]![i]!, "name", "group", "points");
        // An empty list is no accounts, not every account.
        Assert.Equal(0, (long)(await ReadAsync(client, key, "get_profit_and_loss", new { range = "all", accounts = Array.Empty<Guid>() }))["income"]!["totalCents"]!);
    }

    [Fact]
    public async Task What_is_about_today_is_kept_apart_from_the_month_and_hidden_categories_are_counted_not_listed()
    {
        using var host = new TestHost();
        var h = await ArrangeAsync(host);
        await h.Api.Ok(h.Api.Post($"/api/budget/{Month}/hide", new { categoryId = await h.Api.NewCategory("Boats") }));
        var (key, _) = await TurnOnAsync((await AdminAsync(host)).Client);
        var client = Outside(host);
        string[] month = ["month", "unallocatedCents", "incomeCents", "cashOverspentCents", "uncategorisedCents", "underfundedCents", "groups", "hiddenLeftOut", "asAtToday"];
        JsonNode? today = null;
        foreach (var asked in new[] { "2026-03", Month })
        {
            var budget = await ReadAsync(client, key, "get_budget", new { month = asked });
            Assert.Equal(asked, (string?)budget["month"]);
            Assert.Equal(month, budget.AsObject().Select(p => p.Key));
            Assert.Equal((await h.Api.Get($"/api/budget/{asked}")).GetProperty("daysOfCash").GetRawText() == "null", budget["asAtToday"]!["daysOfCash"] is null);
            if (today is not null) Assert.Equal(today["pays"]!.ToJsonString(), budget["asAtToday"]!["pays"]!.ToJsonString());
            today = budget["asAtToday"]!;
            Assert.Equal(1, (int?)budget["hiddenLeftOut"]);
            Assert.DoesNotContain("\"Boats\"", budget.ToJsonString()); // its group, "Boats group", is still named
        }
        var all = await ReadAsync(client, key, "get_budget", new { month = Month, includeHidden = true });
        Assert.Null(all["hiddenLeftOut"]);
        var boats = all["groups"]!.AsArray().SelectMany(g => g!["categories"]!.AsArray()).Single(c => (string?)c!["name"] == "Boats")!;
        Assert.True((bool)boats["hidden"]!);
        Assert.Equal(("includeHidden must be true or false.", true), await CallAsync(client, key, "get_budget", new { includeHidden = "yes" }));
        // The counts of what waits cover every account whatever the filters, so a filtered search does not give them.
        var search = await ReadAsync(client, key, "search_transactions", new { accountId = h.Card });
        Assert.Null(search["toApproveCount"]);
        Assert.Null(search["toCategoriseCount"]);
    }

    [Fact]
    public void A_budget_is_read_at_most_sixty_times_a_minute_and_each_budget_counts_for_itself()
    {
        var clock = new Seconds();
        var rate = new AssistantRate(clock);
        Guid a = Guid.NewGuid(), b = Guid.NewGuid();
        for (var i = 0; i < AssistantRate.PerMinute; i++) Assert.True(rate.TryTake(a));
        Assert.False(rate.TryTake(a));
        Assert.True(rate.TryTake(b));
        clock.Now += 59;
        Assert.False(rate.TryTake(a));
        clock.Now += 1;
        Assert.True(rate.TryTake(a));
    }

    private sealed class Seconds : TimeProvider
    {
        public long Now { get; set; }
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => Now;
    }

    [Fact]
    public async Task Too_many_reads_in_a_minute_are_refused_in_words()
    {
        using var host = new TestHost();
        var (key, _) = await TurnOnAsync((await AdminAsync(host)).Client);
        var client = Outside(host);
        (string Text, bool IsError) last = default;
        for (var i = 0; i <= AssistantRate.PerMinute && !last.IsError; i++) last = await CallAsync(client, key, "list_accounts");
        Assert.Equal((AssistantRate.Words, true), last);
        Assert.Equal(System.Net.HttpStatusCode.OK, (await OlderAsync(client, key, "tools/list")).StatusCode);
    }

    [Fact]
    public async Task No_tool_changes_a_row()
    {
        using var host = new TestHost();
        var h = await ArrangeAsync(host);
        await IsolationSweepTests.ArrangeAsync(h.Api, host);
        var (key, _) = await TurnOnAsync((await AdminAsync(host)).Client, payees: true);
        var client = Outside(host);
        var before = await ViewOnlyTests.RowsAsync(host);
        foreach (var (tool, arguments) in Reads(h)) Assert.False((await CallAsync(client, key, tool, arguments)).IsError);
        await ReadAsync(client, key, "search_transactions", new { search = Shop, payeeId = h.ShopId });
        await ReadAsync(client, key, "get_spending", new { by = "payee" });
        Assert.Equal(before, await ViewOnlyTests.RowsAsync(host));
    }

    [Fact]
    public async Task A_key_reads_only_its_own_budget_whatever_ids_it_sends()
    {
        using var host = new TestHost();
        var a = new TestApi(host.CreateClient());
        var world = await IsolationSweepTests.ArrangeAsync(a, host);
        var (_, admin) = await AdminAsync(host);
        var other = await BudgetKit.CreateBudgetAsync(admin, "Beta");
        var (key, _) = await TurnOnAsync(admin, payees: true, budgetId: other);
        var client = Outside(host);

        foreach (var tool in AssistantTools.Names)
        {
            var (text, isError) = await CallAsync(client, key, tool, tool.StartsWith("get_", StringComparison.Ordinal) && tool != "get_budget" ? new { range = "all" } : new { });
            Assert.False(isError, text);
            Assert.DoesNotContain("Alpha", text);
            foreach (var id in world.All) Assert.DoesNotContain(id.ToString(), text);
        }
        Guid unknown = Guid.NewGuid();
        foreach (var (tool, with) in new (string, Func<Guid, object>)[]
        {
            ("search_transactions", id => new { accountId = id }), ("search_transactions", id => new { category = id }), ("search_transactions", id => new { payeeId = id }),
            ("get_profit_and_loss", id => new { accounts = new[] { id } }), ("get_net_worth", id => new { accounts = new[] { id } }),
            ("get_spending", id => new { accounts = new[] { id } }), ("get_account_balances", id => new { accounts = new[] { id } }),
        })
        {
            var id = with(Guid.Empty).ToString()!.Contains("category") ? world.Category : with(Guid.Empty).ToString()!.Contains("payee") ? world.Payee : world.Cash;
            var foreign = await CallAsync(client, key, tool, with(id));
            Assert.True(foreign.IsError, foreign.Text);
            Assert.Equal((await CallAsync(client, key, tool, with(unknown))).Text.Replace(unknown.ToString(), "<id>"), foreign.Text.Replace(id.ToString(), "<id>"));
        }
    }

    [Fact]
    public async Task A_refusal_is_an_answer_in_the_apps_own_words()
    {
        using var host = new TestHost();
        var h = await ArrangeAsync(host);
        var (key, _) = await TurnOnAsync((await AdminAsync(host)).Client);
        var client = Outside(host);
        async Task RefusedAsync(string tool, object arguments, string words) => Assert.Equal((words, true), await CallAsync(client, key, tool, arguments));

        await RefusedAsync("get_budget", new { month = "November" }, "'November' is not a month written yyyy-MM.");
        await RefusedAsync("get_budget", new { month = 11 }, "month must be text.");
        await RefusedAsync("list_accounts", new { everything = true }, "This takes no arguments.");
        await RefusedAsync("search_transactions", new { accountId = h.Closed }, "That account is closed, so its transactions aren't listed here. The reports include it.");
        foreach (object limit in new object[] { 0, 201, 1.5, "50" }) await RefusedAsync("search_transactions", new { limit }, "limit must be a whole number from 1 to 200.");
        await RefusedAsync("search_transactions", new { offset = -1 }, "offset must be a whole number, 0 or more.");
        await RefusedAsync("search_transactions", new { from = "2026-12-01", to = "2026-11-01" }, "from must be on or before to.");
        await RefusedAsync("get_net_worth", new { range = "custom" }, "A custom range needs both from and to.");
        await RefusedAsync("get_net_worth", new { accounts = "all" }, "accounts must be a list of ids.");
        await RefusedAsync("get_net_worth", new { accounts = new[] { "" } }, "accounts must be a list of ids.");
        // A null is an argument left out, as assistants send them.
        Assert.Equal((await ReadAsync(client, key, "search_transactions")).ToJsonString(),
            (await ReadAsync(client, key, "search_transactions", new { from = (string?)null, limit = (int?)null })).ToJsonString());
    }

    [Fact]
    public async Task An_answer_too_long_to_show_is_refused_with_what_to_narrow_and_pages_reach_every_row()
    {
        using var host = new TestHost();
        var api = new TestApi(host.CreateClient());
        var cash = await api.CreateAccount("Everyday");
        var food = await api.Spending();
        var note = new string('n', 400);
        await api.Ingest(cash, Enumerable.Range(0, 260).Select(i => (object)new
        {
            importId = $"row-{i}", date = new DateOnly(2026, 1, 1).AddDays(i).ToString("yyyy-MM-dd"), amountCents = -100 - i, payeeName = "Long", memo = note,
        }).ToArray());
        Assert.NotEqual(Guid.Empty, food);
        var (key, _) = await TurnOnAsync((await AdminAsync(host)).Client, payees: true);
        var client = Outside(host);
        Assert.Equal(("That is too much to read at once. Ask for fewer with limit, or a shorter range of dates.", true),
            await CallAsync(client, key, "search_transactions", new { limit = 200 }));

        var seen = new HashSet<long>();
        for (int? offset = 0; offset is not null;)
        {
            var page = await ReadAsync(client, key, "search_transactions", new { offset });
            Assert.Equal(260, (int)page["totalCount"]!);
            foreach (var row in page["transactions"]!.AsArray()) Assert.True(seen.Add((long)row!["amountCents"]!));
            Assert.True(page["transactions"]!.AsArray().Count <= AssistantTools.DefaultRows);
            offset = (int?)page["nextOffset"];
        }
        Assert.Equal(260, seen.Count);
    }
}
