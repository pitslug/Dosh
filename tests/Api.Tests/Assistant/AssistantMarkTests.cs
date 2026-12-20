using System.Net;
using System.Text.Json;
using Budgeting.Api.Accounts;
using Budgeting.Api.Assistant;
using Budgeting.Api.Data;
using Budgeting.Api.Tests.Auth;
using Budgeting.Api.Tests.Budgets;
using Budgeting.Api.Tests.Ingest;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Assistant;

/// <summary>
/// The assistant's mark (docs/SPEC.md 4.42, "The mark"): when it shows, how register rows carry it, All accounts' filter and count,
/// and Checked. Marks are seeded straight into the database; the tools that write them come later. All names and figures are invented.
/// </summary>
public class AssistantMarkTests
{
    internal static readonly DateOnly On = new(2026, 11, 20);

    /// <summary>A bank feed row as the importer stores one, waiting or approved.</summary>
    internal static async Task<Guid> BankRowAsync(IServiceProvider services, Guid account, Guid? category, bool waiting, Guid? budgetId = null,
        string payee = "Invented Corner Shop", long amountCents = -2500) =>
        (await ImportKit.AddAsync(services, ImportKit.Plain(account, "bank-feed:" + Guid.NewGuid().ToString("N"), amountCents, category,
            waiting ? TransactionState.Uncleared : TransactionState.Cleared, waiting, payee), budgetId: budgetId)).TransactionId!.Value;

    /// <summary>A mark for the row as it stands now, as the assistant's tools leave one.</summary>
    internal static async Task<AssistantMark> MarkAsync(IServiceProvider services, Guid rowId, bool gaveCategory, bool approved, Guid? budgetId = null)
    {
        AssistantMark? mark = null;
        await TestHost.InBudgetAsync(services, async db =>
        {
            var row = await db.Set<Transaction>().SingleAsync(t => t.Id == rowId);
            mark = AssistantMark.For(row, gaveCategory, approved, On);
            db.Add(mark);
            await db.SaveChangesAsync();
        }, budgetId);
        return mark!;
    }

    private static JsonElement? MarkOf(JsonElement row) =>
        row.TryGetProperty("assistantMark", out var m) && m.ValueKind != JsonValueKind.Null ? m : null;

    private static Task<HttpResponseMessage> CheckedAsync(TestApi api, IEnumerable<Guid> markIds) =>
        api.Post("/api/transactions/assistant-checked", new { markIds });

    private static async Task<List<AssistantMark>> MarksAsync(TestHost host, Guid? budgetId = null)
    {
        var marks = new List<AssistantMark>();
        await host.WithDbAsync(async db => marks = await db.Set<AssistantMark>().AsNoTracking().ToListAsync(), budgetId);
        return marks;
    }

    // ---------------------------------------------------------------- the rule

    [Fact]
    public async Task Shows_and_its_query_agree_over_every_state_of_row_and_mark()
    {
        using var host = new TestHost();
        var api = new TestApi(host.CreateClient());
        var account = await api.CreateAccount(BudgetKit.Name("Everyday"));
        var other = await api.CreateAccount(BudgetKit.Name("Saver"));
        var x = await api.NewCategory(BudgetKit.Name("Groceries"));
        var y = await api.NewCategory(BudgetKit.Name("Household"));

        (Guid?, bool)[] rowEffects = [(null, false), (x, false), (y, false), (null, true)];
        (Guid?, bool)[] markEffects = [(null, false), (x, false), (null, true)];
        // A transfer leg, and rows with only one of its two fields, so each clause of the rule is needed on its own.
        string[] kinds = ["plain", "split", "line", "transfer", "accountOnly", "pairOnly"];
        var day = new DateOnly(2026, 11, 2);
        await host.WithDbAsync(async db =>
        {
            foreach (var kind in kinds)
                foreach (var (rowCategory, rowIncome) in rowEffects)
                    foreach (var waiting in new[] { true, false })
                        foreach (var (markCategory, markIncome) in markEffects)
                            foreach (var approved in new[] { true, false })
                                foreach (var gave in new[] { true, false })
                                {
                                    Transaction Row() => new()
                                    {
                                        AccountId = account, Date = day, AmountCents = -100, CategoryId = rowCategory, IsIncome = rowIncome, Memo = "",
                                        State = waiting ? TransactionState.Uncleared : TransactionState.Cleared, NeedsApproval = waiting,
                                        CreatedAt = Timestamps.ToMicroseconds(DateTimeOffset.UtcNow),
                                    };
                                    var row = Row();
                                    var marked = row;
                                    if (kind is "transfer" or "accountOnly") row.TransferAccountId = other;
                                    if (kind is "transfer" or "pairOnly") row.TransferPairId = Guid.NewGuid();
                                    db.Add(row);
                                    if (kind is "split" or "line")
                                    {
                                        var line = Row();
                                        line.SplitParentId = row.Id;
                                        db.Add(line);
                                        if (kind == "line") marked = line;
                                    }
                                    db.Add(new AssistantMark
                                    {
                                        TransactionId = marked.Id, CategoryId = markCategory, IsIncome = markIncome, Approved = approved, GaveCategory = gave, On = On,
                                    });
                                }
            await db.SaveChangesAsync();
        });

        await host.WithDbAsync(async db =>
        {
            var rows = await db.Set<Transaction>().AsNoTracking().ToListAsync();
            var parents = rows.Where(t => t.SplitParentId is not null).Select(t => t.SplitParentId!.Value).ToHashSet();
            var byId = rows.ToDictionary(t => t.Id);
            var marks = await db.Set<AssistantMark>().AsNoTracking().ToListAsync();
            var inMemory = marks.Where(m => m.Shows(byId[m.TransactionId], parents.Contains(m.TransactionId))).Select(m => m.TransactionId).ToHashSet();
            var inSql = (await AssistantMark.Showing(db).Select(m => m.TransactionId).ToListAsync()).ToHashSet();
            Assert.Equal(kinds.Length * rowEffects.Length * 2 * markEffects.Length * 2 * 2, marks.Count);
            Assert.NotEmpty(inMemory);
            Assert.True(inMemory.Count < marks.Count / 4, $"{inMemory.Count} of {marks.Count} show.");
            Assert.Equal(inMemory.OrderBy(i => i), inSql.OrderBy(i => i));
        });
    }

    // ---------------------------------------------------------------- register rows

    [Fact]
    public async Task Register_rows_carry_the_mark_while_it_shows_and_say_what_the_assistant_did()
    {
        using var host = new TestHost();
        var api = new TestApi(host.CreateClient());
        var account = await api.CreateAccount(BudgetKit.Name("Everyday"));
        var food = await api.NewCategory(BudgetKit.Name("Groceries"));
        var categorised = await BankRowAsync(host.Services, account, food, waiting: true);
        var approved = await BankRowAsync(host.Services, account, food, waiting: false);
        var both = await BankRowAsync(host.Services, account, food, waiting: false);
        var plain = await BankRowAsync(host.Services, account, food, waiting: true);
        var hidden = await BankRowAsync(host.Services, account, food, waiting: true);
        var marks = new Dictionary<Guid, AssistantMark>
        {
            [categorised] = await MarkAsync(host.Services, categorised, gaveCategory: true, approved: false),
            [approved] = await MarkAsync(host.Services, approved, gaveCategory: false, approved: true),
            [both] = await MarkAsync(host.Services, both, gaveCategory: true, approved: true),
        };
        // A mark that says approved on a row that waits does not show (the row was sent back).
        await MarkAsync(host.Services, hidden, gaveCategory: false, approved: true);

        var register = (await api.Transactions(account)).EnumerateArray().ToDictionary(r => r.Id());
        var all = (await api.Get("/api/transactions")).GetProperty("transactions").EnumerateArray().ToDictionary(r => r.Id());
        foreach (var rows in new[] { register, all })
        {
            foreach (var (id, what) in new[] { (categorised, "categorised"), (approved, "approved"), (both, "both") })
            {
                var mark = MarkOf(rows[id]) ?? throw new Xunit.Sdk.XunitException($"No mark on the {what} row.");
                Assert.Equal((marks[id].Id, what, "2026-11-20"), (mark.GetProperty("id").GetGuid(), mark.Str("what"), mark.Str("on")));
            }
            Assert.Null(MarkOf(rows[plain]));
            Assert.Null(MarkOf(rows[hidden]));
        }
        // A write's answer reads its own row's mark.
        var answered = await api.Ok(api.Patch($"/api/transactions/{both}", new { memo = "kept" }));
        Assert.Equal("both", MarkOf(answered)!.Value.Str("what"));
    }

    [Fact]
    public async Task A_mark_outlives_a_reconcile_and_a_payee_merge()
    {
        using var host = new TestHost();
        var api = new TestApi(host.CreateClient());
        var account = await api.CreateAccount(BudgetKit.Name("Everyday"));
        var food = await api.NewCategory(BudgetKit.Name("Groceries"));
        var row = await BankRowAsync(host.Services, account, food, waiting: false, payee: "Invented Old Name");
        var mark = await MarkAsync(host.Services, row, gaveCategory: true, approved: true);

        var cleared = (await api.Account(account)).Cents("clearedBalanceCents");
        var reconciled = await api.Ok(api.Post($"/api/accounts/{account}/reconcile", new { bankBalanceCents = cleared, addBalancingTransaction = false }));
        Assert.True(reconciled.GetProperty("reconciled").GetBoolean());
        var after = await api.Transaction(account, row);
        Assert.Equal("reconciled", after.Str("state"));
        Assert.Equal(mark.Id, MarkOf(after)!.Value.GetProperty("id").GetGuid());

        var old = after.GetProperty("payeeId").GetGuid();
        var target = (await api.CreateTransaction(new { accountId = account, date = "2026-11-05", amountCents = -100, payeeName = "Invented New Name", categoryId = food }))
            .GetProperty("payeeId").GetGuid();
        await api.Ok(api.Post($"/api/payees/{old}/merge", new { intoId = target }));
        after = await api.Transaction(account, row);
        Assert.Equal(target, after.GetProperty("payeeId").GetGuid());
        Assert.Equal(mark.Id, MarkOf(after)!.Value.GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task A_mark_outlives_the_feed_taking_over_a_file_row()
    {
        const string bank = "acct-assistant-takeover";
        await using var app = BankFeed.BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var (account, connection, _) = await BankFeed.MatchKit.LinkedAsync(app, bank, BankFeed.MatchKit.Bank("tx-1", "2026-11-12", "-42.50"));
        var file = Assert.Single(await FileImport.FileKit.StoreAsync(app, account, FileImport.FileKit.Row(account, "2026-11-12", -4250, payee: "Invented File Shop")));
        await api.Ok(api.Patch($"/api/transactions/{file.Id}", new { categoryId = await api.Spending() }));
        var mark = await MarkAsync(app.Factory.Services, file.Id, gaveCategory: true, approved: false);

        await BankFeed.PullKit.PullAsync(app, connection);

        var after = await api.Transaction(account, file.Id);
        Assert.Equal(BankFeed.MatchKit.ImportIdOf(bank, "tx-1"), (await BankFeed.MatchKit.RowAsync(app, file.Id))!.ImportId);
        Assert.Equal(mark.Id, MarkOf(after)!.Value.GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task A_persons_decision_takes_the_mark_away()
    {
        using var host = new TestHost();
        var api = new TestApi(host.CreateClient());
        var account = await api.CreateAccount(BudgetKit.Name("Everyday"));
        var food = await api.NewCategory(BudgetKit.Name("Groceries"));
        var home = await api.NewCategory(BudgetKit.Name("Household"));

        var recategorised = await BankRowAsync(host.Services, account, food, waiting: true);
        await MarkAsync(host.Services, recategorised, gaveCategory: true, approved: false);
        var putBack = await BankRowAsync(host.Services, account, food, waiting: false);
        await MarkAsync(host.Services, putBack, gaveCategory: false, approved: true);
        var approvedByHand = await BankRowAsync(host.Services, account, food, waiting: true);
        await MarkAsync(host.Services, approvedByHand, gaveCategory: true, approved: false);
        var untouched = await BankRowAsync(host.Services, account, food, waiting: true);
        await MarkAsync(host.Services, untouched, gaveCategory: true, approved: false);

        await api.Ok(api.Patch($"/api/transactions/{recategorised}", new { categoryId = home }));
        var unclear = await api.Ok(api.Patch($"/api/transactions/{putBack}", new { state = "uncleared" }));
        Assert.True(unclear.GetProperty("needsApproval").GetBoolean());
        var approve = await api.Ok(api.Patch($"/api/transactions/{approvedByHand}", new { approveIfReady = true }));
        Assert.False(approve.GetProperty("needsApproval").GetBoolean());

        var rows = (await api.Transactions(account)).EnumerateArray().ToDictionary(r => r.Id());
        Assert.Null(MarkOf(rows[recategorised]));
        Assert.Null(MarkOf(rows[putBack]));
        Assert.Null(MarkOf(rows[approvedByHand]));
        Assert.NotNull(MarkOf(rows[untouched]));
        // Nothing but Checked removes a mark: the sent-back row's still says it was approved.
        Assert.Equal(4, (await MarksAsync(host)).Count);
    }

    // ---------------------------------------------------------------- All accounts

    [Fact]
    public async Task All_accounts_filters_to_the_rows_whose_mark_shows_and_counts_them_over_open_accounts_whatever_the_filters()
    {
        using var host = new TestHost();
        var api = new TestApi(host.CreateClient());
        var everyday = await api.CreateAccount(BudgetKit.Name("Everyday"));
        var saver = await api.CreateAccount(BudgetKit.Name("Saver"));
        var shut = await api.CreateAccount(BudgetKit.Name("Old"));
        var food = await api.NewCategory(BudgetKit.Name("Groceries"));
        var a = await BankRowAsync(host.Services, everyday, food, waiting: true);
        var b = await BankRowAsync(host.Services, saver, food, waiting: false);
        var notShown = await BankRowAsync(host.Services, everyday, food, waiting: true);
        var onClosed = await BankRowAsync(host.Services, shut, food, waiting: true);
        await BankRowAsync(host.Services, everyday, food, waiting: true);
        await MarkAsync(host.Services, a, gaveCategory: true, approved: false);
        await MarkAsync(host.Services, b, gaveCategory: false, approved: true);
        await MarkAsync(host.Services, notShown, gaveCategory: false, approved: true);
        await MarkAsync(host.Services, onClosed, gaveCategory: true, approved: false);
        await host.WithDbAsync(async db =>
        {
            (await db.Set<Account>().SingleAsync(x => x.Id == shut)).IsClosed = true;
            await db.SaveChangesAsync();
        });

        var filtered = await api.Get("/api/transactions?category=assistant");
        Assert.Equal(new[] { a, b }.OrderBy(i => i), filtered.GetProperty("transactions").EnumerateArray().Select(r => r.Id()).OrderBy(i => i));
        Assert.Equal(2, filtered.GetProperty("assistantCount").GetInt32());
        var narrowed = await api.Get($"/api/transactions?category=assistant&accountId={saver}");
        Assert.Equal(b, Assert.Single(narrowed.GetProperty("transactions").EnumerateArray()).Id());
        Assert.Equal(2, narrowed.GetProperty("assistantCount").GetInt32());
        Assert.Equal(2, (await api.Get($"/api/transactions?accountId={everyday}&category={food}")).GetProperty("assistantCount").GetInt32());
    }

    [Fact]
    public async Task A_marked_row_a_person_splits_or_turns_into_a_transfer_carries_no_mark_in_either_register()
    {
        using var host = new TestHost();
        var api = new TestApi(host.CreateClient());
        var account = await api.CreateAccount(BudgetKit.Name("Everyday"));
        var saver = await api.CreateAccount(BudgetKit.Name("Saver"));
        var food = await api.NewCategory(BudgetKit.Name("Groceries"));
        var home = await api.NewCategory(BudgetKit.Name("Household"));
        // Approved with no category, so after the edit only the split or the transfer can hide the mark: no category, not income,
        // not waiting, as the mark records.
        // Stored as such a row stands (the importer refuses to clear a row with no category; a starting balance row was one).
        var ids = new List<Guid>();
        await host.WithDbAsync(async db =>
        {
            for (var i = 0; i < 3; i++)
            {
                var row = new Transaction
                {
                    AccountId = account, Date = new DateOnly(2026, 11, 3 + i), AmountCents = -2500, Memo = "", State = TransactionState.Cleared,
                    ImportId = "bank-feed:" + Guid.NewGuid().ToString("N"), CreatedAt = Timestamps.ToMicroseconds(DateTimeOffset.UtcNow),
                };
                db.Add(row);
                ids.Add(row.Id);
            }
            await db.SaveChangesAsync();
        });
        var (split, transfer, kept) = (ids[0], ids[1], ids[2]);
        foreach (var id in new[] { split, transfer, kept }) await MarkAsync(host.Services, id, gaveCategory: false, approved: true);
        Assert.NotNull(MarkOf(await api.Transaction(account, split)));

        var splitAnswer = await api.Ok(api.Patch($"/api/transactions/{split}", new
        {
            splits = new[] { new { categoryId = food, amountCents = -1500 }, new { categoryId = home, amountCents = -1000 } },
        }));
        Assert.Equal((JsonValueKind.Null, false, false), (splitAnswer.GetProperty("categoryId").ValueKind, splitAnswer.GetProperty("isIncome").GetBoolean(),
            splitAnswer.GetProperty("needsApproval").GetBoolean()));
        Assert.Null(MarkOf(splitAnswer));
        var transferAnswer = await api.Ok(api.Patch($"/api/transactions/{transfer}", new { transferAccountId = saver }));
        Assert.Equal((JsonValueKind.Null, false), (transferAnswer.GetProperty("categoryId").ValueKind, transferAnswer.GetProperty("needsApproval").GetBoolean()));
        Assert.Null(MarkOf(transferAnswer));

        var register = (await api.Transactions(account)).EnumerateArray().ToDictionary(r => r.Id());
        var all = (await api.Get("/api/transactions")).GetProperty("transactions").EnumerateArray().ToDictionary(r => r.Id());
        foreach (var rows in new[] { register, all })
        {
            Assert.Null(MarkOf(rows[split]));
            Assert.Null(MarkOf(rows[transfer]));
            Assert.NotNull(MarkOf(rows[kept]));
        }
        Assert.Equal(1, (await api.Get("/api/transactions")).GetProperty("assistantCount").GetInt32());
    }

    // ---------------------------------------------------------------- Checked

    [Fact]
    public async Task Checked_removes_the_named_marks_of_this_budget_only_and_changes_no_transaction()
    {
        using var host = new TestHost();
        var api = new TestApi(host.CreateClient());
        var account = await api.CreateAccount(BudgetKit.Name("Everyday"));
        var food = await api.NewCategory(BudgetKit.Name("Groceries"));
        var one = await BankRowAsync(host.Services, account, food, waiting: true);
        var two = await BankRowAsync(host.Services, account, food, waiting: false);
        var kept = await BankRowAsync(host.Services, account, food, waiting: true);
        var first = await MarkAsync(host.Services, one, gaveCategory: true, approved: false);
        var second = await MarkAsync(host.Services, two, gaveCategory: false, approved: true);
        var third = await MarkAsync(host.Services, kept, gaveCategory: true, approved: false);

        var otherBudget = await BudgetKit.CreateBudgetAsync(api.Client, "Elsewhere");
        var otherApi = api.ForBudget(otherBudget);
        var otherAccount = await otherApi.CreateAccount(BudgetKit.Name("Theirs"));
        var otherRow = await BankRowAsync(host.Services, otherAccount, null, waiting: true, budgetId: otherBudget);
        var theirs = await MarkAsync(host.Services, otherRow, gaveCategory: false, approved: false, budgetId: otherBudget);

        List<Transaction> before = [];
        await host.WithDbAsync(async db => before = await db.Set<Transaction>().AsNoTracking().OrderBy(t => t.Id).ToListAsync());
        var steps = 0;
        await host.WithDbAsync(async db => steps = await db.Set<Budgeting.Api.Undo.UndoStep>().IgnoreQueryFilters().CountAsync());

        var answer = await api.Ok(CheckedAsync(api, [first.Id, second.Id, theirs.Id, Guid.NewGuid()]));
        Assert.Equal(2, answer.GetProperty("checked").GetInt32());
        Assert.Equal(third.Id, Assert.Single(await MarksAsync(host)).Id);
        Assert.Equal(theirs.Id, Assert.Single(await MarksAsync(host, otherBudget)).Id);
        List<Transaction> after = [];
        await host.WithDbAsync(async db => after = await db.Set<Transaction>().AsNoTracking().OrderBy(t => t.Id).ToListAsync());
        Assert.Equivalent(before, after);
        var stepsAfter = 0;
        await host.WithDbAsync(async db => stepsAfter = await db.Set<Budgeting.Api.Undo.UndoStep>().IgnoreQueryFilters().CountAsync());
        Assert.Equal(steps, stepsAfter);

        // Already gone is no error.
        Assert.Equal(0, (await api.Ok(CheckedAsync(api, [first.Id]))).GetProperty("checked").GetInt32());
    }

    [Fact]
    public async Task Checked_takes_one_to_5000_ids()
    {
        using var host = new TestHost();
        var api = new TestApi(host.CreateClient());
        await TestApi.Problem(await CheckedAsync(api, []), HttpStatusCode.BadRequest);
        await TestApi.Problem(await api.Post("/api/transactions/assistant-checked", new { }), HttpStatusCode.BadRequest);
        await TestApi.Problem(await CheckedAsync(api, Enumerable.Range(0, 5001).Select(_ => Guid.NewGuid())), HttpStatusCode.BadRequest);
        Assert.Equal(0, (await api.Ok(CheckedAsync(api, Enumerable.Range(0, 5000).Select(_ => Guid.NewGuid())))).GetProperty("checked").GetInt32());
    }

    [Fact]
    public async Task Checked_leaves_a_mark_the_assistant_wrote_since_it_was_read()
    {
        using var host = new TestHost();
        var api = new TestApi(host.CreateClient());
        var account = await api.CreateAccount(BudgetKit.Name("Everyday"));
        var food = await api.NewCategory(BudgetKit.Name("Groceries"));
        var row = await BankRowAsync(host.Services, account, food, waiting: true);
        var read = await MarkAsync(host.Services, row, gaveCategory: true, approved: false);
        var shown = MarkOf(await api.Transaction(account, row))!.Value.GetProperty("id").GetGuid();
        Assert.Equal(read.Id, shown);

        // The assistant approves it after the page read the mark.
        Guid newer = default;
        await host.WithDbAsync(async db =>
        {
            var stored = await db.Set<AssistantMark>().SingleAsync(m => m.TransactionId == row);
            var t = await db.Set<Transaction>().SingleAsync(x => x.Id == row);
            (t.State, t.NeedsApproval) = (TransactionState.Cleared, false);
            stored.Record(t, gaveCategory: true, approved: true, On);
            newer = stored.Id;
            await db.SaveChangesAsync();
        });

        Assert.Equal(0, (await api.Ok(CheckedAsync(api, [shown]))).GetProperty("checked").GetInt32());
        Assert.Equal(newer, Assert.Single(await MarksAsync(host)).Id);
    }

    [Fact]
    public async Task Checked_leaves_a_mark_written_between_its_own_read_and_its_delete()
    {
        using var host = new TestHost();
        var row = Guid.Empty;
        var newer = Guid.Empty;
        var hook = new SaveHook(db => db.ChangeTracker.Entries<AssistantMark>().Any(e => e.State == EntityState.Deleted), async () =>
            await host.WithDbAsync(async db =>
            {
                var stored = await db.Set<AssistantMark>().SingleAsync(m => m.TransactionId == row);
                stored.Record(await db.Set<Transaction>().SingleAsync(x => x.Id == row), gaveCategory: true, approved: false, On);
                newer = stored.Id;
                await db.SaveChangesAsync();
            }));
        host.Interceptors.Add(hook);
        var api = new TestApi(host.CreateClient());
        var account = await api.CreateAccount(BudgetKit.Name("Everyday"));
        var food = await api.NewCategory(BudgetKit.Name("Groceries"));
        row = await BankRowAsync(host.Services, account, food, waiting: true);
        var other = await BankRowAsync(host.Services, account, food, waiting: true);
        var read = await MarkAsync(host.Services, row, gaveCategory: true, approved: false);
        var goes = await MarkAsync(host.Services, other, gaveCategory: true, approved: false);

        var answer = await api.Ok(CheckedAsync(api, [read.Id, goes.Id]));
        Assert.True(hook.Ran);
        Assert.Equal(1, answer.GetProperty("checked").GetInt32());
        Assert.Equal(newer, Assert.Single(await MarksAsync(host)).Id);
    }

    [Fact]
    public async Task Checked_that_keeps_clashing_answers_409_and_removes_nothing()
    {
        using var host = new TestHost();
        var clashes = new ClashOnMarkDelete();
        host.Interceptors.Add(clashes);
        var api = new TestApi(host.CreateClient());
        var account = await api.CreateAccount(BudgetKit.Name("Everyday"));
        var food = await api.NewCategory(BudgetKit.Name("Groceries"));
        var row = await BankRowAsync(host.Services, account, food, waiting: true);
        var mark = await MarkAsync(host.Services, row, gaveCategory: true, approved: false);

        var response = await CheckedAsync(api, [mark.Id]);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal((HttpStatusCode.Conflict, "assistant_checked_busy", "Something changed while these were being checked. Try again."),
            (response.StatusCode, body.Str("code"), body.Str("detail")));
        Assert.Equal(6, clashes.Count);
        Assert.Equal(mark.Id, Assert.Single(await MarksAsync(host)).Id);
    }

    /// <summary>Every save that deletes a mark fails as a lost race would.</summary>
    private sealed class ClashOnMarkDelete : Microsoft.EntityFrameworkCore.Diagnostics.SaveChangesInterceptor
    {
        public int Count;

        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> SavingChangesAsync(
            Microsoft.EntityFrameworkCore.Diagnostics.DbContextEventData eventData, Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (eventData.Context is { } db && db.ChangeTracker.Entries<AssistantMark>().Any(e => e.State == EntityState.Deleted))
            {
                Interlocked.Increment(ref Count);
                throw new DbUpdateConcurrencyException("A clash made by the test.");
            }
            return ValueTask.FromResult(result);
        }
    }
}
