using System.Text.Json;
using Budgeting.Api.Tests.Budgets;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Transactions;

/// <summary>
/// The All accounts read's <c>reconciledCount</c> (owner, 4 December 2026; docs/SPEC.md 4.4): how many of the rows the filters
/// match are reconciled rows that a change of category reaches (not a transfer, a split or a starting balance), so the confirm
/// before changing everything matching can say how many reconciled rows it changes. Judged against the rule applied to every
/// row of the budget as stored, and against what the filter form of the change of category then changes. Each test works in
/// a budget of its own. All names and figures are invented.
/// </summary>
public class AllAccountsReconciledCountTests(TestHost host) : IClassFixture<TestHost>
{
    private readonly TestApi _admin = new(host.CreateClient());

    private async Task<TestApi> NewBudget() => _admin.ForBudget(await BudgetKit.CreateBudgetAsync(_admin.Client, BudgetKit.Name("Reconciled count")));

    private static async Task<Guid> Add(TestApi api, Guid account, string date, long cents, Guid? categoryId, string payeeName, bool cleared) =>
        (await api.CreateTransaction(new { accountId = account, date, amountCents = cents, categoryId, payeeName, cleared })).Id();

    private static async Task Reconcile(TestApi api, Guid account)
    {
        var cleared = (await api.Account(account)).Cents("clearedBalanceCents");
        var result = await api.Ok(api.Post($"/api/accounts/{account}/reconcile", new { bankBalanceCents = cleared, addBalancingTransaction = false }));
        Assert.True(result.GetProperty("reconciled").GetBoolean());
    }

    /// <summary>Every row of the budget as stored, by id.</summary>
    private async Task<Dictionary<Guid, Transaction>> Rows(TestApi api)
    {
        var rows = new Dictionary<Guid, Transaction>();
        await host.WithDbAsync(async db =>
        {
            foreach (var t in await db.Set<Transaction>().AsNoTracking().ToListAsync()) rows[t.Id] = t;
        }, api.BudgetId);
        return rows;
    }

    /// <summary>The rule, applied to one stored top-level row: reconciled, and a row the change of category reaches.</summary>
    private static bool ReconciledAndReached(Transaction t, IReadOnlyDictionary<Guid, Transaction> all) =>
        t.State == TransactionState.Reconciled && t.TransferAccountId is null && !t.IsStartingBalance && !all.Values.Any(l => l.SplitParentId == t.Id);

    [Fact]
    public async Task Counts_the_matched_reconciled_rows_a_change_of_category_reaches_for_every_filter()
    {
        var api = await NewBudget();
        var food = await api.NewCategory("Rq Food");
        var fun = await api.NewCategory("Rq Fun");
        var cash = await api.CreateAccount("Rq Cash", openingCents: 200000, asAt: "2026-11-01");
        var other = await api.CreateAccount("Rq Spare", openingCents: 50000, asAt: "2026-11-01");
        var house = await api.CreateAccount("Rq Flat", group: "tracking", openingCents: 4000000, trackingKind: "property");
        var jar = await api.CreateAccount("Rq Jar", openingCents: 10000, asAt: "2026-11-01");

        // Reconciled on Rq Cash: two plain rows, a split, a transfer to a tracking account with a category, and the starting
        // balance. Left open: a cleared row entered after the reconcile and an uncleared one.
        await Add(api, cash, "2026-11-05", -1200, food, "Rq Market", cleared: true);
        await Add(api, cash, "2026-11-06", -900, fun, "Rq Cinema", cleared: true);
        await api.CreateTransaction(new
        {
            accountId = cash, date = "2026-11-07", amountCents = -5000, payeeName = "Rq Market", cleared = true,
            splits = new[] { new { categoryId = food, amountCents = -3000 }, new { categoryId = fun, amountCents = -2000 } },
        });
        await api.CreateTransaction(new { accountId = cash, date = "2026-11-08", amountCents = -2000, transferAccountId = house, categoryId = food, cleared = true });
        await Reconcile(api, cash);
        await Add(api, cash, "2026-11-20", -300, food, "Rq Market", cleared: true);
        await api.Ingest(cash, new { importId = "rq-mystery-1", date = "2026-11-21", amountCents = -400, payeeName = "Rq Mystery" });
        // Reconciled on Rq Spare: one plain row. On Rq Jar, closed: a reconciled row the list leaves out.
        await Add(api, other, "2026-11-09", -700, fun, "Rq Cinema", cleared: true);
        await Reconcile(api, other);
        await Add(api, jar, "2026-11-10", -10000, food, "Rq Market", cleared: true);
        await Reconcile(api, jar);
        await api.Ok(api.Post($"/api/accounts/{jar}/close", null));

        var queries = new[] { "", $"?category={food}", $"?accountId={other}", "?search=market", "?transfers=hide", "?category=none", "?from=2026-11-06&to=2026-11-09", "?limit=1" };
        var all = await Rows(api);
        var nonZero = 0;
        foreach (var query in queries)
        {
            var read = await api.Get("/api/transactions" + query);
            // The matched rows, whatever the page: the same filters read whole.
            var whole = await api.Get("/api/transactions" + (query is "" or "?limit=1" ? "?limit=5000" : query + "&limit=5000"));
            var matched = whole.GetProperty("transactions").EnumerateArray().Select(t => t.Id()).ToList();
            Assert.Equal(read.GetProperty("totalCount").GetInt32(), matched.Count);
            var expected = matched.Count(id => ReconciledAndReached(all[id], all));
            Assert.Equal(expected, read.GetProperty("reconciledCount").GetInt32());
            if (expected > 0) nonZero++;
        }
        // The whole list: the three reconciled plain rows on open accounts; not the split, the transfer, the starting balance
        // or the closed account's row.
        Assert.Equal(3, (await api.Get("/api/transactions")).GetProperty("reconciledCount").GetInt32());
        Assert.True(nonZero >= 4);
    }

    [Fact]
    public async Task Is_the_number_of_reconciled_rows_the_filter_form_then_changes()
    {
        var api = await NewBudget();
        var food = await api.NewCategory("Rw Food");
        var cash = await api.CreateAccount("Rw Cash", openingCents: 100000, asAt: "2026-11-01");
        await Add(api, cash, "2026-11-05", -1200, food, "Rw Market", cleared: true);
        await Add(api, cash, "2026-11-06", -800, food, "Rw Market", cleared: true);
        await api.CreateTransaction(new
        {
            accountId = cash, date = "2026-11-07", amountCents = -5000, payeeName = "Rw Market", cleared = true,
            splits = new[] { new { categoryId = food, amountCents = -3000 }, new { categoryId = food, amountCents = -2000 } },
        });
        await Reconcile(api, cash);
        await Add(api, cash, "2026-11-08", -600, food, "Rw Market", cleared: true);

        var read = await api.Get("/api/transactions?search=market");
        var counted = read.GetProperty("reconciledCount").GetInt32();
        Assert.Equal(2, counted);
        var target = await api.NewCategory("Rw Target");
        await api.Ok(api.Post("/api/transactions/bulk", new { action = "setCategory", categoryId = target, filter = new { search = "market" }, expectedCount = read.GetProperty("totalCount").GetInt32(), fingerprint = read.GetProperty("fingerprint").GetString() }));

        var after = await Rows(api);
        Assert.Equal(counted, after.Values.Count(t => t.State == TransactionState.Reconciled && t.CategoryId == target));
        JsonElement again = await api.Get("/api/transactions?search=market");
        Assert.Equal(2, again.GetProperty("reconciledCount").GetInt32());
    }
}
