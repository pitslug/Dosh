using System.Net.Http.Json;

namespace Budgeting.Api.Tests.Budgets;

/// <summary>
/// A request body naming another budget's row is refused exactly as an unknown id is, on create and on edit, for
/// every id field a body takes (docs/SPEC.md 4.10 and 4.12). No transaction body takes a <c>payeeId</c>: payees are named,
/// and a name finds or creates the payee in the current budget. A payee id in a body is the merge's <c>intoId</c>.
/// </summary>
public class CrossBudgetBodyTests(TestHost host) : IClassFixture<TestHost>
{
    /// <summary>Budget A's rows (the ids aimed at) and budget B's (the rows the requests act on).</summary>
    private sealed record World(TestApi B,
        Guid ACash, Guid AGroup, Guid ACategory, Guid ABill, Guid ATransaction, Guid APayee,
        Guid BCash, Guid BLoan, Guid BGroup, Guid BCategory, Guid BSpare, Guid BTransaction, Guid BBill, Guid BPayee, Guid BHousing, Guid BRule);

    private static object Loan(Guid? offset) =>
        new { rateBasisPoints = 500, repaymentCents = 1000, frequency = "monthly", nextDue = "2026-12-01", offsetAccountId = offset };

    /// <summary>Each case: the method, the path in budget B, and the body with the id under test.</summary>
    private static readonly Dictionary<string, (string Method, Func<World, string> Path, Func<World, Guid, object> Body, Func<World, Guid> Foreign)> Cases = new()
    {
        ["accountId on a new transaction"] = ("POST", _ => "/api/transactions",
            (w, x) => new { accountId = x, date = "2026-11-10", amountCents = -100, categoryId = w.BCategory }, w => w.ACash),
        ["categoryId on a new transaction"] = ("POST", _ => "/api/transactions",
            (w, x) => new { accountId = w.BCash, date = "2026-11-10", amountCents = -100, categoryId = x }, w => w.ACategory),
        ["transferAccountId on a new transaction"] = ("POST", _ => "/api/transactions",
            (w, x) => new { accountId = w.BCash, date = "2026-11-10", amountCents = -100, transferAccountId = x }, w => w.ACash),
        ["split-line categoryId on a new transaction"] = ("POST", _ => "/api/transactions",
            (w, x) => new { accountId = w.BCash, date = "2026-11-10", amountCents = -100, splits = new[] { new { categoryId = x, amountCents = -100 } } }, w => w.ACategory),
        ["accountId on an edited transaction"] = ("PATCH", w => $"/api/transactions/{w.BTransaction}", (_, x) => new { accountId = x }, w => w.ACash),
        ["categoryId on an edited transaction"] = ("PATCH", w => $"/api/transactions/{w.BTransaction}", (_, x) => new { categoryId = x }, w => w.ACategory),
        ["transferAccountId on an edited transaction"] = ("PATCH", w => $"/api/transactions/{w.BTransaction}", (_, x) => new { transferAccountId = x }, w => w.ACash),
        ["split-line categoryId on an edited transaction"] = ("PATCH", w => $"/api/transactions/{w.BTransaction}",
            (_, x) => new { categoryId = (Guid?)null, splits = new[] { new { categoryId = x, amountCents = -700 } } }, w => w.ACategory),
        ["loan.offsetAccountId on a new account"] = ("POST", _ => "/api/accounts",
            (_, x) => new { name = "Beta Loan Two", group = "loan", openingCents = -100000, asAt = "2026-11-01", loan = Loan(x) }, w => w.ACash),
        ["loan.offsetAccountId on an edited account"] = ("PATCH", w => $"/api/accounts/{w.BLoan}", (_, x) => new { loan = Loan(x) }, w => w.ACash),
        ["groupId on a new category"] = ("POST", _ => "/api/categories", (_, x) => new { groupId = x, name = "Beta New" }, w => w.AGroup),
        ["parentId on a new category"] = ("POST", _ => "/api/categories", (w, x) => new { groupId = w.BGroup, parentId = x, name = "Beta Item" }, w => w.ACategory),
        ["groupId on an edited category"] = ("PATCH", w => $"/api/categories/{w.BSpare}", (_, x) => new { groupId = x }, w => w.AGroup),
        ["parentId on an edited category"] = ("PATCH", w => $"/api/categories/{w.BSpare}", (_, x) => new { parentId = x }, w => w.ACategory),
        ["categoryId on a new scheduled item"] = ("POST", _ => "/api/scheduled-items", (_, x) => Bill(x), w => w.ACategory),
        ["categoryId on an edited scheduled item"] = ("PATCH", w => $"/api/scheduled-items/{w.BBill}", (_, x) => new { categoryId = x }, w => w.ACategory),
        ["scheduledItemId on a need by a date kept as stored"] = ("PUT", w => $"/api/categories/{w.BHousing}/need",
            (_, x) => new { kind = "byDate", amountCents = 700, byDate = new { repeat = "keep", scheduledItemId = x } }, w => w.ABill),
        ["scheduledItemId on a need by a date given months"] = ("PUT", w => $"/api/categories/{w.BHousing}/need",
            (_, x) => new { kind = "byDate", amountCents = 700, byDate = new { repeat = "months", nextDue = "2026-12-20", everyMonths = 1, scheduledItemId = x } }, w => w.ABill),
        ["scheduledItemId on a need preview"] = ("POST", w => $"/api/categories/{w.BHousing}/need/preview",
            (_, x) => new { kind = "byDate", amountCents = 700, byDate = new { repeat = "keep", scheduledItemId = x } }, w => w.ABill),
        ["bulk categoryId"] = ("POST", _ => "/api/transactions/bulk",
            (w, x) => new { ids = new[] { w.BTransaction }, action = "setCategory", categoryId = x }, w => w.ACategory),
        ["bulk ids"] = ("POST", _ => "/api/transactions/bulk", (_, x) => new { ids = new[] { x }, action = "clear" }, w => w.ATransaction),
        ["categoryId on an edit's allocation preview"] = ("POST", w => $"/api/transactions/{w.BTransaction}/allocation-moves", (_, x) => new { categoryId = x }, w => w.ACategory),
        ["bulk preview categoryId"] = ("POST", _ => "/api/transactions/bulk/allocation-moves",
            (w, x) => new { ids = new[] { w.BTransaction }, action = "setCategory", categoryId = x }, w => w.ACategory),
        ["bulk preview ids"] = ("POST", _ => "/api/transactions/bulk/allocation-moves",
            (w, x) => new { ids = new[] { x }, action = "setCategory", categoryId = w.BSpare }, w => w.ATransaction),
        ["bulk filter category"] = ("POST", _ => "/api/transactions/bulk",
            (w, x) => new { action = "setCategory", categoryId = w.BSpare, filter = new { category = x.ToString() }, expectedCount = 0, fingerprint = "none" }, w => w.ACategory),
        ["bulk filter payeeId"] = ("POST", _ => "/api/transactions/bulk",
            (w, x) => new { action = "setCategory", categoryId = w.BSpare, filter = new { payeeId = x.ToString() }, expectedCount = 0, fingerprint = "none" }, w => w.APayee),
        ["bulk filter accountId"] = ("POST", _ => "/api/transactions/bulk",
            (w, x) => new { action = "setCategory", categoryId = w.BSpare, filter = new { accountId = x.ToString() }, expectedCount = 0, fingerprint = "none" }, w => w.ACash),
        ["bankId on a merge"] = ("POST", _ => "/api/transactions/merge", (w, x) => new { bankId = x, typedId = w.BTransaction }, w => w.ATransaction),
        ["typedId on a merge"] = ("POST", _ => "/api/transactions/merge", (w, x) => new { bankId = w.BTransaction, typedId = x }, w => w.ATransaction),
        ["fund-underfunded categoryIds"] = ("POST", _ => "/api/budget/2026-11/fund-underfunded", (_, x) => new { categoryIds = new[] { x } }, w => w.ACategory),
        ["fund-underfunded fromCategoryId"] = ("POST", _ => "/api/budget/2026-11/fund-underfunded", (_, x) => new { fromCategoryId = x }, w => w.ACategory),
        ["move fromCategoryId"] = ("POST", _ => "/api/budget/2026-11/moves",
            (w, x) => new { fromCategoryId = x, toCategoryId = w.BCategory, amountCents = 100 }, w => w.ACategory),
        ["move toCategoryId"] = ("POST", _ => "/api/budget/2026-11/moves",
            (w, x) => new { fromCategoryId = w.BCategory, toCategoryId = x, amountCents = 100 }, w => w.ACategory),
        ["fund-period categoryId"] = ("POST", _ => "/api/budget/2026-11/fund-period", (_, x) => new { categoryId = x, scale = "week" }, w => w.ACategory),
        ["fund-until-pay fromCategoryId"] = ("POST", _ => "/api/budget/2026-11/fund-until-pay", (_, x) => new { fromCategoryId = x }, w => w.ACategory),
        ["hide categoryId"] = ("POST", _ => "/api/budget/2026-11/hide", (_, x) => new { categoryId = x }, w => w.ACategory),
        ["hide-group groupId"] = ("POST", _ => "/api/budget/2026-11/hide-group", (_, x) => new { groupId = x }, w => w.AGroup),
        ["intoId on a category merge"] = ("POST", w => $"/api/categories/{w.BCategory}/merge", (_, x) => new { intoId = x }, w => w.ACategory),
        ["intoId on a category merge preview"] = ("POST", w => $"/api/categories/{w.BCategory}/merge/preview", (_, x) => new { intoId = x }, w => w.ACategory),
        ["intoId on a payee merge"] = ("POST", w => $"/api/payees/{w.BPayee}/merge", (_, x) => new { intoId = x }, w => w.APayee),
        ["lastCategoryId on an edited payee"] = ("PATCH", w => $"/api/payees/{w.BPayee}", (_, x) => new { lastCategoryId = x }, w => w.ACategory),
        ["payeeId on an edited payee rule"] = ("PATCH", w => $"/api/payee-rules/{w.BRule}", (_, x) => new { payeeId = x }, w => w.APayee),
    };

    private static object Bill(Guid categoryId) => new
    {
        kind = "bill", name = "Beta Water", amountCents = 3000, categoryId, startDate = "2026-11-01",
        schedule = new { pattern = "monthlyOnDay", dayOfMonth = 15 },
    };

    public static TheoryData<string> CaseNames
    {
        get
        {
            var data = new TheoryData<string>();
            foreach (var key in Cases.Keys) data.Add(key);
            return data;
        }
    }

    [Theory]
    [MemberData(nameof(CaseNames))]
    public async Task A_body_naming_another_budgets_row_is_answered_as_an_unknown_id(string name)
    {
        var (method, path, body, foreign) = Cases[name];
        var w = await ArrangeAsync();
        var aBefore = await SnapshotAAsync(w);

        var withForeign = await SendAsync(w.B, method, path(w), body(w, foreign(w)));
        var withUnknown = await SendAsync(w.B, method, path(w), body(w, Guid.NewGuid()));

        var foreignText = await BudgetKit.RefusalAsync(withForeign);
        Assert.Equal(await BudgetKit.RefusalAsync(withUnknown), foreignText);
        // Every case is a refusal except those that act only on what they find, where the answer is "nothing found".
        // The refusal is about the id itself (its message names it), not some other fault in the body.
        if (name is not ("bulk ids" or "bulk preview ids" or "fund-underfunded categoryIds"))
        {
            Assert.False(withForeign.IsSuccessStatusCode, foreignText);
            Assert.Contains("with id <id>", foreignText);
        }
        Assert.Equal(aBefore, await SnapshotAAsync(w));
    }

    private static Task<HttpResponseMessage> SendAsync(TestApi api, string method, string path, object body) =>
        api.Client.SendAsync(new HttpRequestMessage(new HttpMethod(method), api.Url(path)) { Content = JsonContent.Create(body) });

    /// <summary>Budget A as seen from A, to show nothing there changed.</summary>
    private async Task<string> SnapshotAAsync(World w)
    {
        var a = new TestApi(host.CreateClient());
        return string.Join("\n",
            (await a.Get($"/api/accounts/{w.ACash}/transactions")).GetRawText(),
            (await a.Get("/api/scheduled-items")).GetRawText(),
            (await a.Get("/api/categories")).GetRawText(),
            (await a.Get("/api/budget/2026-11")).GetRawText());
    }

    private async Task<World> ArrangeAsync()
    {
        var a = new TestApi(host.CreateClient());
        var aCash = await a.CreateAccount("Alpha Cash", openingCents: 50000);
        var aGroup = await a.CreateGroup("Alpha Group");
        var aCategory = await a.CreateCategory(aGroup, BudgetKit.Name("Alpha Food"));
        var aHousing = await a.CreateCategory(aGroup, BudgetKit.Name("Alpha Housing"));
        var aBill = (await a.Ok(a.Post("/api/scheduled-items", new
        {
            kind = "bill", name = "Alpha Rent", amountCents = 700, categoryId = aHousing, startDate = "2026-11-01",
            schedule = new { pattern = "monthlyOnDay", dayOfMonth = 20 },
        }))).Id();
        var aTransaction = (await a.CreateTransaction(new { accountId = aCash, date = "2026-11-05", amountCents = -700, categoryId = aCategory })).Id();
        var aPayeeName = BudgetKit.Name("Alpha Payee");
        await a.CreateTransaction(new { accountId = aCash, date = "2026-11-06", amountCents = -100, categoryId = aCategory, payeeName = aPayeeName });
        var aPayee = (await a.Get("/api/payees?query=" + Uri.EscapeDataString(aPayeeName))).EnumerateArray().Single().Id();

        var b = a.ForBudget(await BudgetKit.CreateBudgetAsync(a.Client, BudgetKit.Name("Beta")));
        var bCash = await b.CreateAccount("Beta Cash", openingCents: 50000);
        var bLoan = await b.CreateAccount("Beta Loan", group: "loan", openingCents: -100000, loan: Loan(null));
        var bGroup = await b.CreateGroup("Beta Group");
        var bCategory = await b.CreateCategory(bGroup, "Beta Food");
        var bSpare = await b.CreateCategory(bGroup, "Beta Spare");
        var bHousing = await b.CreateCategory(bGroup, "Beta Housing");
        var bTransaction = (await b.CreateTransaction(new { accountId = bCash, date = "2026-11-20", amountCents = -700, categoryId = bCategory })).Id();
        var bBill = (await b.Ok(b.Post("/api/scheduled-items", new
        {
            kind = "bill", name = "Beta Rent", amountCents = 700, categoryId = bHousing, startDate = "2026-11-01",
            schedule = new { pattern = "monthlyOnDay", dayOfMonth = 20 },
        }))).Id();
        await b.CreateTransaction(new { accountId = bCash, date = "2026-11-21", amountCents = -100, categoryId = bCategory, payeeName = "Beta Payee" });
        var bPayee = (await b.Get("/api/payees?query=beta payee")).EnumerateArray().Single().Id();
        var bRule = (await b.Ok(b.Post($"/api/payees/{bPayee}/rules", new { kind = "contains", text = BudgetKit.Name("Beta Rule") })))
            .GetProperty("payee").GetProperty("rules")[0].Id();
        return new World(b, aCash, aGroup, aCategory, aBill, aTransaction, aPayee, bCash, bLoan, bGroup, bCategory, bSpare, bTransaction, bBill, bPayee, bHousing, bRule);
    }
}
