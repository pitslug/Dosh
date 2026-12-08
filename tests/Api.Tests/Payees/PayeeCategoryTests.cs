using System.Text.Json;
using System.Text.Json.Nodes;
using Budgeting.Api.Payees;
using Budgeting.Api.Tests.BankFeed;
using Budgeting.Api.Tests.Budgets;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Payees;

/// <summary>
/// The payee's category (docs/SPEC.md 4.12, "The payee's category"): one rule, <see cref="PayeeCategory"/>, for a bank feed row
/// arriving on a payee, an HTTP ingest row, and a waiting row a payee rule moves to a payee: the first of the payee's Suggested
/// answers (its used categories, most used first, then its set category) that the account takes. A payee whose history came
/// from the YNAB importer has no set category (<see cref="Payee.LastCategoryId"/>), so its history is what counts. All names and
/// figures are invented.
/// </summary>
public class PayeeCategoryTests
{
    private const string Bank = "acct-payee-category";

    private static JsonObject Fed(string id, string merchant, string amount = "-12.34", string posted = "2026-11-02T01:00:00Z")
    {
        var t = StubOpenfeed.Transaction(id, amount: amount);
        t["postedDateTime"] = posted;
        t["merchantName"] = merchant;
        return t;
    }

    private sealed record Fixture(BankFeedApp App, TestApi Api, Guid Account, Guid Connection);

    private static async Task<Fixture> StartAsync(BankFeedApp app)
    {
        var api = new TestApi(app.Client());
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        await PullKit.LinkAsync(app, connection, account, Bank);
        return new Fixture(app, api, account, connection);
    }

    private static async Task PullAsync(Fixture f, params JsonObject[] rows)
    {
        f.App.Openfeed.TransactionPages.Clear();
        f.App.Openfeed.TransactionPages.Add([.. rows]);
        await PullKit.PullAsync(f.App, f.Connection);
    }

    /// <summary>
    /// A confirmed payee with history as the YNAB importer leaves it: approved rows on <paramref name="account"/>, one per entry of
    /// <paramref name="history"/> (a category, or null for income), and no set category unless <paramref name="set"/> is given.
    /// </summary>
    private static async Task<Guid> HistoryPayeeAsync(BankFeedApp app, Guid account, string name, Guid?[] history, Guid? set = null)
    {
        var payee = new Payee { Name = name, LastCategoryId = set };
        await app.DbIn(async db =>
        {
            db.Add(payee);
            db.Add(new PayeeName { PayeeId = payee.Id, Name = name, NormalisedName = Payee.Normalise(name) });
            for (var i = 0; i < history.Length; i++)
                db.Add(new Transaction
                {
                    AccountId = account, Date = new DateOnly(2026, 10, 1 + i), AmountCents = history[i] is null ? 5000 : -1000 - i, PayeeId = payee.Id,
                    CategoryId = history[i], IsIncome = history[i] is null, Memo = "", State = TransactionState.Cleared,
                    ImportId = "ynab:" + Guid.NewGuid(), CreatedAt = Budgeting.Api.Data.Timestamps.ToMicroseconds(DateTimeOffset.UtcNow),
                });
            await db.SaveChangesAsync();
        });
        return payee.Id;
    }

    private static async Task AddRuleAsync(BankFeedApp app, PayeeRuleKind kind, string text, Guid payeeId) =>
        await app.DbIn(async db =>
        {
            db.Add(PayeeRuleArrivalTests.Rule(kind, text, payeeId));
            await db.SaveChangesAsync();
        });

    private static async Task<Transaction> FedRowAsync(Fixture f, string id) =>
        Assert.Single(await PullKit.RowsAsync(f.App, f.Account), r => r.ImportId == Budgeting.Api.BankFeed.FeedRows.ImportIdFor(Bank, id));

    private static async Task<Transaction> RowAsync(BankFeedApp app, Guid id)
    {
        Transaction? row = null;
        await app.DbIn(async db => row = await db.Set<Transaction>().AsNoTracking().SingleAsync(t => t.Id == id));
        return row!;
    }

    // ---------------------------------------------------------------- arrival

    [Fact]
    public async Task A_fed_row_a_rule_gives_a_payee_with_imported_history_and_no_set_category_takes_its_most_used_category()
    {
        await using var app = BankFeedApp.Start();
        var f = await StartAsync(app);
        var groceries = await f.Api.NewCategory(BudgetKit.Name("Groceries"));
        var household = await f.Api.NewCategory(BudgetKit.Name("Household"));
        var target = await HistoryPayeeAsync(app, f.Account, "Invented Target", [household, groceries, groceries]);
        await AddRuleAsync(app, PayeeRuleKind.Contains, "INVENTED TARGET", target);

        await PullAsync(f, Fed("tx-1", "INVENTED TARGET 0042 NOWHERE"));

        // What the register's search says about the payee: Suggested starts with Groceries, the edit row's fill.
        var found = (await f.Api.Get("/api/payees?query=Invented%20Target")).EnumerateArray().Single();
        Assert.Equal(groceries, found.GetProperty("usedCategories")[0].GetProperty("categoryId").GetGuid());
        Assert.Equal(JsonValueKind.Null, found.GetProperty("lastCategoryId").ValueKind);
        var row = await FedRowAsync(f, "tx-1");
        Assert.Equal((target, groceries), (row.PayeeId, row.CategoryId));
        var shown = await f.Api.Transaction(f.Account, row.Id);
        Assert.Equal(groceries, shown.GetProperty("categoryId").GetGuid());
    }

    [Fact]
    public async Task A_fed_row_whose_name_a_payee_answers_to_takes_the_payees_most_used_category_over_its_set_one()
    {
        await using var app = BankFeedApp.Start();
        var f = await StartAsync(app);
        var groceries = await f.Api.NewCategory(BudgetKit.Name("Groceries"));
        var household = await f.Api.NewCategory(BudgetKit.Name("Household"));
        await HistoryPayeeAsync(app, f.Account, "Invented Grocer", [groceries, groceries], set: household);

        await PullAsync(f, Fed("tx-1", "Invented Grocer"));

        Assert.Equal(groceries, (await FedRowAsync(f, "tx-1")).CategoryId);
    }

    [Fact]
    public async Task A_payee_with_no_history_gives_its_set_category()
    {
        await using var app = BankFeedApp.Start();
        var f = await StartAsync(app);
        var household = await f.Api.NewCategory(BudgetKit.Name("Household"));
        await HistoryPayeeAsync(app, f.Account, "Invented Hardware", [], set: household);

        await PullAsync(f, Fed("tx-1", "Invented Hardware"));

        Assert.Equal(household, (await FedRowAsync(f, "tx-1")).CategoryId);
    }

    [Fact]
    public async Task A_hidden_category_or_one_with_line_items_is_passed_over_for_the_next_answer()
    {
        await using var app = BankFeedApp.Start();
        var f = await StartAsync(app);
        var hidden = await f.Api.NewCategory(BudgetKit.Name("Old"));
        var parent = await f.Api.NewCategory(BudgetKit.Name("Parent"));
        var next = await f.Api.NewCategory(BudgetKit.Name("Next"));
        await HistoryPayeeAsync(app, f.Account, "Invented Florist", [hidden, hidden, hidden, parent, parent, next]);
        await app.DbIn(async db =>
        {
            var old = await db.Set<Budgeting.Api.Categories.Category>().SingleAsync(c => c.Id == hidden);
            old.IsHidden = true;
            var holder = await db.Set<Budgeting.Api.Categories.Category>().SingleAsync(c => c.Id == parent);
            db.Add(new Budgeting.Api.Categories.Category { GroupId = holder.GroupId, ParentId = parent, Name = BudgetKit.Name("Line item") });
            await db.SaveChangesAsync();
        });

        await PullAsync(f, Fed("tx-1", "Invented Florist"));

        Assert.Equal(next, (await FedRowAsync(f, "tx-1")).CategoryId);
    }

    [Fact]
    public async Task A_hidden_set_category_gives_nothing()
    {
        await using var app = BankFeedApp.Start();
        var f = await StartAsync(app);
        var old = await f.Api.NewCategory(BudgetKit.Name("Old"));
        await HistoryPayeeAsync(app, f.Account, "Invented Antiques", [], set: old);
        await app.DbIn(async db =>
        {
            (await db.Set<Budgeting.Api.Categories.Category>().SingleAsync(c => c.Id == old)).IsHidden = true;
            await db.SaveChangesAsync();
        });

        await PullAsync(f, Fed("tx-1", "Invented Antiques"));

        Assert.Null((await FedRowAsync(f, "tx-1")).CategoryId);
    }

    [Fact]
    public async Task Income_at_the_top_makes_a_cash_row_income_and_a_card_takes_the_next_category()
    {
        await using var app = BankFeedApp.Start();
        var f = await StartAsync(app);
        var bonus = await f.Api.NewCategory(BudgetKit.Name("Bonus"));
        await HistoryPayeeAsync(app, f.Account, "Invented Employer", [null, null, bonus]);
        var card = await f.Api.CreateAccount(BudgetKit.Name("Card"), "credit");

        await PullAsync(f, Fed("tx-1", "Invented Employer", amount: "50.00"));
        var onCard = (await f.Api.Ingest(card, new { importId = "http:card-1", date = "2026-11-06", amountCents = 2000, payeeName = "Invented Employer" }))
            .GetProperty("results")[0].GetProperty("transactionId").GetGuid();

        var row = await FedRowAsync(f, "tx-1");
        Assert.Equal(((Guid?)null, true), (row.CategoryId, row.IsIncome));
        var cardRow = await RowAsync(app, onCard);
        Assert.Equal(((Guid?)bonus, false), (cardRow.CategoryId, cardRow.IsIncome));
    }

    [Fact]
    public async Task A_payment_category_is_passed_over_on_a_card()
    {
        await using var app = BankFeedApp.Start();
        var f = await StartAsync(app);
        var card = await f.Api.CreateAccount(BudgetKit.Name("Card"), "credit");
        Guid payment = Guid.Empty;
        await app.DbIn(async db => payment = await db.Set<Budgeting.Api.Categories.Category>()
            .Where(c => c.Kind != Budgeting.Api.Categories.CategoryKind.Normal).Select(c => c.Id).FirstAsync());
        var fuel = await f.Api.NewCategory(BudgetKit.Name("Fuel"));
        await HistoryPayeeAsync(app, f.Account, "Invented Servo", [payment, payment, fuel]);

        var onCard = (await f.Api.Ingest(card, new { importId = "http:card-1", date = "2026-11-06", amountCents = -2000, payeeName = "Invented Servo" }))
            .GetProperty("results")[0].GetProperty("transactionId").GetGuid();

        Assert.Equal(fuel, (await RowAsync(app, onCard)).CategoryId);
    }

    // ---------------------------------------------------------------- moved by a rule

    [Fact]
    public async Task Waiting_rows_a_hand_made_rule_moves_take_the_new_payees_category_and_a_row_with_one_keeps_it()
    {
        await using var app = BankFeedApp.Start();
        var f = await StartAsync(app);
        var groceries = await f.Api.NewCategory(BudgetKit.Name("Groceries"));
        var mine = await f.Api.NewCategory(BudgetKit.Name("Mine"));
        var target = await HistoryPayeeAsync(app, f.Account, "Invented Target", [groceries, groceries]);
        await PullAsync(f, Fed("tx-1", "INVENTED TARGET 0042"), Fed("tx-2", "INVENTED TARGET 0042", amount: "-3.00"), Fed("tx-3", "INVENTED TARGET 0042", amount: "-4.00"));
        var edited = await FedRowAsync(f, "tx-1");
        var keeps = await FedRowAsync(f, "tx-3");
        // A category the person gave a waiting row stays.
        await f.Api.Ok(f.Api.Patch($"/api/transactions/{keeps.Id}", new { categoryId = mine }));

        var answer = await f.Api.Ok(f.Api.Patch($"/api/transactions/{edited.Id}", new { payeeName = "Invented Target" }));

        Assert.Equal(2, answer.GetProperty("ruleMade").GetProperty("moved").GetInt32());
        var moved = await FedRowAsync(f, "tx-2");
        Assert.Equal((target, groceries, true), (moved.PayeeId, moved.CategoryId, moved.NeedsApproval));
        var kept = await FedRowAsync(f, "tx-3");
        Assert.Equal((target, mine), (kept.PayeeId, kept.CategoryId));

        // Undo puts the moved row back as it was: its provisional payee and no category.
        await f.Api.Ok(f.Api.Post($"/api/undo-steps/{Budgeting.Api.Tests.Undo.UndoApp.StepOf(answer)}/undo", null));
        var undone = await FedRowAsync(f, "tx-2");
        Assert.Equal((edited.PayeeId, (Guid?)null), (undone.PayeeId, undone.CategoryId));
    }

    [Fact]
    public async Task Waiting_rows_a_rule_added_in_the_payees_window_moves_take_the_payees_category()
    {
        await using var app = BankFeedApp.Start();
        var f = await StartAsync(app);
        var groceries = await f.Api.NewCategory(BudgetKit.Name("Groceries"));
        var target = await HistoryPayeeAsync(app, f.Account, "Invented Target", [groceries]);
        await PullAsync(f, Fed("tx-1", "INVENTED TARGET 0042"), Fed("tx-2", "INVENTED TARGET 0077", amount: "-3.00"));

        var answer = await f.Api.Ok(f.Api.Post($"/api/payees/{target}/rules", new { kind = "contains", text = "INVENTED TARGET" }));

        Assert.Equal(2, answer.GetProperty("applied").GetInt32());
        foreach (var id in new[] { "tx-1", "tx-2" })
        {
            var row = await FedRowAsync(f, id);
            Assert.Equal((target, groceries), (row.PayeeId, row.CategoryId));
        }
    }

    [Fact]
    public async Task A_split_row_a_rule_moves_keeps_its_lines_and_takes_no_category()
    {
        await using var app = BankFeedApp.Start();
        var f = await StartAsync(app);
        var groceries = await f.Api.NewCategory(BudgetKit.Name("Groceries"));
        var mine = await f.Api.NewCategory(BudgetKit.Name("Mine"));
        var target = await HistoryPayeeAsync(app, f.Account, "Invented Target", [groceries]);
        await PullAsync(f, Fed("tx-1", "INVENTED TARGET 0042"));
        var split = await FedRowAsync(f, "tx-1");
        await f.Api.Ok(f.Api.Patch($"/api/transactions/{split.Id}",
            new { splits = new[] { new { categoryId = mine, amountCents = -1000 }, new { categoryId = mine, amountCents = -234 } } }));

        await f.Api.Ok(f.Api.Post($"/api/payees/{target}/rules", new { kind = "contains", text = "INVENTED TARGET" }));

        var row = await FedRowAsync(f, "tx-1");
        Assert.Equal((target, (Guid?)null), (row.PayeeId, row.CategoryId));
    }

    [Fact]
    public async Task Adding_a_rule_reads_the_same_number_of_times_however_many_rows_it_moves()
    {
        await using var app = BankFeedApp.Start();
        var f = await StartAsync(app);
        var groceries = await f.Api.NewCategory(BudgetKit.Name("Groceries"));
        async Task<int> ReadsAsync(int rows, string tag)
        {
            var target = await HistoryPayeeAsync(app, f.Account, $"Invented Target {tag}", [groceries]);
            await PullAsync(f, [.. Enumerable.Range(0, rows).Select(i => Fed($"{tag}-{i}", $"RAW {tag} {i}", amount: $"-{i + 1}.00"))]);
            app.Queries.Start();
            var answer = await f.Api.Ok(f.Api.Post($"/api/payees/{target}/rules", new { kind = "contains", text = $"RAW {tag}" }));
            var reads = app.Queries.Reads;
            app.Queries.On = false;
            Assert.Equal(rows, answer.GetProperty("applied").GetInt32());
            Assert.All(await PullKit.RowsAsync(app, f.Account), r => Assert.True(r.PayeeId != target || r.CategoryId == groceries, "A moved row took no category."));
            return reads;
        }

        var few = await ReadsAsync(3, "few");
        var many = await ReadsAsync(30, "many");

        Assert.Equal(few, many);
    }
}
