using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Data.Common;
using Budgeting.Api.Tests.Budgets;
using Budgeting.Api.Tests.Ingest;
using Budgeting.Api.Tests.Undo;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit.Abstractions;

namespace Budgeting.Api.Tests.Transactions;

/// <summary>
/// Bulk setCategory on everything a filter matches (docs/SPEC.md 4.4): the bulk endpoint's <c>filter</c> form, read by the same
/// code as <c>GET /transactions</c>, changing every row that read matches when the count the person was shown still holds.
/// Each test works in a budget of its own, since a filter reaches the whole budget. All names and figures are invented.
/// </summary>
public class BulkFilterTests(TestHost host) : IClassFixture<TestHost>
{
    private static readonly object Loan = new { rateBasisPoints = 600, repaymentCents = 150000, frequency = "monthly", nextDue = "2026-12-01" };

    private readonly TestApi _admin = new(host.CreateClient());

    private async Task<TestApi> NewBudget() => _admin.ForBudget(await BudgetKit.CreateBudgetAsync(_admin.Client, BudgetKit.Name("Bulk filter")));

    private static async Task<Guid> Add(TestApi api, Guid account, string date, long cents, Guid? categoryId, string payeeName, bool cleared = false, bool isIncome = false) =>
        (await api.CreateTransaction(new { accountId = account, date, amountCents = cents, categoryId, payeeName, cleared, isIncome })).Id();

    private static Task<HttpResponseMessage> Bulk(TestApi api, object body) => api.Post("/api/transactions/bulk", body);

    /// <summary>The count and fingerprint of the list a read shows: what the filter form sends back.</summary>
    private static async Task<(int Count, string Fingerprint)> Shown(TestApi api, string url)
    {
        var read = await api.Get(url);
        return (read.GetProperty("totalCount").GetInt32(), read.GetProperty("fingerprint").GetString()!);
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

    private static async Task<string> Code(HttpResponseMessage response, HttpStatusCode status)
    {
        await TestApi.Problem(response, status);
        return JsonNode.Parse(await response.Content.ReadAsStringAsync())!["code"]!.GetValue<string>();
    }

    /// <summary>A problem body without its per-request traceId, to compare two refusals.</summary>
    private static async Task<string> Refusal(HttpResponseMessage response)
    {
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
        body.Remove("traceId");
        return $"{(int)response.StatusCode} {body.ToJsonString()}";
    }

    /// <summary>
    /// A budget with one of every kind of row a filter can reach: plain rows on cash and a card, income, a split, a card payment,
    /// a transfer to a tracking account carrying a category (a loan payment's is always its own), an uncategorised import, and starting balances.
    /// </summary>
    private async Task<(TestApi Api, Guid Cash, Guid Card, Guid Food, Guid Fun)> Household()
    {
        var api = await NewBudget();
        var food = await api.NewCategory("Bf Food");
        var fun = await api.NewCategory("Bf Fun");
        var cash = await api.CreateAccount("Bf Cash", openingCents: 200000, asAt: "2026-11-01");
        var card = await api.CreateAccount("Bf Card", group: "credit");
        var loan = await api.CreateAccount("Bf Super", group: "tracking", openingCents: 500000, asAt: "2026-11-01", trackingKind: "super");

        await Add(api, cash, "2026-11-05", -1200, food, "Fresh Market", cleared: true);
        await Add(api, cash, "2026-11-12", -800, food, "Fresh Market");
        await Add(api, card, "2026-11-08", -450, food, "Corner Cafe");
        await Add(api, cash, "2026-11-03", 90000, null, "Pay Office", cleared: true, isIncome: true);
        await api.CreateTransaction(new
        {
            accountId = cash, date = "2026-11-09", amountCents = -5000, payeeName = "Fresh Market",
            splits = new[] { new { categoryId = food, amountCents = -3000 }, new { categoryId = fun, amountCents = -2000 } },
        });
        await api.CreateTransaction(new { accountId = cash, date = "2026-11-10", amountCents = -2000, transferAccountId = card });
        await api.CreateTransaction(new { accountId = cash, date = "2026-11-11", amountCents = -30000, transferAccountId = loan, categoryId = food });
        await api.Ingest(cash, new { importId = "bf-mystery-1", date = "2026-11-14", amountCents = -650, payeeName = "Mystery Shop" });
        return (api, cash, card, food, fun);
    }

    // ---- The filter form changes exactly what the read matches ----

    [Fact]
    public async Task The_filter_form_changes_exactly_the_rows_the_read_matches_for_every_filter()
    {
        var (api, cash, _, food, _) = await Household();
        var payee = (await api.Get("/api/payees?query=fresh market")).EnumerateArray().Single().Id();

        var filters = new (string Query, object Filter)[]
        {
            ($"category={food}", new { category = food.ToString() }),
            ($"payeeId={payee}", new { payeeId = payee.ToString() }),
            ($"accountId={cash}&from=2026-11-04&to=2026-11-12", new { accountId = cash.ToString(), from = "2026-11-04", to = "2026-11-12" }),
            ("search=market", new { search = "market" }),
            ("category=none", new { category = "none" }),
            ("attention=true", new { attention = "true" }),
            ("category=income", new { category = "income" }),
            ("transfers=hide", new { transfers = "hide" }),
        };

        foreach (var (query, filter) in filters)
        {
            var target = await api.NewCategory(BudgetKit.Name("Bf Target"));
            var read = await api.Get($"/api/transactions?{query}&limit=5000");
            var matched = read.GetProperty("transactions").EnumerateArray().Select(t => t.Id()).ToHashSet();
            var shown = read.GetProperty("totalCount").GetInt32();
            var fingerprint = read.GetProperty("fingerprint").GetString();
            Assert.True(shown > 0, query);
            var before = await Rows(api);

            var result = await api.Ok(Bulk(api, new { action = "setCategory", categoryId = target, filter, expectedCount = shown, fingerprint }));

            // What each matched row should be, judged from the rows as stored, in the server's order of skips.
            int changed = 0, transfers = 0, splits = 0, starts = 0, unchanged = 0;
            var after = await Rows(api);
            foreach (var (id, was) in before)
            {
                var now = after[id];
                var hasLines = before.Values.Any(l => l.SplitParentId == id);
                var takes = matched.Contains(id) && was.TransferAccountId is null && !was.IsStartingBalance && !hasLines && was.CategoryId != target;
                if (matched.Contains(id))
                {
                    if (was.TransferAccountId is not null) transfers++;
                    else if (was.IsStartingBalance) starts++;
                    else if (hasLines) splits++;
                    else if (was.CategoryId == target) unchanged++;
                    else changed++;
                }
                if (takes) Assert.Equal((target, false), (now.CategoryId!.Value, now.IsIncome));
                else Assert.Equal((was.CategoryId, was.IsIncome, was.State), (now.CategoryId, now.IsIncome, now.State));
            }
            Assert.Equal(shown, matched.Count);
            Assert.Equal(changed, result.GetProperty("changed").GetInt32());
            Assert.Equal(unchanged, result.GetProperty("unchanged").GetInt32());
            Assert.Equal(transfers, result.GetProperty("skippedTransfers").GetInt32());
            Assert.Equal(splits, result.GetProperty("skippedSplits").GetInt32());
            Assert.Equal(starts, result.GetProperty("skippedStartingBalances").GetInt32());
            Assert.Equal(0, result.GetProperty("skippedReconciled").GetInt32());
            Assert.Equal(shown, changed + unchanged + transfers + splits + starts);
        }
    }

    [Fact]
    public async Task Rows_found_by_a_category_leave_that_filter_and_only_the_skipped_ones_stay()
    {
        var (api, _, _, food, _) = await Household();
        var target = await api.NewCategory("Bf Leaving");
        var read = await api.Get($"/api/transactions?category={food}");

        var result = await api.Ok(Bulk(api, new { action = "setCategory", categoryId = target, filter = new { category = food.ToString() }, expectedCount = read.GetProperty("totalCount").GetInt32(), fingerprint = read.GetProperty("fingerprint").GetString() }));

        // Three plain rows changed; the split (its line is Food) and the tracking transfer (its cash leg's category) were skipped.
        Assert.Equal((3, 1, 1), (result.GetProperty("changed").GetInt32(), result.GetProperty("skippedSplits").GetInt32(), result.GetProperty("skippedTransfers").GetInt32()));
        var again = await api.Get($"/api/transactions?category={food}");
        Assert.Equal(2, again.GetProperty("totalCount").GetInt32());
        Assert.All(again.GetProperty("transactions").EnumerateArray(), t =>
            Assert.True(t.GetProperty("splits").GetArrayLength() > 0 || t.GetProperty("transferAccountId").ValueKind == JsonValueKind.String));
        Assert.Equal(3, (await api.Get($"/api/transactions?category={target}")).GetProperty("totalCount").GetInt32());
    }

    [Fact]
    public async Task Each_kind_of_row_left_alone_is_counted_on_its_own()
    {
        var (api, cash, _, food, _) = await Household();
        var (shown, fingerprint) = await Shown(api, $"/api/transactions?accountId={cash}");

        var result = await api.Ok(Bulk(api, new { action = "setCategory", categoryId = food, filter = new { accountId = cash.ToString() }, expectedCount = shown, fingerprint }));

        // On the cash account: two Fresh Market rows already Food, the pay and the uncategorised import change, a split, a card
        // payment and a tracking transfer, and the starting balance.
        Assert.Equal(2, result.GetProperty("changed").GetInt32());
        Assert.Equal(2, result.GetProperty("unchanged").GetInt32());
        Assert.Equal(2, result.GetProperty("skippedTransfers").GetInt32());
        Assert.Equal(1, result.GetProperty("skippedSplits").GetInt32());
        Assert.Equal(1, result.GetProperty("skippedStartingBalances").GetInt32());
        Assert.Equal(0, result.GetProperty("skippedReconciled").GetInt32());
        Assert.Equal(0, result.GetProperty("skippedNoCategory").GetInt32());
    }

    [Fact]
    public async Task Rows_on_a_closed_account_are_not_matched_or_changed()
    {
        var (api, _, _, food, _) = await Household();
        var closed = await api.CreateAccount("Bf Old Jar");
        var gone = await Add(api, closed, "2026-11-07", 0, food, "Gone Shop");
        await api.Ok(api.Post($"/api/accounts/{closed}/close", null));
        var target = await api.NewCategory("Bf Not Closed");
        var (shown, fingerprint) = await Shown(api, $"/api/transactions?category={food}");

        await api.Ok(Bulk(api, new { action = "setCategory", categoryId = target, filter = new { category = food.ToString() }, expectedCount = shown, fingerprint }));

        Assert.Equal(food, (await Rows(api))[gone].CategoryId);
    }

    [Fact]
    public async Task Reconciled_plain_rows_take_the_category_and_stay_reconciled()
    {
        var api = await NewBudget();
        var food = await api.NewCategory("Bf Rec Food");
        var fuel = await api.NewCategory("Bf Rec Fuel");
        var cash = await api.CreateAccount("Bf Rec Cash", openingCents: 100000);
        var locked = await Add(api, cash, "2026-11-05", -4000, food, "Bf Servo", cleared: true);
        var cleared = (await api.Account(cash)).Cents("clearedBalanceCents");
        await api.Ok(api.Post($"/api/accounts/{cash}/reconcile", new { bankBalanceCents = cleared, addBalancingTransaction = false }));
        var open = await Add(api, cash, "2026-11-07", -1500, food, "Bf Servo");
        var (shown, fingerprint) = await Shown(api, $"/api/transactions?category={food}");

        var result = await api.Ok(Bulk(api, new { action = "setCategory", categoryId = fuel, filter = new { category = food.ToString() }, expectedCount = shown, fingerprint }));

        Assert.Equal((2, 0), (result.GetProperty("changed").GetInt32(), result.GetProperty("skippedReconciled").GetInt32()));
        var rows = await Rows(api);
        Assert.Equal((fuel, TransactionState.Reconciled), (rows[locked].CategoryId!.Value, rows[locked].State));
        Assert.Equal(fuel, rows[open].CategoryId);
    }

    // ---- A stale count saves nothing ----

    [Fact]
    public async Task A_count_that_no_longer_matches_saves_nothing_and_answers_409()
    {
        var (api, cash, _, food, _) = await Household();
        var target = await api.NewCategory("Bf Stale");
        var (shown, fingerprint) = await Shown(api, $"/api/transactions?category={food}");
        await Add(api, cash, "2026-11-20", -300, food, "Late Shop");
        var before = await Rows(api);

        var response = await Bulk(api, new { action = "setCategory", categoryId = target, filter = new { category = food.ToString() }, expectedCount = shown, fingerprint });

        Assert.Equal("bulk_count_changed", await Code(response, HttpStatusCode.Conflict));
        var after = await Rows(api);
        Assert.All(before, kv => Assert.Equal((kv.Value.CategoryId, kv.Value.Revision), (after[kv.Key].CategoryId, after[kv.Key].Revision)));
        // One fewer than shown is as stale as one more.
        var lower = await Bulk(api, new { action = "setCategory", categoryId = target, filter = new { category = food.ToString() }, expectedCount = shown + 2, fingerprint });
        Assert.Equal("bulk_count_changed", await Code(lower, HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task A_row_leaving_and_another_joining_keeps_the_count_but_saves_nothing_and_answers_409()
    {
        var (api, cash, _, food, fun) = await Household();
        var target = await api.NewCategory("Bf Swap");
        var joining = await Add(api, cash, "2026-11-22", -700, fun, "Swap Shop");
        var read = await api.Get($"/api/transactions?category={food}");
        var (shown, fingerprint) = (read.GetProperty("totalCount").GetInt32(), read.GetProperty("fingerprint").GetString());
        var leaving = read.GetProperty("transactions").EnumerateArray()
            .First(t => t.GetProperty("splits").GetArrayLength() == 0 && t.GetProperty("transferAccountId").ValueKind != JsonValueKind.String).Id();
        await api.Ok(api.Patch($"/api/transactions/{leaving}", new { categoryId = fun }));
        await api.Ok(api.Patch($"/api/transactions/{joining}", new { categoryId = food }));
        Assert.Equal(shown, (await api.Get($"/api/transactions?category={food}")).GetProperty("totalCount").GetInt32());
        var before = await Rows(api);

        var response = await Bulk(api, new { action = "setCategory", categoryId = target, filter = new { category = food.ToString() }, expectedCount = shown, fingerprint });

        Assert.Equal("bulk_count_changed", await Code(response, HttpStatusCode.Conflict));
        Assert.Equal("The list has changed since it was shown. Check it again before changing them.",
            JsonNode.Parse(await response.Content.ReadAsStringAsync())!["detail"]!.GetValue<string>());
        var after = await Rows(api);
        foreach (var (id, was) in before) Assert.Equal((was.CategoryId, was.Revision), (after[id].CategoryId, after[id].Revision));
    }

    [Fact]
    public async Task A_matched_row_edited_after_the_list_was_shown_saves_nothing_and_answers_409()
    {
        var (api, _, _, food, _) = await Household();
        var target = await api.NewCategory("Bf Edited");
        var read = await api.Get($"/api/transactions?category={food}");
        var (shown, fingerprint) = (read.GetProperty("totalCount").GetInt32(), read.GetProperty("fingerprint").GetString());
        var edited = read.GetProperty("transactions").EnumerateArray().First().Id();
        await api.Ok(api.Patch($"/api/transactions/{edited}", new { memo = "seen elsewhere" }));
        var before = await Rows(api);

        var response = await Bulk(api, new { action = "setCategory", categoryId = target, filter = new { category = food.ToString() }, expectedCount = shown, fingerprint });

        Assert.Equal("bulk_count_changed", await Code(response, HttpStatusCode.Conflict));
        var after = await Rows(api);
        foreach (var (id, was) in before) Assert.Equal((was.CategoryId, was.Revision), (after[id].CategoryId, after[id].Revision));
    }

    [Fact]
    public async Task The_fingerprint_covers_every_matched_row_whatever_the_page_and_holds_while_nothing_changes()
    {
        var (api, _, _, food, _) = await Household();
        string Print(JsonElement read) => read.GetProperty("fingerprint").GetString()!;
        var whole = Print(await api.Get($"/api/transactions?category={food}&limit=5000"));

        Assert.Equal(whole, Print(await api.Get($"/api/transactions?category={food}&limit=1")));
        Assert.Equal(whole, Print(await api.Get($"/api/transactions?category={food}&offset=2&limit=1")));
        Assert.Equal(whole, Print(await api.Get($"/api/transactions?category={food}")));
        Assert.NotEqual(whole, Print(await api.Get("/api/transactions")));
        // An empty list has a fingerprint too, and the write takes it.
        var none = await api.Get("/api/transactions?search=nothing-matches-this");
        var target = await api.NewCategory("Bf Empty");
        var result = await api.Ok(Bulk(api, new { action = "setCategory", categoryId = target, filter = new { search = "nothing-matches-this" }, expectedCount = 0, fingerprint = Print(none) }));
        Assert.Equal(0, result.GetProperty("changed").GetInt32());
    }

    [Fact]
    public async Task A_filter_needs_the_fingerprint_of_the_list_shown()
    {
        var (api, cash, _, _, _) = await Household();
        var target = await api.NewCategory("Bf No Print");
        var count = (await api.Get($"/api/transactions?accountId={cash}")).GetProperty("totalCount").GetInt32();

        var response = await Bulk(api, new { action = "setCategory", categoryId = target, filter = new { accountId = cash.ToString() }, expectedCount = count });

        var detail = await TestApi.Problem(response, HttpStatusCode.BadRequest);
        Assert.Equal("fingerprint is required with filter: the fingerprint of the list shown.", detail);
        Assert.DoesNotContain((await Rows(api)).Values, t => t.CategoryId == target);
    }

    // ---- What the filter form refuses ----

    [Fact]
    public async Task Another_action_with_a_filter_is_refused()
    {
        var (api, cash, _, _, _) = await Household();
        var before = await Rows(api);
        foreach (var action in new[] { "clear", "unclear", "delete" })
        {
            var response = await Bulk(api, new { action, filter = new { accountId = cash.ToString() }, expectedCount = 1, fingerprint = "stale" });
            Assert.Equal("bulk_filter_action", await Code(response, HttpStatusCode.BadRequest));
        }
        Assert.Equal(before.Count, (await Rows(api)).Count);
    }

    [Fact]
    public async Task Both_ids_and_a_filter_or_neither_is_refused_and_a_filter_needs_the_count_shown()
    {
        var (api, cash, _, food, _) = await Household();
        var row = await Add(api, cash, "2026-11-21", -100, food, "Either Or");
        var target = await api.NewCategory("Bf Either");

        await TestApi.Problem(await Bulk(api, new { action = "setCategory", categoryId = target, ids = new[] { row }, filter = new { accountId = cash.ToString() }, expectedCount = 1, fingerprint = "stale" }), HttpStatusCode.BadRequest);
        await TestApi.Problem(await Bulk(api, new { action = "setCategory", categoryId = target, ids = Array.Empty<Guid>(), filter = new { } , expectedCount = 0, fingerprint = "stale" }), HttpStatusCode.BadRequest);
        await TestApi.Problem(await Bulk(api, new { action = "setCategory", categoryId = target }), HttpStatusCode.BadRequest);
        await TestApi.Problem(await Bulk(api, new { action = "setCategory", categoryId = target, filter = new { accountId = cash.ToString() } }), HttpStatusCode.BadRequest);
        Assert.Equal(food, (await Rows(api))[row].CategoryId);
    }

    [Fact]
    public async Task A_filter_it_cannot_read_is_refused_in_the_reads_own_words()
    {
        var (api, _, _, _, _) = await Household();
        var target = await api.NewCategory("Bf Words");
        var unknown = Guid.NewGuid();
        var cases = new (string Query, object Filter)[]
        {
            ("category=Income", new { category = "Income" }),
            ("payeeId=nope", new { payeeId = "nope" }),
            ("from=2026-11-31", new { from = "2026-11-31" }),
            ("from=2026-11-20&to=2026-11-01", new { from = "2026-11-20", to = "2026-11-01" }),
            ("attention=yes", new { attention = "yes" }),
            ("transfers=none", new { transfers = "none" }),
            ("search=" + new string('a', 201), new { search = new string('a', 201) }),
            ($"category={unknown}", new { category = unknown.ToString() }),
            ($"payeeId={unknown}", new { payeeId = unknown.ToString() }),
            ($"accountId={unknown}", new { accountId = unknown.ToString() }),
        };
        foreach (var (query, filter) in cases)
        {
            var read = await api.GetResponse("/api/transactions?" + query);
            var write = await Bulk(api, new { action = "setCategory", categoryId = target, filter, expectedCount = 0, fingerprint = "stale" });
            Assert.False(read.IsSuccessStatusCode, query);
            Assert.Equal(await Refusal(read), await Refusal(write));
        }
    }

    [Fact]
    public async Task Another_budgets_rows_are_never_matched()
    {
        var (api, _, _, _, _) = await Household();
        var other = await NewBudget();
        var theirs = await other.CreateAccount("Bf Theirs");
        var theirFood = await other.NewCategory("Bf Their Food");
        var theirRow = await Add(other, theirs, "2026-11-05", -100, theirFood, "Their Shop");
        var target = await api.NewCategory("Bf Mine Only");
        var (shown, fingerprint) = await Shown(api, "/api/transactions?search=shop");

        await api.Ok(Bulk(api, new { action = "setCategory", categoryId = target, filter = new { search = "shop" }, expectedCount = shown, fingerprint }));

        Assert.Equal(theirFood, (await Rows(other))[theirRow].CategoryId);
    }
}

/// <summary>
/// The filter form at the screen's size: its 5,000-row cap, and one undo step that holds every row it changed. Each test has a
/// fresh database (<see cref="UndoApp"/>), with the rows stored directly. All names and figures are invented.
/// </summary>
public class BulkFilterLargeTests(ITestOutputHelper output)
{
    private static async Task<List<Guid>> StoreRows(UndoApp app, Guid cash, Guid food, int count)
    {
        var ids = new List<Guid>();
        await app.WithDbAsync(async db =>
        {
            for (var i = 0; i < count; i++)
            {
                var row = new Transaction
                {
                    AccountId = cash, Date = new DateOnly(2026, 11, 10), AmountCents = -1 - i, CategoryId = food, Memo = $"row {i}",
                    State = i % 3 == 0 ? TransactionState.Cleared : TransactionState.Uncleared, CreatedAt = DateTimeOffset.UnixEpoch.AddSeconds(i),
                };
                db.Add(row);
                ids.Add(row.Id);
            }
            await db.SaveChangesAsync();
        });
        return ids;
    }

    [Fact]
    public async Task More_than_five_thousand_matching_rows_are_refused_and_nothing_changes()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync();
        await StoreRows(app, cash, food, TransactionQueries.MaxPageSize + 1);
        var target = await app.Api.NewCategory("Big Target");
        var before = await app.StateAsync();

        var response = await app.Api.Post("/api/transactions/bulk",
            new { action = "setCategory", categoryId = target, filter = new { category = food.ToString() }, expectedCount = TransactionQueries.MaxPageSize + 1, fingerprint = "stale" });

        var detail = await UndoApp.Refused(response, HttpStatusCode.BadRequest, "bulk_too_many");
        Assert.Contains("5,000", detail);
        Assert.Equal(before, await app.StateAsync());
    }

    [Fact]
    public async Task Five_thousand_rows_changed_by_a_filter_are_one_undo_step_that_puts_every_row_back()
    {
        using var app = new UndoApp();
        var (cash, food) = await app.HouseholdAsync();
        await StoreRows(app, cash, food, TransactionQueries.MaxPageSize);
        var target = await app.Api.NewCategory("Big Target");
        var before = await app.StateAsync();
        var stepsBefore = 0;
        await app.WithDbAsync(async db => stepsBefore = await db.Set<Budgeting.Api.Undo.UndoStep>().CountAsync());

        var fingerprint = (await app.Api.Get($"/api/transactions?category={food}&limit=1")).GetProperty("fingerprint").GetString();
        var result = await app.Api.Ok(app.Api.Post("/api/transactions/bulk",
            new { action = "setCategory", categoryId = target, filter = new { category = food.ToString() }, expectedCount = TransactionQueries.MaxPageSize, fingerprint }));

        Assert.Equal(TransactionQueries.MaxPageSize, result.GetProperty("changed").GetInt32());
        var step = UndoApp.StepOf(result);
        var size = 0;
        await app.WithDbAsync(async db =>
        {
            Assert.Equal(stepsBefore + 1, await db.Set<Budgeting.Api.Undo.UndoStep>().CountAsync());
            size = (await db.Set<Budgeting.Api.Undo.UndoStep>().AsNoTracking().SingleAsync(s => s.Id == step)).Rows.Length;
        });
        output.WriteLine($"One step of {TransactionQueries.MaxPageSize} rows holds {size:N0} characters.");
        Assert.Equal(TransactionQueries.MaxPageSize, (await app.Api.Get($"/api/transactions?category={target}")).GetProperty("totalCount").GetInt32());

        var started = DateTime.UtcNow;
        await app.Undo(step);
        output.WriteLine($"Undo took {(DateTime.UtcNow - started).TotalSeconds:N1} s.");
        Assert.Equal(before, await app.StateAsync());
        await app.Redo(step);
        Assert.Equal(TransactionQueries.MaxPageSize, (await app.Api.Get($"/api/transactions?category={target}")).GetProperty("totalCount").GetInt32());
    }
}

/// <summary>
/// The filter form decides on the filter's read, so it writes with the revisions that read saw: a matched row edited or
/// deleted after the read, before the rows are loaded or before they are saved, refuses the whole change (409
/// <c>bulk_count_changed</c>) and the other edit stands. Each test has its own host, since it adds an interceptor.
/// </summary>
public sealed class BulkFilterRaceTests : IDisposable
{
    private readonly TestHost _host = new();
    private readonly RaceBeforeSave _beforeSave = new();
    private readonly BeforeLoadNaming _beforeLoad = new();
    private readonly TestApi _api;

    public BulkFilterRaceTests()
    {
        _host.Interceptors.Add(_beforeSave);
        _host.Interceptors.Add(_beforeLoad);
        _api = new TestApi(_host.CreateClient());
    }

    public void Dispose() => _host.Dispose();

    /// <summary>Runs <see cref="Race"/> once, before the first command with a parameter naming <see cref="Id"/>: the bulk's load of its rows.</summary>
    private sealed class BeforeLoadNaming : DbCommandInterceptor
    {
        public Guid Id { get; set; }
        public Func<Task>? Race { get; set; }
        public bool Ran { get; private set; }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (!Ran && Race is not null && command.Parameters.Cast<DbParameter>().Any(p => p.Value?.ToString()?.Contains(Id.ToString(), StringComparison.OrdinalIgnoreCase) == true))
            {
                Ran = true;
                await Race();
            }
            return result;
        }
    }

    private async Task<(Guid Food, Guid Fuel, Guid Target, Guid First, Guid Second, (int Count, string Fingerprint) Shown)> Arrange()
    {
        var food = await _api.NewCategory("Race Food");
        var fuel = await _api.NewCategory("Race Fuel");
        var target = await _api.NewCategory("Race Target");
        var cash = await _api.CreateAccount("Race Cash", openingCents: 100000);
        var first = (await _api.CreateTransaction(new { accountId = cash, date = "2026-11-05", amountCents = -1000, categoryId = food, payeeName = "Race Shop" })).Id();
        var second = (await _api.CreateTransaction(new { accountId = cash, date = "2026-11-06", amountCents = -2000, categoryId = food, payeeName = "Race Shop" })).Id();
        var read = await _api.Get($"/api/transactions?category={food}");
        return (food, fuel, target, first, second, (read.GetProperty("totalCount").GetInt32(), read.GetProperty("fingerprint").GetString()!));
    }

    private async Task<Transaction?> Stored(Guid id)
    {
        Transaction? row = null;
        await _host.WithDbAsync(async db => row = await db.Set<Transaction>().AsNoTracking().SingleOrDefaultAsync(t => t.Id == id));
        return row;
    }

    private Task<HttpResponseMessage> ChangeAll(Guid food, Guid target, (int Count, string Fingerprint) shown) => _api.Post("/api/transactions/bulk",
        new { action = "setCategory", categoryId = target, filter = new { category = food.ToString() }, expectedCount = shown.Count, fingerprint = shown.Fingerprint });

    private static async Task Refused409(HttpResponseMessage response)
    {
        await TestApi.Problem(response, HttpStatusCode.Conflict);
        Assert.Equal("bulk_count_changed", JsonNode.Parse(await response.Content.ReadAsStringAsync())!["code"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("before the rows are loaded")]
    [InlineData("before the save")]
    public async Task A_matched_row_edited_out_of_the_filter_after_the_read_refuses_and_the_edit_stands(string when)
    {
        var (food, fuel, target, first, second, shown) = await Arrange();
        Func<Task> race = async () => await _api.Ok(_api.Patch($"/api/transactions/{second}", new { categoryId = fuel }));
        if (when == "before the save") { _beforeSave.When = db => db.ChangeTracker.Entries<Transaction>().Any(e => e.State == EntityState.Modified && e.Entity.CategoryId == target); _beforeSave.Race = race; }
        else { _beforeLoad.Id = first; _beforeLoad.Race = race; }

        await Refused409(await ChangeAll(food, target, shown));

        Assert.True(_beforeSave.Ran || _beforeLoad.Ran);
        Assert.Equal(food, (await Stored(first))!.CategoryId);
        Assert.Equal(fuel, (await Stored(second))!.CategoryId);
    }

    [Theory]
    [InlineData("before the rows are loaded")]
    [InlineData("before the save")]
    public async Task A_matched_row_deleted_after_the_read_refuses_and_nothing_is_saved(string when)
    {
        var (food, _, target, first, second, shown) = await Arrange();
        Func<Task> race = async () => await _api.Ok(_api.Delete($"/api/transactions/{second}"));
        if (when == "before the save") { _beforeSave.When = db => db.ChangeTracker.Entries<Transaction>().Any(e => e.State == EntityState.Modified && e.Entity.CategoryId == target); _beforeSave.Race = race; }
        else { _beforeLoad.Id = first; _beforeLoad.Race = race; }

        await Refused409(await ChangeAll(food, target, shown));

        Assert.True(_beforeSave.Ran || _beforeLoad.Ran);
        Assert.Equal(food, (await Stored(first))!.CategoryId);
        Assert.Null(await Stored(second));
    }
}
