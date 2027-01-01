using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Budgeting.Api.Tests.Budgets;

/// <summary>
/// Every budget-data endpoint, reached through another budget's route, behaves as if the first budget's rows did not
/// exist (docs/SPEC.md 4.10). The cases are keyed by method and route; the test fails if an endpoint has no case.
/// </summary>
public class IsolationSweepTests
{
    internal enum Shape { IdInPath, List, Neither }

    /// <summary>
    /// <see cref="Path"/> is the route after <c>/api/budgets/{budgetId}</c> with <c>{id}</c> for the id and
    /// <c>{month}</c> for the month; <see cref="Target"/> picks budget A's row to aim at.
    /// </summary>
    internal sealed record Case(Shape Shape, string? Path = null, Func<World, Guid>? Target = null, object? Body = null, string? Why = null);

    internal sealed record World(Guid Cash, Guid Tracking, Guid Valuation, Guid Group, Guid Category, Guid BillCategory, Guid Transaction, Guid Bill,
        Guid Payee, Guid OtherName, Guid UndoStep, Guid Connection, Guid Rule, Guid Loan, Guid Scenario)
    {
        public IEnumerable<Guid> All => [Cash, Tracking, Valuation, Group, Category, BillCategory, Transaction, Bill, Payee, OtherName, UndoStep, Connection, Rule, Loan, Scenario];
    }

    private const string Month = "2026-11";
    internal const string Prefix = "/api/budgets/{budgetId}";

    private static readonly object Batch = new { source = "sweep", transactions = new[] { new { importId = "sweep-1", date = "2026-11-10", amountCents = -100 } } };

    internal static readonly Dictionary<string, Case> Cases = new()
    {
        ["GET /accounts"] = new(Shape.List, "/accounts"),
        ["GET /assistant"] = new(Shape.List, "/assistant"),
        ["POST /assistant/key"] = new(Shape.Neither, Why: "Makes the current budget's one key; replaces is compared with that key alone (AssistantKeyTests)."),
        ["PUT /assistant/payees"] = new(Shape.Neither, Why: "Changes the current budget's one key; keyId is compared with that key alone (AssistantKeyTests)."),
        ["PUT /assistant/changes"] = new(Shape.Neither, Why: "Changes the current budget's one key; keyId is compared with that key alone (AssistantChangesPermissionTests)."),
        ["DELETE /assistant"] = new(Shape.Neither, Why: "Removes the current budget's one key and names no id; another budget's stays (AssistantKeyTests)."),
        ["POST /bank-feed/connect"] = new(Shape.Neither, Why: "Starts an attempt in the current budget; returnTo must name the current budget (BankFeedConnectTests)."),
        ["GET /bank-feed/callback"] = new(Shape.Neither, Why: "Finds its attempt through the budget filter by the state; another budget's state is refused (BankFeedCallbackTests)."),
        ["GET /bank-feed/consent-return/{handle}"] = new(Shape.Neither, Why: "Finds its connection through the budget filter by the handle, not an id; an unknown handle is declined (BankFeedConsentReturnTests)."),
        ["GET /bank-feed/connections"] = new(Shape.List, "/bank-feed/connections"),
        ["DELETE /bank-feed/connections/{id:guid}"] = new(Shape.IdInPath, "/bank-feed/connections/{id}", w => w.Connection),
        ["POST /bank-feed/bank-accounts"] = new(Shape.List, "/bank-feed/bank-accounts"),
        ["PUT /accounts/{id:guid}/bank-link"] = new(Shape.IdInPath, "/accounts/{id}/bank-link", w => w.Cash,
            new { connectionId = Guid.Parse("00000000-0000-0000-0000-00000000abcf"), bankAccountId = "acct-sweep", startDate = "2026-11-01" }),
        ["PATCH /accounts/{id:guid}/bank-link"] = new(Shape.IdInPath, "/accounts/{id}/bank-link", w => w.Cash, new { startDate = "2026-10-01" }),
        ["DELETE /accounts/{id:guid}/bank-link"] = new(Shape.IdInPath, "/accounts/{id}/bank-link", w => w.Cash),
        ["POST /accounts/{id:guid}/bank-link/loan"] = new(Shape.IdInPath, "/accounts/{id}/bank-link/loan", w => w.Cash),
        ["GET /accounts/{id:guid}/loan-simulator/start"] = new(Shape.IdInPath, "/accounts/{id}/loan-simulator/start", w => w.Loan),
        ["POST /loan-simulator/run"] = new(Shape.Neither, Why: "Works out a projection from the body and reads no data."),
        ["GET /loan-scenarios"] = new(Shape.List, "/loan-scenarios"),
        ["POST /loan-scenarios"] = new(Shape.Neither, Why: "Creates in the current budget; accountId is checked in LoanScenarioTests (another budget's loan answers as an unknown one)."),
        ["GET /loan-scenarios/{id:guid}"] = new(Shape.IdInPath, "/loan-scenarios/{id}", w => w.Scenario),
        ["PUT /loan-scenarios/{id:guid}"] = new(Shape.IdInPath, "/loan-scenarios/{id}", w => w.Scenario,
            new { name = "Renamed", revision = 0, inputs = new { balanceCents = 100000, rateBasisPoints = 500, frequency = "monthly", startDate = "2026-11-01", termMonths = 12 } }),
        ["DELETE /loan-scenarios/{id:guid}"] = new(Shape.IdInPath, "/loan-scenarios/{id}", w => w.Scenario),
        ["GET /accounts/{id:guid}/loan-rates"] = new(Shape.IdInPath, "/accounts/{id}/loan-rates", w => w.Cash),
        ["POST /accounts/{id:guid}/loan-rates"] = new(Shape.IdInPath, "/accounts/{id}/loan-rates", w => w.Cash, new { fromDate = "2026-11-01", rateBasisPoints = 500 }),
        ["DELETE /accounts/{id:guid}/loan-rates/{rateId:guid}"] = new(Shape.IdInPath, "/accounts/{id}/loan-rates/00000000-0000-0000-0000-00000000abcf", w => w.Cash),
        ["POST /accounts"] = new(Shape.Neither, Why: "Creates in the current budget; loan.offsetAccountId is checked in CrossBudgetBodyTests."),
        ["PUT /accounts/order"] = new(Shape.Neither, Why: "Orders only the current budget's accounts; another budget's id is extra and answers 409 with nothing saved (AccountOrderTests)."),
        ["PATCH /accounts/{id:guid}"] = new(Shape.IdInPath, "/accounts/{id}", w => w.Cash, new { name = "Renamed" }),
        ["POST /accounts/{id:guid}/close"] = new(Shape.IdInPath, "/accounts/{id}/close", w => w.Cash),
        ["POST /accounts/{id:guid}/reopen"] = new(Shape.IdInPath, "/accounts/{id}/reopen", w => w.Cash),
        ["POST /accounts/{id:guid}/bank-link/sync"] = new(Shape.IdInPath, "/accounts/{id}/bank-link/sync", w => w.Cash),
        ["POST /accounts/{id:guid}/reconcile"] =new(Shape.IdInPath, "/accounts/{id}/reconcile", w => w.Cash, new { bankBalanceCents = 0 }),
        // The account is found through the budget filter before the multipart body is read, so no body is needed.
        ["POST /accounts/{id:guid}/file-import/preview"] = new(Shape.IdInPath, "/accounts/{id}/file-import/preview", w => w.Cash),
        ["POST /accounts/{id:guid}/file-import"] = new(Shape.IdInPath, "/accounts/{id}/file-import", w => w.Cash),
        ["GET /accounts/{id:guid}/transactions"] = new(Shape.IdInPath, "/accounts/{id}/transactions", w => w.Cash),
        ["GET /accounts/{id:guid}/valuations"] = new(Shape.IdInPath, "/accounts/{id}/valuations", w => w.Tracking),
        ["POST /accounts/{id:guid}/valuations"] = new(Shape.IdInPath, "/accounts/{id}/valuations", w => w.Tracking, new { date = "2026-11-02", amountCents = 1 }),
        ["PATCH /valuations/{id:guid}"] = new(Shape.IdInPath, "/valuations/{id}", w => w.Valuation, new { amountCents = 1 }),
        ["DELETE /valuations/{id:guid}"] = new(Shape.IdInPath, "/valuations/{id}", w => w.Valuation),
        ["GET /budget/{month}"] = new(Shape.List, "/budget/{month}"),
        ["PUT /budget/{month}/categories/{id:guid}"] = new(Shape.IdInPath, "/budget/{month}/categories/{id}", w => w.Category, new { allocatedCents = 0 }),
        ["PUT /budget/{month}/categories/{id:guid}/snooze"] = new(Shape.IdInPath, "/budget/{month}/categories/{id}/snooze", w => w.Category, new { snoozed = true }),
        ["POST /budget/{month}/fund-underfunded"] = new(Shape.Neither, Why: "Funds the current budget only; categoryIds is checked in CrossBudgetBodyTests."),
        ["POST /budget/{month}/moves"] = new(Shape.Neither, Why: "Moves within the current budget; fromCategoryId and toCategoryId are checked in CrossBudgetBodyTests."),
        ["POST /budget/{month}/hide"] = new(Shape.Neither, Why: "Hides in the current budget only; categoryId is checked in CrossBudgetBodyTests."),
        ["POST /budget/{month}/hide-group"] = new(Shape.Neither, Why: "Hides in the current budget only; groupId is checked in CrossBudgetBodyTests."),
        ["POST /budget/{month}/fund-period"] = new(Shape.Neither, Why: "Funds the current budget only; categoryId is checked in CrossBudgetBodyTests."),
        ["POST /budget/{month}/fund-until-pay"] = new(Shape.Neither, Why: "Funds the current budget only; fromCategoryId is checked in CrossBudgetBodyTests."),
        ["GET /budget/{month}/runway"] =new(Shape.List, "/budget/{month}/runway"),
        ["GET /budget/{month}/categories/{id:guid}/moves"] = new(Shape.IdInPath, "/budget/{month}/categories/{id}/moves", w => w.Category),
        ["GET /categories/{id:guid}/transactions"] = new(Shape.IdInPath, "/categories/{id}/transactions", w => w.Category),
        ["GET /categories"] = new(Shape.List, "/categories"),
        ["POST /category-groups"] = new(Shape.Neither, Why: "Creates in the current budget and takes no id."),
        ["PATCH /category-groups/{id:guid}"] = new(Shape.IdInPath, "/category-groups/{id}", w => w.Group, new { name = "Renamed" }),
        ["PUT /category-groups/order"] = new(Shape.Neither, Why: "Orders only the current budget's groups; another budget's id is extra and answers 409 with nothing saved (CategoryOrderTests)."),
        ["PUT /categories/order"] = new(Shape.Neither, Why: "Orders only the current budget's categories; another budget's group or category answers 409 with nothing saved (CategoryOrderTests)."),
        ["DELETE /category-groups/{id:guid}"] = new(Shape.IdInPath, "/category-groups/{id}", w => w.Group),
        ["POST /categories"] = new(Shape.Neither, Why: "Creates in the current budget; groupId and parentId are checked in CrossBudgetBodyTests."),
        ["POST /categories/starter"] = new(Shape.Neither, Why: "Adds the suggested list to the current budget and names no id; refused once the budget has a category (StarterCategoriesTests)."),
        ["PATCH /categories/{id:guid}"] = new(Shape.IdInPath, "/categories/{id}", w => w.Category, new { name = "Renamed" }),
        ["DELETE /categories/{id:guid}"] = new(Shape.IdInPath, "/categories/{id}", w => w.Category),
        ["POST /categories/{id:guid}/merge"] = new(Shape.IdInPath, "/categories/{id}/merge", w => w.Category, new { intoId = Guid.Parse("00000000-0000-0000-0000-00000000abce") }),
        ["POST /categories/{id:guid}/merge/preview"] = new(Shape.IdInPath, "/categories/{id}/merge/preview", w => w.Category, new { intoId = Guid.Parse("00000000-0000-0000-0000-00000000abce") }),
        ["GET /categories/{id:guid}/need"] = new(Shape.IdInPath, "/categories/{id}/need", w => w.BillCategory),
        ["PUT /categories/{id:guid}/need"] = new(Shape.IdInPath, "/categories/{id}/need", w => w.BillCategory,
            new { kind = "byDate", amountCents = 100, byDate = new { repeat = "months", nextDue = "2026-12-20", everyMonths = 1 } }),
        ["POST /categories/{id:guid}/need/preview"] = new(Shape.IdInPath, "/categories/{id}/need/preview", w => w.BillCategory,
            new { kind = "byDate", amountCents = 100, byDate = new { repeat = "months", nextDue = "2026-12-20", everyMonths = 1 } }),
        ["POST /import/ynab/plans"] = new(Shape.Neither, Why: "Reads the token's list from the source; reads and writes no budget data."),
        ["POST /import/ynab/preview"] = new(Shape.Neither, Why: "Plans from the current budget's own snapshot and writes nothing; the body carries no ids of budget data."),
        ["POST /import/ynab/apply"] = new(Shape.Neither, Why: "Writes only to the current budget; the body carries no ids of budget data. Another budget untouched: ImportApiTests."),
        ["POST /ingest/accounts/{id:guid}/transactions"] =new(Shape.IdInPath, "/ingest/accounts/{id}/transactions", w => w.Cash, Batch),
        ["GET /payees"] = new(Shape.List, "/payees"),
        ["GET /payees/all"] = new(Shape.List, "/payees/all"),
        ["PATCH /payees/{id:guid}"] = new(Shape.IdInPath, "/payees/{id}", w => w.Payee, new { name = "Renamed" }),
        ["POST /payees/{id:guid}/merge"] = new(Shape.IdInPath, "/payees/{id}/merge", w => w.Payee, new { intoId = Guid.Parse("00000000-0000-0000-0000-00000000abcd") }),
        ["DELETE /payees/{id:guid}"] = new(Shape.IdInPath, "/payees/{id}", w => w.Payee),
        ["POST /payees/delete-unused"] = new(Shape.Neither, Why: "Deletes only the current budget's payees and takes no id; another budget's unused payee stays: PayeeManagementTests."),
        // The payee in the path is budget B's own, so the answer is about the name id alone.
        ["DELETE /payees/{id:guid}/names/{nameId:guid}"] = new(Shape.IdInPath, "/payees/{bPayee}/names/{id}", w => w.OtherName),
        ["POST /payees/{id:guid}/rules"] = new(Shape.IdInPath, "/payees/{id}/rules", w => w.Payee, new { kind = "equals", text = "Sweep Rule" }),
        ["PATCH /payee-rules/{id:guid}"] = new(Shape.IdInPath, "/payee-rules/{id}", w => w.Rule, new { text = "Renamed" }),
        ["DELETE /payee-rules/{id:guid}"] = new(Shape.IdInPath, "/payee-rules/{id}", w => w.Rule),
        ["GET /scheduled-items"] = new(Shape.List, "/scheduled-items"),
        ["GET /reports/profit-loss"] = new(Shape.List, "/reports/profit-loss?range=all"),
        ["GET /reports/net-worth"] = new(Shape.List, "/reports/net-worth?range=all"),
        ["GET /reports/spending"] = new(Shape.List, "/reports/spending?range=all&by=payee"),
        ["GET /reports/balances"] = new(Shape.List, "/reports/balances?range=all"),
        ["POST /scheduled-items"] = new(Shape.Neither, Why: "Creates in the current budget; categoryId and accountId are checked in CrossBudgetBodyTests."),
        ["POST /scheduled-items/preview"] = new(Shape.Neither, Why: "Works out dates from the body and reads no data."),
        ["PATCH /scheduled-items/{id:guid}"] = new(Shape.IdInPath, "/scheduled-items/{id}", w => w.Bill, new { name = "Renamed" }),
        ["DELETE /scheduled-items/{id:guid}"] = new(Shape.IdInPath, "/scheduled-items/{id}", w => w.Bill),
        ["GET /settings"] = new(Shape.Neither, Why: "Reads the current budget's own row; checked below by changing one budget's weekday."),
        ["PUT /settings"] = new(Shape.Neither, Why: "Writes the current budget's own row; checked below by changing one budget's weekday."),
        ["GET /transactions"] = new(Shape.List, "/transactions"),
        ["POST /transactions"] = new(Shape.Neither, Why: "Creates in the current budget; every id in the body is checked in CrossBudgetBodyTests."),
        ["PATCH /transactions/{id:guid}"] = new(Shape.IdInPath, "/transactions/{id}", w => w.Transaction, new { memo = "changed" }),
        ["DELETE /transactions/{id:guid}"] = new(Shape.IdInPath, "/transactions/{id}", w => w.Transaction),
        ["POST /transactions/assistant-checked"] = new(Shape.Neither, Why: "Removes only marks found through the budget filter; another budget's named ids are left (AssistantMarkTests)."),
        ["POST /transactions/merge"] = new(Shape.Neither, Why: "Loads both ids through the budget filter; bankId and typedId are checked in CrossBudgetBodyTests."),
        ["POST /transactions/{id:guid}/unmatch"] = new(Shape.IdInPath, "/transactions/{id}/unmatch", w => w.Transaction),
        ["POST /transactions/bulk"] = new(Shape.Neither, Why: "Acts only on rows found in the current budget; ids and categoryId are checked in CrossBudgetBodyTests."),
        ["POST /transactions/{id:guid}/allocation-moves"] = new(Shape.IdInPath, "/transactions/{id}/allocation-moves", w => w.Transaction, new { memo = "changed" }),
        ["POST /transactions/bulk/allocation-moves"] = new(Shape.Neither, Why: "The bulk write's own code, saving nothing; ids and categoryId are checked in CrossBudgetBodyTests."),
        ["POST /undo-steps/{id}/undo"] = new(Shape.IdInPath, "/undo-steps/{id}/undo", w => w.UndoStep),
        ["POST /undo-steps/{id}/redo"] = new(Shape.IdInPath, "/undo-steps/{id}/redo", w => w.UndoStep),
    };

    [Fact]
    public async Task Every_budget_data_endpoint_through_another_budgets_route_sees_none_of_the_first_budgets_rows()
    {
        using var host = new TestHost();
        var a = new TestApi(host.CreateClient());
        var bId = await BudgetKit.CreateBudgetAsync(a.Client, "Sweep B");
        var b = a.ForBudget(bId);
        var world = await ArrangeAsync(a, host);
        await b.CreateTransaction(new { accountId = await b.CreateAccount("Beta Cash"), date = "2026-11-05", amountCents = -100, payeeName = "Beta Shop", categoryId = await b.Spending() });
        var bPayee = (await b.Get("/api/payees?query=beta")).EnumerateArray().Single().Id();

        // Every endpoint under the budget prefix has a case.
        var endpoints = host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.StartsWith(Prefix, StringComparison.Ordinal) == true)
            .SelectMany(e => e.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods.Select(m => $"{m} {Key(e.RoutePattern.RawText!)}"))
            .ToList();
        var missing = endpoints.Where(e => !Cases.ContainsKey(e)).ToList();
        Assert.True(missing.Count == 0, "Budget-data endpoints with no isolation case: " + string.Join(", ", missing));
        var stale = Cases.Keys.Where(k => !endpoints.Contains(k)).ToList();
        Assert.True(stale.Count == 0, "Cases for endpoints that do not exist: " + string.Join(", ", stale));

        foreach (var (key, c) in Cases)
        {
            var method = new HttpMethod(key.Split(' ')[0]);
            switch (c.Shape)
            {
                case Shape.IdInPath:
                {
                    var path = c.Path!.Replace("{bPayee}", bPayee.ToString());
                    var foreign = await SendAsync(b, method, Fill(path, c.Target!(world)), c.Body);
                    var unknown = await SendAsync(b, method, Fill(path, Guid.NewGuid()), c.Body);
                    var foreignText = await BudgetKit.RefusalAsync(foreign);
                    Assert.True(foreign.StatusCode == HttpStatusCode.NotFound, $"{key}: {foreignText}");
                    Assert.True(foreignText == await BudgetKit.RefusalAsync(unknown), $"{key}: another budget's id and an unknown id answered differently.");
                    break;
                }
                case Shape.List:
                {
                    // Built directly: a case path is always under the budget prefix, and bank-feed is also an instance root.
                    var listed = await a.Client.SendAsync(new HttpRequestMessage(method, $"/api/budgets/{bId}" + c.Path!.Replace("{month}", Month)));
                    var text = await listed.Content.ReadAsStringAsync();
                    Assert.True(listed.StatusCode == HttpStatusCode.OK, $"{key}: {(int)listed.StatusCode} {text}");
                    Assert.DoesNotContain("Alpha", text);
                    foreach (var id in world.All) Assert.DoesNotContain(id.ToString(), text);
                    break;
                }
                case Shape.Neither:
                    Assert.False(string.IsNullOrWhiteSpace(c.Why), $"{key} needs a reason.");
                    break;
            }
        }

        // Settings belong to each budget.
        await b.Ok(b.Put("/api/settings", new { weekCountWeekday = "saturday" }));
        Assert.Equal("friday", (await a.Get("/api/settings")).Str("weekCountWeekday"));
        Assert.Equal("saturday", (await b.Get("/api/settings")).Str("weekCountWeekday"));

        // Nothing aimed at budget A through B's route changed anything in A.
        Assert.Contains((await a.Get("/api/accounts")).EnumerateArray(), x => x.Id() == world.Cash && x.Str("name") == "Alpha Cash" && !x.GetProperty("isClosed").GetBoolean());
        Assert.Contains((await a.Transactions(world.Cash)).EnumerateArray(), t => t.Id() == world.Transaction && t.Str("memo") == "alpha memo");
        Assert.Equal(2, (await a.Transactions(world.Cash)).GetArrayLength()); // the starting balance and the one row: nothing ingested
        Assert.Contains((await a.Get($"/api/accounts/{world.Tracking}/valuations")).GetProperty("valuations").EnumerateArray(), v => v.Id() == world.Valuation);
        Assert.Contains((await a.Get("/api/scheduled-items")).EnumerateArray(), s => s.Id() == world.Bill && s.Str("name") == "Alpha Housing" && s.Cents("amountCents") == 40000);
        var tree = (await a.Get("/api/categories")).EnumerateArray().Single(g => g.Id() == world.Group);
        Assert.Equal("Alpha Group", tree.Str("name"));
        Assert.Contains(tree.GetProperty("categories").EnumerateArray(), x => x.Id() == world.Category && x.Str("name") == "Alpha Food");
        var payee = Assert.Single((await a.Get("/api/payees/all")).EnumerateArray(), p => p.Id() == world.Payee);
        Assert.Equal(("Alpha Store", world.OtherName), (payee.Str("name"), payee.GetProperty("otherNames")[0].Id()));
        var rules = payee.GetProperty("rules").EnumerateArray().ToList();
        Assert.Equal((world.Rule, "Alpha Rule"), (Assert.Single(rules).Id(), rules[0].Str("text")));
        var scenario = await a.Get($"/api/loan-scenarios/{world.Scenario}");
        Assert.Equal(("Alpha Scenario", 0, world.Loan.ToString()), (scenario.Str("name"), scenario.GetProperty("revision").GetInt32(), scenario.Str("accountId")));
    }

    internal static string Key(string rawText)
    {
        var rest = rawText[Prefix.Length..].TrimEnd('/');
        return rest.Length == 0 ? "/" : rest;
    }

    internal static string Fill(string path, Guid id) => path.Replace("{id}", id.ToString()).Replace("{month}", Month);

    private static Task<HttpResponseMessage> SendAsync(TestApi api, HttpMethod method, string path, object? body)
    {
        var request = new HttpRequestMessage(method, $"/api/budgets/{api.BudgetId}" + path);
        if (body is not null) request.Content = JsonContent.Create(body);
        return api.Client.SendAsync(request);
    }

    internal static async Task<World> ArrangeAsync(TestApi a, TestHost host)
    {
        var cash = await a.CreateAccount("Alpha Cash", openingCents: 100000);
        var tracking = await a.CreateAccount("Alpha House", group: "tracking", openingCents: 5000000, trackingKind: "property");
        var valuation = (await a.Ok(a.Post($"/api/accounts/{tracking}/valuations", new { date = "2026-11-03", amountCents = 5100000 }))).Id();
        var group = await a.CreateGroup("Alpha Group");
        var category = await a.CreateCategory(group, "Alpha Food");
        var billCategory = await a.CreateCategory(group, "Alpha Housing");
        var created = await a.CreateTransaction(new
        {
            accountId = cash, date = "2026-11-05", amountCents = -2500, payeeName = "Alpha Shop", categoryId = category, memo = "alpha memo",
        });
        var transaction = created.Id();
        var undoStep = created.GetProperty("undoStepId").GetGuid();
        var bill = (await a.Ok(a.Post("/api/scheduled-items", new
        {
            kind = "bill", name = "Alpha Rent", amountCents = 40000, categoryId = billCategory, startDate = "2026-11-01",
            schedule = new { pattern = "monthlyOnDay", dayOfMonth = 20 },
        }))).Id();
        var payee = (await a.Get("/api/payees?query=alpha")).EnumerateArray().Single().Id();
        var otherName = (await a.Ok(a.Patch($"/api/payees/{payee}", new { name = "Alpha Store" }))).GetProperty("otherNames")[0].Id();
        var rule = (await a.Ok(a.Post($"/api/payees/{payee}/rules", new { kind = "contains", text = "Alpha Rule" }))).GetProperty("payee").GetProperty("rules")[0].Id();
        // A bank connection (docs/SPEC.md 4.18): only the connect flow makes one, which needs openfeed, so it is stored directly.
        var connection = new Budgeting.Api.BankFeed.BankConnection
        {
            GrantId = "11111111-2222-4333-8444-555555555555", ClientId = "app-00000000-1111-4222-8333-444444444444", DpopThumbprint = "thumb",
            RefreshTokenProtected = "protected", State = Budgeting.Api.BankFeed.BankConnectionState.Working, StateSince = DateTimeOffset.UtcNow,
            Institutions = "Alpha Bank", CreatedAt = DateTimeOffset.UtcNow,
        };
        await host.WithDbAsync(async db =>
        {
            db.Add(connection);
            await db.SaveChangesAsync();
        }, a.BudgetId);
        // A loan and a scenario started from it (docs/SPEC.md 4.27).
        var loan = await a.CreateAccount("Alpha Loan", group: "loan", openingCents: -1000000, loan: new
        {
            rateBasisPoints = 500, repaymentCents = 10000, frequency = "monthly", nextDue = "2026-12-01",
        });
        var scenario = (await a.Ok(a.Post("/api/loan-scenarios", new
        {
            name = "Alpha Scenario", accountId = loan,
            inputs = new { balanceCents = 1000000, rateBasisPoints = 500, frequency = "monthly", startDate = "2026-11-01", termMonths = 120 },
        }))).Id();
        return new World(cash, tracking, valuation, group, category, billCategory, transaction, bill, payee, otherName, undoStep, connection.Id, rule, loan, scenario);
    }
}
