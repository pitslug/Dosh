using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Budgeting.Api.Tests.Budgets;
using Budgeting.Api.Tests.Ingest;

namespace Budgeting.Api.Tests.Transactions;

/// <summary>
/// The All accounts read (<c>GET /transactions</c>, docs/SPEC.md 4.4): every open account's rows in one list, with filters,
/// paging and totals over everything the filters match. The list is budget-wide, so every test works in a budget of its
/// own; otherwise other tests' rows would land in its totals. All names and figures are invented.
/// </summary>
public class AllAccountsTests(TestHost host) : IClassFixture<TestHost>
{
    private readonly TestApi _admin = new(host.CreateClient());

    private static readonly object Loan = new { rateBasisPoints = 600, repaymentCents = 150000, frequency = "monthly", nextDue = "2026-12-01" };

    private async Task<TestApi> NewBudget() => _admin.ForBudget(await BudgetKit.CreateBudgetAsync(_admin.Client, BudgetKit.Name("All accounts")));

    private static async Task<JsonElement> List(TestApi api, string query = "") => await api.Get("/api/transactions" + query);

    private static List<Guid> Ids(JsonElement list) => list.GetProperty("transactions").EnumerateArray().Select(t => t.Id()).ToList();

    private static async Task<Guid> Add(TestApi api, Guid account, string date, long cents, Guid? categoryId = null, string? payeeName = null,
        string memo = "", bool cleared = false) =>
        (await api.CreateTransaction(new { accountId = account, date, amountCents = cents, categoryId, payeeName, memo, cleared })).Id();

    private static async Task<Guid> Imported(TestApi api, Guid account, string importId, string date, long cents, string payeeName) =>
        (await api.Ingest(account, new { importId, date, amountCents = cents, payeeName })).GetProperty("results")[0].GetProperty("transactionId").GetGuid();

    private static async Task<string> RefusalCode(HttpResponseMessage response, HttpStatusCode status)
    {
        await TestApi.Problem(response, status);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        return body["code"]!.GetValue<string>();
    }

    [Fact]
    public async Task Lists_every_open_accounts_rows_newest_first_and_leaves_out_closed_accounts()
    {
        var api = await NewBudget();
        var food = await api.NewCategory("Pantry");
        var cash = await api.CreateAccount("Daily Cash", openingCents: 50000, asAt: "2026-11-01");
        var card = await api.CreateAccount("Blue Card", group: "credit");
        var loan = await api.CreateAccount("Home Loan", group: "loan", openingCents: -1000000, asAt: "2026-11-02", loan: Loan);
        var house = await api.CreateAccount("Flat", group: "tracking", openingCents: 4000000, trackingKind: "property");
        var old = await api.CreateAccount("Old Jar");

        var onCard = await Add(api, card, "2026-11-12", -3000, food, "Market Hall");
        var earlier = await Add(api, cash, "2026-11-08", -1200, food, "Bakery Row");
        var sameDayFirst = await Add(api, cash, "2026-11-10", -500, food, "Corner Deli");
        var sameDaySecond = await Add(api, cash, "2026-11-10", -700, food, "Corner Deli");
        var toHouse = (await api.CreateTransaction(new { accountId = cash, date = "2026-11-15", amountCents = -2000, transferAccountId = house, categoryId = food })).Id();
        var houseLeg = (await api.Transactions(house)).EnumerateArray().Single().Id();
        var cashStart = (await api.Transactions(cash)).EnumerateArray().Single(t => t.GetProperty("isStartingBalance").GetBoolean()).Id();
        var loanStart = (await api.Transactions(loan)).EnumerateArray().Single().Id();
        await Add(api, old, "2026-11-20", 0, food, "Gone Shop");
        await api.Ok(api.Post($"/api/accounts/{old}/close", null));

        var list = await List(api);

        // Newest first; on one day the one entered later first (a transfer's two legs are entered together). The closed
        // account's row is not there.
        var ids = Ids(list);
        Assert.Equal(new[] { toHouse, houseLeg }.Order(), ids.Take(2).Order());
        Assert.Equal([onCard, sameDaySecond, sameDayFirst, earlier, loanStart, cashStart], ids.Skip(2));
        Assert.Null(list.GetProperty("nextOffset").GetString());

        // A row reads as it does in its account's register, less the running total, plus its account's name.
        foreach (var row in list.GetProperty("transactions").EnumerateArray())
        {
            var accountId = row.GetProperty("accountId").GetGuid();
            var inRegister = JsonNode.Parse((await api.Transaction(accountId, row.Id())).GetRawText())!.AsObject();
            inRegister.Remove("runningBalanceCents");
            inRegister.Remove("undoStepId"); // a write's answer only; always null in a list
            var here = JsonNode.Parse(row.GetRawText())!.AsObject();
            Assert.False(here.ContainsKey("runningBalanceCents"));
            Assert.Equal((await api.Account(accountId)).Str("name"), here["accountName"]!.GetValue<string>());
            here.Remove("accountName");
            Assert.Equal(inRegister.ToJsonString(), here.ToJsonString());
        }
    }

    [Fact]
    public async Task Another_budgets_rows_never_appear()
    {
        var api = await NewBudget();
        var other = await NewBudget();
        var mine = await Add(api, await api.CreateAccount("Mine Cash"), "2026-11-05", -100, await api.Spending(), "Mine Shop");
        await Add(other, await other.CreateAccount("Theirs Cash"), "2026-11-05", -100, await other.Spending(), "Theirs Shop");

        var list = await List(api);

        Assert.Equal([mine], Ids(list));
        Assert.Equal(1, list.GetProperty("totalCount").GetInt32());
    }

    [Fact]
    public async Task The_category_filter_matches_a_rows_category_a_split_line_and_a_payments_cash_leg()
    {
        var api = await NewBudget();
        var swim = await api.NewCategory("Swimming");
        var house = await api.NewCategory("Household");
        var cash = await api.CreateAccount("Filter Cash", openingCents: 100000);
        var card = await api.CreateAccount("Filter Card", group: "credit");
        var plain = await Add(api, cash, "2026-11-05", -2500, swim, "Aquatic Centre");
        await Add(api, cash, "2026-11-06", -4000, house, "Hardware Barn");
        var split = (await api.CreateTransaction(new
        {
            accountId = cash, date = "2026-11-07", amountCents = -5000, payeeName = "Sports Store",
            splits = new[] { new { categoryId = swim, amountCents = -1500 }, new { categoryId = house, amountCents = -3500 } },
        })).Id();
        var onCard = await Add(api, card, "2026-11-08", -1000, swim, "Pool Kiosk");
        var payment = (await api.CreateTransaction(new { accountId = cash, date = "2026-11-09", amountCents = -6000, transferAccountId = card })).Id();
        var paymentCategory = (await api.Account(card)).GetProperty("paymentCategoryId").GetGuid();

        var list = await List(api, $"?category={swim}");

        Assert.Equal([onCard, split, plain], Ids(list));
        // A split counts only its lines in the category: 2500 + 1500 + 1000 out.
        Assert.Equal(3, list.GetProperty("totalCount").GetInt32());
        Assert.Equal(5000, list.Cents("outCents"));
        Assert.Equal(0, list.Cents("inCents"));

        // The card payment's category is matched once, on its cash leg.
        Assert.Equal([payment], Ids(await List(api, $"?category={paymentCategory}")));
    }

    [Fact]
    public async Task No_category_and_needs_attention_use_the_servers_flags()
    {
        var api = await NewBudget();
        var food = await api.NewCategory("Groceries");
        var cash = await api.CreateAccount("Flag Cash", openingCents: 100000);
        var loan = await api.CreateAccount("Flag Loan", group: "loan", openingCents: -500000, loan: Loan);
        var tracking = await api.CreateAccount("Flag Car", group: "tracking", openingCents: 900000, trackingKind: "other");
        var waiting = await Imported(api, cash, "flag-1", "2026-11-10", -1500, "Fresh Grocer");
        await api.Ok(api.Patch($"/api/transactions/{waiting}", new { categoryId = food }));
        var bare = await Imported(api, cash, "flag-2", "2026-11-11", -900, "Odd Shop");
        await Add(api, cash, "2026-11-12", -800, food, "Fine Shop", cleared: true);
        var repay = (await api.CreateTransaction(new { accountId = cash, date = "2026-11-13", amountCents = -30000, transferAccountId = loan, categoryId = food })).Id();
        await Imported(api, loan, "flag-3", "2026-11-14", -2000, "Loan Fee");
        // A tracking leg waiting for approval, as only the importer writes one: it never counts.
        await ImportKit.AddAsync(host.Services,
            ImportKit.Transfer(cash, "flag-4", tracking, "flag-4-other", -5000, categoryId: food, otherNeedsApproval: true), budgetId: api.BudgetId);

        // Every flagged row, read from the per-account registers.
        var flagged = new List<Guid>();
        var uncategorised = new List<Guid>();
        foreach (var id in new[] { cash, loan, tracking })
            foreach (var row in (await api.Transactions(id)).EnumerateArray())
            {
                if (row.GetProperty("needsAttention").GetBoolean()) flagged.Add(row.Id());
                if (row.GetProperty("needsCategory").GetBoolean()) uncategorised.Add(row.Id());
            }
        Assert.Contains(bare, uncategorised);
        Assert.DoesNotContain(repay, flagged);

        var attention = await List(api, "?attention=true");
        Assert.Equal(flagged.Order(), Ids(attention).Order());
        var none = await List(api, "?category=none");
        Assert.Equal(uncategorised.Order(), Ids(none).Order());

        // The banner's counts are over every open account, whatever the filters.
        var narrowed = await List(api, $"?accountId={loan}&limit=1");
        Assert.Equal(3, narrowed.GetProperty("toApproveCount").GetInt32()); // waiting, bare, the loan fee; the tracking leg never counts
        Assert.Equal(uncategorised.Count, narrowed.GetProperty("toCategoriseCount").GetInt32());
    }

    [Fact]
    public async Task Payee_account_dates_and_search_narrow_together()
    {
        var api = await NewBudget();
        var food = await api.NewCategory("Takeaway");
        var group = await api.CreateGroup("Leisure");
        var hobby = await api.CreateCategory(group, "Pottery");
        var cash = await api.CreateAccount("Search Cash");
        var card = await api.CreateAccount("Search Card", group: "credit");
        var octPizza = await Add(api, cash, "2026-10-30", -2000, food, "Pizza Place");
        var novPizza = await Add(api, cash, "2026-11-03", -2200, food, "Pizza Place", memo: "friday night");
        var cardPizza = await Add(api, card, "2026-11-04", -1800, food, "Pizza Place");
        var clay = await Add(api, card, "2026-11-05", -6000, hobby, "Clay Studio");
        var refund = await Add(api, cash, "2026-11-06", 500, food, "Pizza Place");
        var pizza = (await api.Get("/api/payees?query=pizza")).EnumerateArray().Single().Id();

        Assert.Equal([refund, cardPizza, novPizza, octPizza], Ids(await List(api, $"?payeeId={pizza}")));
        Assert.Equal([refund, novPizza, octPizza], Ids(await List(api, $"?payeeId={pizza}&accountId={cash}")));
        var november = await List(api, $"?payeeId={pizza}&from=2026-11-01&to=2026-11-05");
        Assert.Equal([cardPizza, novPizza], Ids(november));
        Assert.Equal(4000, november.Cents("outCents"));

        // Search covers the payee, the memo, the account's name, and the category's name with its group.
        Assert.Equal([novPizza], Ids(await List(api, "?search=FRIDAY")));
        Assert.Equal([clay, cardPizza], Ids(await List(api, "?search=search card")));
        Assert.Equal([clay], Ids(await List(api, "?search=leisure: pot")));
        Assert.Equal([clay], Ids(await List(api, "?search=clay")));
        var refunds = await List(api, "?search=pizza&from=2026-11-06");
        Assert.Equal([refund], Ids(refunds));
        Assert.Equal((0, 500), (refunds.Cents("outCents"), refunds.Cents("inCents")));
    }

    [Fact]
    public async Task Pages_follow_the_order_and_the_totals_cover_every_page()
    {
        var api = await NewBudget();
        var cash = await api.CreateAccount("Paging Cash");
        var spending = await api.Spending();
        var ids = new List<Guid>();
        for (var day = 1; day <= 5; day++) ids.Add(await Add(api, cash, $"2026-11-{day:00}", -100 * day, spending, "Paging Shop"));
        var newest = ids.AsEnumerable().Reverse().ToArray();

        var first = await List(api, "?limit=2");
        Assert.Equal(newest[..2], Ids(first));
        Assert.Equal(2, first.GetProperty("nextOffset").GetInt32());
        Assert.Equal(5, first.GetProperty("totalCount").GetInt32());
        Assert.Equal(1500, first.Cents("outCents"));

        var second = await List(api, "?limit=2&offset=2");
        Assert.Equal(newest[2..4], Ids(second));
        Assert.Equal(4, second.GetProperty("nextOffset").GetInt32());

        var last = await List(api, "?limit=2&offset=4");
        Assert.Equal(newest[4..], Ids(last));
        Assert.Equal(JsonValueKind.Null, last.GetProperty("nextOffset").ValueKind);

        Assert.Empty(Ids(await List(api, "?offset=10")));
    }

    [Theory]
    [InlineData("?from=2026-13-01")]
    [InlineData("?to=yesterday")]
    [InlineData("?from=1899-12-31")]
    [InlineData("?to=3000-01-01")]
    [InlineData("?from=2026-11-10&to=2026-11-09")]
    [InlineData("?category=None")]
    [InlineData("?category=0")]
    [InlineData("?accountId=not-an-id")]
    [InlineData("?payeeId=1")]
    [InlineData("?attention=1")]
    [InlineData("?attention=yes")]
    [InlineData("?limit=0")]
    [InlineData("?limit=501")]
    [InlineData("?limit=ten")]
    [InlineData("?offset=-1")]
    public async Task A_filter_it_cannot_read_is_refused(string query)
    {
        var api = await NewBudget();
        Assert.Equal("bad_query", await RefusalCode(await api.GetResponse("/api/transactions" + query), HttpStatusCode.BadRequest));
    }

    [Fact]
    public async Task A_search_longer_than_a_name_is_refused()
    {
        var api = await NewBudget();
        var response = await api.GetResponse("/api/transactions?search=" + new string('a', 201));
        Assert.Equal("bad_query", await RefusalCode(response, HttpStatusCode.BadRequest));
    }

    [Fact]
    public async Task An_id_from_another_budget_answers_as_an_unknown_one()
    {
        var api = await NewBudget();
        var other = await NewBudget();
        var theirAccount = await other.CreateAccount("Their Cash");
        var theirCategory = await other.NewCategory("Their Food");
        await Add(other, theirAccount, "2026-11-05", -100, theirCategory, "Their Shop");
        var theirPayee = (await other.Get("/api/payees?query=their")).EnumerateArray().Single().Id();

        foreach (var (name, foreign) in new[] { ("accountId", theirAccount), ("category", theirCategory), ("payeeId", theirPayee) })
        {
            var withForeign = await api.GetResponse($"/api/transactions?{name}={foreign}");
            var withUnknown = await api.GetResponse($"/api/transactions?{name}={Guid.NewGuid()}");
            Assert.Equal(HttpStatusCode.NotFound, withForeign.StatusCode);
            Assert.Equal(await BudgetKit.RefusalAsync(withUnknown), await BudgetKit.RefusalAsync(withForeign));
            Assert.Contains("filter_not_found", await BudgetKit.RefusalAsync(withForeign));
        }
    }

    [Fact]
    public async Task A_closed_account_as_the_filter_shows_nothing()
    {
        var api = await NewBudget();
        var old = await api.CreateAccount("Closed Tin");
        await Add(api, old, "2026-11-05", 0, await api.Spending(), "Tin Shop");
        await api.Ok(api.Post($"/api/accounts/{old}/close", null));

        var list = await List(api, $"?accountId={old}");

        Assert.Empty(Ids(list));
        Assert.Equal(0, list.GetProperty("totalCount").GetInt32());
    }

    [Fact]
    public async Task One_bulk_call_sets_the_category_on_rows_of_several_accounts_reconciled_ones_included()
    {
        var api = await NewBudget();
        var household = await api.NewCategory("Household bits");
        var kids = await api.NewCategory("Kids sport");
        var cash = await api.CreateAccount("Bulk Everyday");
        var card = await api.CreateAccount("Bulk Card", group: "credit");
        var onCash = await Add(api, cash, "2026-11-05", -2500, household, "Swim School", cleared: true);
        var onCard = await Add(api, card, "2026-11-06", -2500, household, "Swim School");
        await api.Ok(api.Post($"/api/accounts/{cash}/reconcile", new { bankBalanceCents = -2500, addBalancingTransaction = false }));
        Assert.Equal("reconciled", (await api.Transaction(cash, onCash)).Str("state"));

        var result = await api.Ok(api.Post("/api/transactions/bulk", new { ids = new[] { onCash, onCard }, action = "setCategory", categoryId = kids }));

        Assert.Equal(2, result.GetProperty("changed").GetInt32());
        Assert.Equal(0, result.GetProperty("skippedReconciled").GetInt32());
        var step = result.GetProperty("undoStepId").GetGuid();
        Assert.Equal([onCard, onCash], Ids(await List(api, $"?category={kids}")));

        // One undo step puts both back.
        await api.Ok(api.Post($"/api/undo-steps/{step}/undo", null));
        Assert.Empty(Ids(await List(api, $"?category={kids}")));
        Assert.Equal([onCard, onCash], Ids(await List(api, $"?category={household}")));
    }
}
