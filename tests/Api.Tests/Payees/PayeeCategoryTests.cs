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
/// answers (its used categories, in the order of the payee's choice: most used, the default, or last used) that the account
/// takes. Only history counts: no category is stored on a payee, so a payee with no history gives nothing. All names and figures
/// are invented.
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
    /// <paramref name="history"/> (a category, or null for income), the later ones dated later.
    /// </summary>
    private static async Task<Guid> HistoryPayeeAsync(BankFeedApp app, Guid account, string name, Guid?[] history)
    {
        var payee = new Payee { Name = name };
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
        Assert.Equal("mostUsed", found.Str("categoryChoice"));
        Assert.False(found.TryGetProperty("lastCategoryId", out _), "The search still names a stored category.");
        var row = await FedRowAsync(f, "tx-1");
        Assert.Equal((target, groceries), (row.PayeeId, row.CategoryId));
        var shown = await f.Api.Transaction(f.Account, row.Id);
        Assert.Equal(groceries, shown.GetProperty("categoryId").GetGuid());
    }

    [Fact]
    public async Task A_fed_row_takes_the_most_used_category_by_default_and_the_last_used_one_once_the_payee_is_set_to_it()
    {
        await using var app = BankFeedApp.Start();
        var f = await StartAsync(app);
        var groceries = await f.Api.NewCategory(BudgetKit.Name("Groceries"));
        var household = await f.Api.NewCategory(BudgetKit.Name("Household"));
        var grocer = await HistoryPayeeAsync(app, f.Account, "Invented Grocer", [groceries, groceries, household]);

        await PullAsync(f, Fed("tx-1", "Invented Grocer"));
        var first = await FedRowAsync(f, "tx-1");
        Assert.Equal(groceries, first.CategoryId);
        // The waiting row would count as the latest use; it goes, so only the history decides the next arrival.
        Assert.True((await f.Api.Delete($"/api/transactions/{first.Id}")).IsSuccessStatusCode);

        var changed = await f.Api.Ok(f.Api.Patch($"/api/payees/{grocer}", new { categoryChoice = "lastUsed" }));
        Assert.Equal("lastUsed", changed.Str("categoryChoice"));
        await PullAsync(f, Fed("tx-2", "Invented Grocer", amount: "-3.00", posted: "2026-11-03T01:00:00Z"));

        Assert.Equal(household, (await FedRowAsync(f, "tx-2")).CategoryId);
        var listed = (await f.Api.Get("/api/payees/all")).EnumerateArray().Single(p => p.Id() == grocer);
        Assert.Equal("lastUsed", listed.Str("categoryChoice"));
    }

    [Fact]
    public async Task Last_used_is_the_category_of_the_most_recently_dated_row_whatever_the_counts()
    {
        await using var app = BankFeedApp.Start();
        var f = await StartAsync(app);
        var groceries = await f.Api.NewCategory(BudgetKit.Name("Groceries"));
        var household = await f.Api.NewCategory(BudgetKit.Name("Household"));
        var grocer = await HistoryPayeeAsync(app, f.Account, "Invented Grocer", [groceries, groceries, household]);
        await f.Api.Ok(f.Api.Patch($"/api/payees/{grocer}", new { categoryChoice = "lastUsed" }));

        await PullAsync(f, Fed("tx-1", "Invented Grocer"));

        Assert.Equal(household, (await FedRowAsync(f, "tx-1")).CategoryId);
        var found = (await f.Api.Get("/api/payees?query=Invented%20Grocer")).EnumerateArray().Single();
        Assert.Equal([household, groceries], found.GetProperty("usedCategories").EnumerateArray().Select(u => u.GetProperty("categoryId").GetGuid()));
    }

    [Theory]
    [InlineData("household made later", 5, "00000000-0000-0000-0000-000000000001", "ffffffff-0000-0000-0000-000000000001", true)]
    [InlineData("groceries made later", -5, "00000000-0000-0000-0000-000000000001", "ffffffff-0000-0000-0000-000000000001", false)]
    [InlineData("made at once, household's row id larger", 0, "ffffffff-0000-0000-0000-000000000001", "00000000-0000-0000-0000-000000000001", true)]
    [InlineData("made at once, groceries' row id larger", 0, "00000000-0000-0000-0000-000000000001", "ffffffff-0000-0000-0000-000000000001", false)]
    public async Task Last_used_breaks_a_tie_of_dates_by_the_row_made_last_then_by_the_rows_id(string _, int householdLaterSeconds, string householdRow,
        string groceriesRow, bool householdWins)
    {
        await using var app = BankFeedApp.Start();
        var f = await StartAsync(app);
        var groceries = await f.Api.NewCategory(BudgetKit.Name("Groceries"));
        var household = await f.Api.NewCategory(BudgetKit.Name("Household"));
        var grocer = await HistoryPayeeAsync(app, f.Account, "Invented Grocer", []);
        var made = Budgeting.Api.Data.Timestamps.ToMicroseconds(DateTimeOffset.UtcNow);
        await app.DbIn(async db =>
        {
            // One date for both rows: which was made last decides, then the row's id.
            foreach (var (category, at, id) in new[] { (household, made.AddSeconds(householdLaterSeconds), Guid.Parse(householdRow)), (groceries, made, Guid.Parse(groceriesRow)) })
                db.Add(new Transaction
                {
                    Id = id, AccountId = f.Account, Date = new DateOnly(2026, 10, 9), AmountCents = -700, PayeeId = grocer, CategoryId = category,
                    Memo = "", State = TransactionState.Cleared, CreatedAt = at,
                });
            await db.SaveChangesAsync();
        });
        await f.Api.Ok(f.Api.Patch($"/api/payees/{grocer}", new { categoryChoice = "lastUsed" }));

        await PullAsync(f, Fed("tx-1", "Invented Grocer"));

        Assert.Equal(householdWins ? household : groceries, (await FedRowAsync(f, "tx-1")).CategoryId);
    }

    [Fact]
    public async Task A_payee_with_no_history_gives_nothing()
    {
        await using var app = BankFeedApp.Start();
        var f = await StartAsync(app);
        await HistoryPayeeAsync(app, f.Account, "Invented Hardware", []);

        await PullAsync(f, Fed("tx-1", "Invented Hardware"));

        Assert.Null((await FedRowAsync(f, "tx-1")).CategoryId);
    }

    [Fact]
    public async Task HTTP_ingest_follows_the_payees_choice()
    {
        await using var app = BankFeedApp.Start();
        var f = await StartAsync(app);
        var groceries = await f.Api.NewCategory(BudgetKit.Name("Groceries"));
        var household = await f.Api.NewCategory(BudgetKit.Name("Household"));
        var grocer = await HistoryPayeeAsync(app, f.Account, "Invented Grocer", [groceries, groceries, household]);
        await f.Api.Ok(f.Api.Patch($"/api/payees/{grocer}", new { categoryChoice = "lastUsed" }));

        var id = (await f.Api.Ingest(f.Account, new { importId = "http:1", date = "2026-11-06", amountCents = -1500, payeeName = "Invented Grocer" }))
            .GetProperty("results")[0].GetProperty("transactionId").GetGuid();

        Assert.Equal(household, (await RowAsync(app, id)).CategoryId);
    }

    [Theory]
    [InlineData("1")]
    [InlineData("\"1\"")]
    [InlineData("\"sometimes\"")]
    [InlineData("null")]
    public async Task The_choice_is_a_word_and_anything_else_is_refused(string value)
    {
        await using var app = BankFeedApp.Start();
        var f = await StartAsync(app);
        var grocer = await HistoryPayeeAsync(app, f.Account, "Invented Grocer", []);

        var response = await f.App.Client().PatchAsync(f.Api.Url($"/api/payees/{grocer}"),
            new StringContent($"{{\"categoryChoice\":{value}}}", System.Text.Encoding.UTF8, "application/json"));

        Assert.Equal(System.Net.HttpStatusCode.BadRequest, response.StatusCode);
        var listed = (await f.Api.Get("/api/payees/all")).EnumerateArray().Single(p => p.Id() == grocer);
        Assert.Equal("mostUsed", listed.Str("categoryChoice"));
    }

    [Fact]
    public async Task Setting_the_choice_confirms_a_provisional_payee()
    {
        await using var app = BankFeedApp.Start();
        var f = await StartAsync(app);
        await PullAsync(f, Fed("tx-1", "INVENTED RAW 0042"));
        var raw = (await FedRowAsync(f, "tx-1")).PayeeId!.Value;

        await f.Api.Ok(f.Api.Patch($"/api/payees/{raw}", new { categoryChoice = "lastUsed" }));

        Payee? payee = null;
        await app.DbIn(async db => payee = await db.Set<Payee>().AsNoTracking().SingleAsync(p => p.Id == raw));
        Assert.False(payee!.IsProvisional);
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
    public async Task A_rule_made_by_an_edit_that_creates_the_payee_gives_the_moved_rows_the_category_the_edit_gave()
    {
        await using var app = BankFeedApp.Start();
        var f = await StartAsync(app);
        var groceries = await f.Api.NewCategory(BudgetKit.Name("Groceries"));
        await PullAsync(f, Fed("tx-1", "INVENTED BRANDNEW 0042"), Fed("tx-2", "INVENTED BRANDNEW 0042", amount: "-3.00"));
        var edited = await FedRowAsync(f, "tx-1");

        var answer = await f.Api.Ok(f.Api.Patch($"/api/transactions/{edited.Id}", new { payeeName = "Invented Brand New Shop", categoryId = groceries }));

        Assert.Equal(1, answer.GetProperty("ruleMade").GetProperty("moved").GetInt32());
        var moved = await FedRowAsync(f, "tx-2");
        Assert.Equal((answer.GetProperty("payeeId").GetGuid(), groceries), (moved.PayeeId!.Value, moved.CategoryId));
    }

    [Fact]
    public async Task The_edit_that_makes_a_rule_counts_as_the_payees_most_recent_use_so_it_wins_a_tie()
    {
        await using var app = BankFeedApp.Start();
        var f = await StartAsync(app);
        var groceries = await f.Api.NewCategory(BudgetKit.Name("Groceries"));
        var household = await f.Api.NewCategory(BudgetKit.Name("Household"));
        var target = await HistoryPayeeAsync(app, f.Account, "Invented Target", [household]);
        await PullAsync(f, Fed("tx-1", "INVENTED TARGET 0042"), Fed("tx-2", "INVENTED TARGET 0042", amount: "-3.00"));
        var edited = await FedRowAsync(f, "tx-1");

        await f.Api.Ok(f.Api.Patch($"/api/transactions/{edited.Id}", new { payeeName = "Invented Target", categoryId = groceries }));

        var moved = await FedRowAsync(f, "tx-2");
        Assert.Equal((target, groceries), (moved.PayeeId, moved.CategoryId));
    }

    [Fact]
    public async Task With_last_used_the_edit_that_makes_a_rule_gives_the_moved_rows_its_own_category()
    {
        await using var app = BankFeedApp.Start();
        var f = await StartAsync(app);
        var groceries = await f.Api.NewCategory(BudgetKit.Name("Groceries"));
        var household = await f.Api.NewCategory(BudgetKit.Name("Household"));
        var target = await HistoryPayeeAsync(app, f.Account, "Invented Target", [groceries, groceries, groceries]);
        await f.Api.Ok(f.Api.Patch($"/api/payees/{target}", new { categoryChoice = "lastUsed" }));
        await PullAsync(f, Fed("tx-1", "INVENTED TARGET 0042"), Fed("tx-2", "INVENTED TARGET 0042", amount: "-3.00"));
        var edited = await FedRowAsync(f, "tx-1");

        await f.Api.Ok(f.Api.Patch($"/api/transactions/{edited.Id}", new { payeeName = "Invented Target", categoryId = household }));

        Assert.Equal((target, household), ((await FedRowAsync(f, "tx-2")).PayeeId, (await FedRowAsync(f, "tx-2")).CategoryId));
    }

    [Fact]
    public async Task With_last_used_rows_a_payees_window_rule_moves_take_the_last_used_category()
    {
        await using var app = BankFeedApp.Start();
        var f = await StartAsync(app);
        var groceries = await f.Api.NewCategory(BudgetKit.Name("Groceries"));
        var household = await f.Api.NewCategory(BudgetKit.Name("Household"));
        var target = await HistoryPayeeAsync(app, f.Account, "Invented Target", [groceries, groceries, household]);
        await f.Api.Ok(f.Api.Patch($"/api/payees/{target}", new { categoryChoice = "lastUsed" }));
        await PullAsync(f, Fed("tx-1", "INVENTED TARGET 0042"));

        await f.Api.Ok(f.Api.Post($"/api/payees/{target}/rules", new { kind = "contains", text = "INVENTED TARGET" }));

        Assert.Equal(household, (await FedRowAsync(f, "tx-1")).CategoryId);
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

    [Fact]
    public async Task An_ingest_batch_reads_the_same_number_of_times_however_many_known_payees_it_names()
    {
        await using var app = BankFeedApp.Start();
        var f = await StartAsync(app);
        var groceries = await f.Api.NewCategory(BudgetKit.Name("Groceries"));
        async Task<int> ReadsAsync(int payees, string tag)
        {
            for (var i = 0; i < payees; i++) await HistoryPayeeAsync(app, f.Account, $"Invented Shop {tag} {i}", [groceries]);
            var rows = Enumerable.Range(0, payees)
                .Select(i => (object)new { importId = $"http:{tag}:{i}", date = "2026-11-06", amountCents = -100 - i, payeeName = $"Invented Shop {tag} {i}" }).ToArray();
            app.Queries.Start();
            var answer = await f.Api.Ingest(f.Account, rows);
            var reads = app.Queries.Reads;
            app.Queries.On = false;
            Assert.Equal(payees, answer.GetProperty("created").GetInt32());
            foreach (var r in answer.GetProperty("results").EnumerateArray())
                Assert.Equal(groceries, (await RowAsync(app, r.GetProperty("transactionId").GetGuid())).CategoryId);
            return reads;
        }

        var few = await ReadsAsync(3, "few");
        var many = await ReadsAsync(30, "many");

        Assert.Equal(few, many);
    }

    /// <summary>
    /// A hand-made rule whose moved rows are dated in a past month, on an edit sent with <c>moveAllocations: true</c> (docs/SPEC.md
    /// 4.4, 4.12): only the edited row's change is the person's, so only it moves allocations; the moved rows take the payee's
    /// category and move none. Today is 20 November 2026 (<see cref="Budgeting.Api.Tests.Undo.UndoApp"/>), so October is past.
    /// </summary>
    [Fact]
    public async Task A_rules_moved_rows_in_a_past_month_move_no_allocations_when_the_edit_moves_its_own()
    {
        using var app = new Budgeting.Api.Tests.Undo.UndoApp();
        var cash = await app.Api.CreateAccount(BudgetKit.Name("Everyday"), openingCents: 0, asAt: "2026-09-01");
        var groceries = await app.Api.NewCategory(BudgetKit.Name("Groceries"));
        var dining = await app.Api.NewCategory(BudgetKit.Name("Dining"));
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-09-02", amountCents = 200_000, isIncome = true, cleared = true });
        await app.Api.Ok(app.Api.Put($"/api/budget/2026-10/categories/{groceries}", new { allocatedCents = 30_000 }));
        await app.Api.Ok(app.Api.Put($"/api/budget/2026-10/categories/{dining}", new { allocatedCents = 5_000 }));
        var raw = new Payee { Name = "INVENTED DINER 0042", IsProvisional = true };
        Transaction Waiting(long cents, Guid? category, int day) => new()
        {
            AccountId = cash, Date = new DateOnly(2026, 10, day), AmountCents = -cents, PayeeId = raw.Id, CategoryId = category, Memo = "",
            State = TransactionState.Uncleared, NeedsApproval = true, ImportId = Budgeting.Api.BankFeed.FeedRows.ImportIdFor("acct-past", Guid.NewGuid().ToString()),
            CreatedAt = Budgeting.Api.Data.Timestamps.ToMicroseconds(DateTimeOffset.UtcNow),
        };
        var edited = Waiting(8_000, groceries, 15);
        var moved = Waiting(2_000, null, 20);
        await app.WithDbAsync(async db =>
        {
            db.Add(raw);
            db.Add(new PayeeName { PayeeId = raw.Id, Name = raw.Name, NormalisedName = Payee.Normalise(raw.Name) });
            db.AddRange(edited, moved);
            await db.SaveChangesAsync();
        });

        var answer = await app.Api.Ok(app.Api.Patch($"/api/transactions/{edited.Id}",
            new { payeeName = "Invented Diner", categoryId = dining, moveAllocations = true }));

        Assert.Equal(1, answer.GetProperty("ruleMade").GetProperty("moved").GetInt32());
        Assert.Equal(dining, (await RowAsync(app, moved.Id)).CategoryId);
        var month = Assert.Single(answer.GetProperty("allocationMoves").GetProperty("months").EnumerateArray());
        Assert.Equal("2026-10", month.Str("month"));
        Assert.Equal([(groceries, -8_000L), (dining, 8_000L)],
            month.GetProperty("changes").EnumerateArray().Select(c => (c.GetProperty("categoryId").GetGuid(), c.GetProperty("changeCents").GetInt64())).OrderBy(c => c.Item2));
        long Allocated(List<Budgeting.Api.Categories.Allocation> all, Guid c) => all.Where(a => a.Month == 202610 && a.CategoryId == c).Sum(a => a.AmountCents);
        List<Budgeting.Api.Categories.Allocation> allocations = [];
        await app.WithDbAsync(async db => allocations = await db.Set<Budgeting.Api.Categories.Allocation>().AsNoTracking().ToListAsync());
        Assert.Equal((22_000L, 13_000L), (Allocated(allocations, groceries), Allocated(allocations, dining)));
    }

    private static async Task<Transaction> RowAsync(Budgeting.Api.Tests.Undo.UndoApp app, Guid id)
    {
        Transaction? row = null;
        await app.WithDbAsync(async db => row = await db.Set<Transaction>().AsNoTracking().SingleAsync(t => t.Id == id));
        return row!;
    }

    [Fact]
    public void The_migration_drops_the_stored_category_and_adds_the_choice_defaulting_to_most_used()
    {
        var type = typeof(Budgeting.Api.Data.AppDbContext).Assembly.GetTypes().SingleOrDefault(t => t.Name == "PayeeCategoryChoice");
        Assert.NotNull(type);
        var migration = (Microsoft.EntityFrameworkCore.Migrations.Migration)Activator.CreateInstance(type!)!;
        var up = migration.UpOperations;
        Assert.Contains(up, o => o is Microsoft.EntityFrameworkCore.Migrations.Operations.DropColumnOperation d && d.Table == "Payees" && d.Name == "LastCategoryId");
        var added = Assert.Single(up.OfType<Microsoft.EntityFrameworkCore.Migrations.Operations.AddColumnOperation>(), a => a.Table == "Payees");
        Assert.Equal(("CategoryChoice", (object?)"MostUsed"), (added.Name, added.DefaultValue));
    }

    [Fact]
    public async Task Last_used_judges_each_category_by_its_own_last_day_when_a_payee_has_two_tied_days()
    {
        await using var app = BankFeedApp.Start();
        var f = await StartAsync(app);
        var a = await f.Api.NewCategory(BudgetKit.Name("Alpha"));
        var b = await f.Api.NewCategory(BudgetKit.Name("Bravo"));
        var c = await f.Api.NewCategory(BudgetKit.Name("Charlie"));
        var d = await f.Api.NewCategory(BudgetKit.Name("Delta"));
        var grocer = await HistoryPayeeAsync(app, f.Account, "Invented Grocer", []);
        var made = Budgeting.Api.Data.Timestamps.ToMicroseconds(DateTimeOffset.UtcNow);
        await app.DbIn(async db =>
        {
            void Row(Guid category, int day, double seconds) => db.Add(new Transaction
            {
                AccountId = f.Account, Date = new DateOnly(2026, 10, day), AmountCents = -700, PayeeId = grocer, CategoryId = category,
                Memo = "", State = TransactionState.Cleared, CreatedAt = made.AddSeconds(seconds),
            });
            // 20 October: Alpha and Bravo both last used, Bravo made later, so Bravo is the last used.
            Row(a, 20, 1);
            Row(b, 20, 2);
            // 10 October, another tied day (Charlie and Delta), where an older Alpha row was made latest of all: it must not count.
            Row(c, 10, 3);
            Row(d, 10, 4);
            Row(a, 10, 99);
            await db.SaveChangesAsync();
        });
        await f.Api.Ok(f.Api.Patch($"/api/payees/{grocer}", new { categoryChoice = "lastUsed" }));

        await PullAsync(f, Fed("tx-1", "Invented Grocer"));

        Assert.Equal(b, (await FedRowAsync(f, "tx-1")).CategoryId);
    }

    [Fact]
    public async Task An_unknown_stored_choice_reads_as_most_used_everywhere()
    {
        await using var app = BankFeedApp.Start();
        var f = await StartAsync(app);
        var groceries = await f.Api.NewCategory(BudgetKit.Name("Groceries"));
        var household = await f.Api.NewCategory(BudgetKit.Name("Household"));
        var target = await HistoryPayeeAsync(app, f.Account, "Invented Target", [groceries, groceries]);
        await app.DbIn(db => db.Database.ExecuteSqlRawAsync("UPDATE \"Payees\" SET \"CategoryChoice\" = {0} WHERE \"Id\" = {1}", "Sometimes", target));
        await PullAsync(f, Fed("tx-1", "INVENTED TARGET 0042"), Fed("tx-2", "INVENTED TARGET 0042", amount: "-3.00"));
        var edited = await FedRowAsync(f, "tx-1");

        // The edit gives Household: last used would give the moved row Household, most used keeps Groceries (two uses to one).
        await f.Api.Ok(f.Api.Patch($"/api/transactions/{edited.Id}", new { payeeName = "Invented Target", categoryId = household }));

        Assert.Equal(groceries, (await FedRowAsync(f, "tx-2")).CategoryId);
        var listed = (await f.Api.Get("/api/payees/all")).EnumerateArray().Single(p => p.Id() == target);
        Assert.Equal("mostUsed", listed.Str("categoryChoice"));
        var found = (await f.Api.Get("/api/payees?query=Invented%20Target")).EnumerateArray().Single();
        Assert.Equal("mostUsed", found.Str("categoryChoice"));
    }
}
