using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Budgeting.Api.BankFeed;
using Budgeting.Api.Payees;
using Budgeting.Api.Tests.Budgets;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.BankFeed;

/// <summary>
/// Payments from the bank (docs/SPEC.md 4.24): a bank row on a cash account whose payee is set to be a payment arrives as a payment
/// to that card or loan, and the bank's row there merges into its waiting leg. All names and figures are invented.
/// </summary>
public class BankPaymentTests
{
    private const string CashBank = "acct-pay-cash";
    private const string CardBank = "acct-pay-card";
    private const string Payee = "INVENTED CARD PAYMENT";

    private sealed record World(TestApi Api, Guid Cash, Guid Target, Guid Connection, Guid? PayeeId);

    /// <summary>A linked cash account and a linked card or loan on one connection, and a payee (unless told otherwise) set to pay it.</summary>
    private static async Task<World> StartAsync(BankFeedApp app, string group = "credit", bool set = true, bool targetLinkedFirst = false)
    {
        var api = new TestApi(app.Client());
        var cash = await PullKit.AccountAsync(app);
        var target = group == "loan"
            ? await api.CreateAccount(BudgetKit.Name("Invented Loan"), "loan", -500000, loan: new { rateBasisPoints = 500, repaymentCents = 80000, frequency = "monthly", nextDue = "2027-12-21" })
            : await api.CreateAccount(BudgetKit.Name("Invented Card"), group, -50000);
        var connection = await PullKit.SeedConnectionAsync(app);
        var first = DateTimeOffset.UtcNow.AddMinutes(-5);
        await PullKit.LinkAsync(app, connection, cash, CashBank, linkedAt: targetLinkedFirst ? first.AddMinutes(1) : first);
        await PullKit.LinkAsync(app, connection, target, CardBank, linkedAt: targetLinkedFirst ? first : first.AddMinutes(1));
        return new World(api, cash, target, connection, set ? await PayeeAsync(app, Payee, target) : null);
    }

    private static async Task<Guid> PayeeAsync(BankFeedApp app, string name, Guid? pays)
    {
        var payee = new Payee { Name = name, PaymentAccountId = pays };
        await app.DbIn(async db =>
        {
            db.Add(payee);
            db.Add(new PayeeName { PayeeId = payee.Id, Name = name, NormalisedName = Budgeting.Api.Payees.Payee.Normalise(name) });
            await db.SaveChangesAsync();
        });
        return payee.Id;
    }

    private static JsonObject Row(string id, string date, string amount, string merchant = Payee) => MatchKit.Bank(id, date, amount, merchant, "INVENTED DETAIL 42");

    /// <summary>What the bank lists from now on: the cash account's rows, and the card's or loan's.</summary>
    private static void Lists(BankFeedApp app, JsonObject[] cash, JsonObject[]? target = null) => app.Openfeed.Intercept = uri =>
    {
        foreach (var (bank, rows) in new[] { (CashBank, cash), (CardBank, target ?? []) })
            if (uri.AbsolutePath == PullKit.DataPath(bank, "transactions"))
                return StubOpenfeed.Response(HttpStatusCode.OK, new JsonObject
                {
                    ["version"] = "V1",
                    ["data"] = new JsonArray(rows.Select(r => (JsonNode)r.DeepClone()).ToArray()),
                    ["links"] = new JsonObject { ["self"] = uri.ToString() },
                }.ToJsonString());
        return null;
    };

    private static async Task<List<Transaction>> OnAsync(BankFeedApp app, Guid account) =>
        (await MatchKit.AllOnAsync(app, account)).Where(t => !t.IsStartingBalance).ToList();

    private static async Task PulledAsync(BankFeedApp app, World w, JsonObject[] cash, JsonObject[]? target = null)
    {
        Lists(app, cash, target);
        await PullKit.PullAsync(app, w.Connection);
    }

    /// <summary>The cash account holds the bank's row as an ordinary one, and nothing was added to the card or loan.</summary>
    private static async Task OrdinaryAsync(BankFeedApp app, World w, string id = "tx-1")
    {
        var row = Assert.Single(await OnAsync(app, w.Cash), t => t.ImportId == MatchKit.ImportIdOf(CashBank, id));
        Assert.Equal(((Guid?)null, (Guid?)null), (row.TransferAccountId, row.TransferPairId));
        Assert.NotNull(row.PayeeId);
        Assert.DoesNotContain(await OnAsync(app, w.Target), t => t.TransferAccountId is not null);
    }

    /// <summary>The payment's legs: the cash leg from the bank, and the other.</summary>
    private static async Task<(Transaction Cash, Transaction Other)> LegsAsync(BankFeedApp app, World w, string id = "tx-1")
    {
        var cash = Assert.Single(await OnAsync(app, w.Cash), t => t.ImportId == MatchKit.ImportIdOf(CashBank, id));
        Assert.Equal(w.Target, cash.TransferAccountId);
        return (cash, Assert.Single(await OnAsync(app, w.Target), t => t.TransferPairId == cash.TransferPairId));
    }

    private static async Task<string> FiguresAsync(World w) => string.Join("\n",
        (await w.Api.Get("/api/budget/2026-11")).GetRawText(),
        (await w.Api.Account(w.Cash)).Cents("balanceCents"),
        (await w.Api.Account(w.Target)).Cents("balanceCents"));

    // ---------------------------------------------------------------- what arrives

    [Theory]
    [InlineData("credit")]
    [InlineData("loan")]
    public async Task Money_out_for_a_payee_set_to_pay_a_card_or_loan_comes_in_as_that_payment(string group)
    {
        await using var app = BankFeedApp.Start();
        var w = await StartAsync(app, group);

        await PulledAsync(app, w, [Row("tx-1", "2026-11-12", "-80.00")]);

        var (cash, other) = await LegsAsync(app, w);
        var payment = group == "loan" ? (await w.Api.Account(w.Target)).GetProperty("paymentCategoryId").GetGuid() : (Guid?)null;
        Assert.Equal((-8000L, new DateOnly(2026, 11, 12), TransactionState.Uncleared, true, (Guid?)null, payment, false),
            (cash.AmountCents, cash.Date, cash.State, cash.NeedsApproval, cash.PayeeId, cash.CategoryId, cash.IsIncome));
        Assert.Contains("INVENTED DETAIL 42", cash.Memo);
        Assert.Equal((8000L, new DateOnly(2026, 11, 12), TransactionState.Uncleared, false, (Guid?)null, (Guid?)null, false, (string?)null, "", (Guid?)w.Cash),
            (other.AmountCents, other.Date, other.State, other.NeedsApproval, other.PayeeId, other.CategoryId, other.IsIncome, other.ImportId, other.Memo, other.TransferAccountId));

        // Every balance and budget figure is the one the same payment typed by hand gives.
        var fed = await FiguresAsync(w);
        await w.Api.Ok(w.Api.Delete($"/api/transactions/{cash.Id}"));
        Assert.Empty(await OnAsync(app, w.Target));
        await w.Api.CreateTransaction(new { accountId = w.Cash, date = "2026-11-12", amountCents = -8000, transferAccountId = w.Target });
        Assert.Equal(await FiguresAsync(w), fed);
    }

    [Fact]
    public async Task A_payee_rule_gives_the_payee_that_makes_it_a_payment()
    {
        await using var app = BankFeedApp.Start();
        var w = await StartAsync(app);
        await w.Api.Ok(w.Api.Post($"/api/payees/{w.PayeeId}/rules", new { kind = "contains", text = "AUTOPAY" }));

        await PulledAsync(app, w, [Row("tx-1", "2026-11-12", "-80.00", "INVENTED AUTOPAY 0091")]);

        await LegsAsync(app, w);
        Assert.DoesNotContain((await w.Api.Get("/api/payees/all")).EnumerateArray(), p => p.Str("name") == "INVENTED AUTOPAY 0091");
    }

    [Theory]
    [InlineData("credit")]
    [InlineData("loan")]
    public async Task Two_pulls_create_nothing_twice_and_each_side_is_ticked_and_reconciled(string group)
    {
        await using var app = BankFeedApp.Start();
        var w = await StartAsync(app, group);
        JsonObject[] cashRows = [Row("tx-1", "2026-11-12", "-80.00")], targetRows = [Row("tx-2", "2026-11-17", "80.00")];
        await PulledAsync(app, w, cashRows, targetRows);
        await PulledAsync(app, w, cashRows, targetRows);

        var (cash, other) = await LegsAsync(app, w);
        Assert.Single(await OnAsync(app, w.Cash));
        Assert.Single(await OnAsync(app, w.Target));
        await w.Api.Ok(w.Api.Patch($"/api/transactions/{cash.Id}", new { state = "cleared" }));
        Assert.True((await LegsAsync(app, w)).Other.NeedsApproval); // each side is ticked on its own
        await w.Api.Ok(w.Api.Patch($"/api/transactions/{other.Id}", new { state = "cleared" }));
        foreach (var account in new[] { w.Cash, w.Target })
        {
            var balance = (await w.Api.Account(account)).Cents("clearedBalanceCents");
            await w.Api.Ok(w.Api.Post($"/api/accounts/{account}/reconcile", new { bankBalanceCents = balance, addBalancingTransaction = false }));
        }
        (cash, other) = await LegsAsync(app, w);
        Assert.Equal((TransactionState.Reconciled, TransactionState.Reconciled), (cash.State, other.State));
    }

    // ---------------------------------------------------------------- the other side

    [Theory]
    [InlineData("2026-11-17", true)]
    [InlineData("2026-11-19", true)]
    [InlineData("2026-11-05", true)]
    [InlineData("2026-11-20", false)]
    [InlineData("2026-11-04", false)]
    public async Task The_banks_row_on_the_card_merges_into_the_waiting_leg_up_to_seven_days_either_side(string date, bool merges)
    {
        await using var app = BankFeedApp.Start();
        var w = await StartAsync(app);
        JsonObject[] cashRows = [Row("tx-1", "2026-11-12", "-80.00")];
        await PulledAsync(app, w, cashRows);

        await PulledAsync(app, w, cashRows, [Row("tx-2", date, "80.00")]);

        var (cash, other) = await LegsAsync(app, w);
        Assert.Equal((new DateOnly(2026, 11, 12), new DateOnly(2026, 11, 12)), (cash.Date, other.Date));
        if (merges)
        {
            Assert.Equal((MatchKit.ImportIdOf(CardBank, "tx-2"), true), (other.ImportId, other.NeedsApproval));
            Assert.Single(await OnAsync(app, w.Target));
            return;
        }
        Assert.Null(other.ImportId);
        var bank = Assert.Single(await OnAsync(app, w.Target), t => t.ImportId is not null);
        // The person merges it by hand.
        await w.Api.Ok(w.Api.Post("/api/transactions/merge", new { bankId = bank.Id, typedId = other.Id }));
        Assert.Equal(bank.ImportId, (await LegsAsync(app, w)).Other.ImportId);
    }

    [Fact]
    public async Task A_transfer_typed_by_hand_keeps_the_ordinary_window()
    {
        await using var app = BankFeedApp.Start();
        var w = await StartAsync(app, set: false);
        await w.Api.CreateTransaction(new { accountId = w.Cash, date = "2026-11-12", amountCents = -8000, transferAccountId = w.Target });

        await PulledAsync(app, w, [], [Row("tx-2", "2026-11-17", "80.00")]);

        Assert.Equal(2, (await OnAsync(app, w.Target)).Count);
    }

    [Fact]
    public async Task Both_sides_in_one_pull_make_one_payment_because_cash_accounts_are_read_first()
    {
        await using var app = BankFeedApp.Start();
        var w = await StartAsync(app, targetLinkedFirst: true);

        await PulledAsync(app, w, [Row("tx-1", "2026-11-12", "-80.00")], [Row("tx-2", "2026-11-13", "80.00")]);

        var (_, other) = await LegsAsync(app, w);
        Assert.Equal(MatchKit.ImportIdOf(CardBank, "tx-2"), other.ImportId);
        Assert.Single(await OnAsync(app, w.Target));
    }

    [Theory]
    [InlineData("2026-11-05", true)]
    [InlineData("2026-11-19", true)]
    [InlineData("2026-11-04", false)]
    [InlineData("2026-11-20", false)]
    public async Task A_bank_row_already_waiting_on_the_card_leaves_the_cash_row_ordinary(string date, bool ordinary)
    {
        await using var app = BankFeedApp.Start();
        var w = await StartAsync(app);
        await PulledAsync(app, w, [], [Row("tx-2", date, "80.00")]);

        await PulledAsync(app, w, [Row("tx-1", "2026-11-12", "-80.00")], [Row("tx-2", date, "80.00")]);

        if (ordinary) await OrdinaryAsync(app, w);
        else await LegsAsync(app, w);
    }

    [Fact]
    public async Task An_approved_bank_row_on_the_card_leaves_the_cash_row_ordinary_too()
    {
        await using var app = BankFeedApp.Start();
        var w = await StartAsync(app);
        JsonObject[] card = [Row("tx-2", "2026-11-12", "80.00", "Invented Grocer")];
        await PulledAsync(app, w, [], card);
        await w.Api.Ok(w.Api.Patch($"/api/transactions/{Assert.Single(await OnAsync(app, w.Target)).Id}", new { categoryId = await w.Api.Spending(), state = "cleared" }));

        await PulledAsync(app, w, [Row("tx-1", "2026-11-12", "-80.00")], card);

        await OrdinaryAsync(app, w);
    }

    [Fact]
    public async Task A_card_row_of_a_different_amount_does_not_stop_it()
    {
        await using var app = BankFeedApp.Start();
        var w = await StartAsync(app);
        JsonObject[] card = [Row("tx-2", "2026-11-12", "80.01", "Invented Grocer")];
        await PulledAsync(app, w, [], card);

        await PulledAsync(app, w, [Row("tx-1", "2026-11-12", "-80.00")], card);

        await LegsAsync(app, w);
    }

    // ---------------------------------------------------------------- what stays ordinary

    [Fact]
    public async Task Money_in_a_new_payee_and_a_payee_with_no_setting_stay_ordinary()
    {
        await using var app = BankFeedApp.Start();
        var w = await StartAsync(app);
        await PayeeAsync(app, "Invented Ordinary", null);

        await PulledAsync(app, w, [Row("tx-1", "2026-11-12", "80.00"), Row("tx-2", "2026-11-12", "-81.00", "Invented New"), Row("tx-3", "2026-11-12", "-82.00", "Invented Ordinary")]);

        foreach (var id in new[] { "tx-1", "tx-2", "tx-3" }) await OrdinaryAsync(app, w, id);
    }

    [Fact]
    public async Task A_row_on_a_card_stays_ordinary()
    {
        await using var app = BankFeedApp.Start();
        var w = await StartAsync(app);
        var other = await w.Api.CreateAccount(BudgetKit.Name("Invented Second Card"), "credit", -1000);
        await w.Api.Ok(w.Api.Patch($"/api/payees/{w.PayeeId}", new { paymentAccountId = other }));

        await PulledAsync(app, w, [], [Row("tx-2", "2026-11-12", "-80.00")]);

        Assert.Null(Assert.Single(await OnAsync(app, w.Target)).TransferAccountId);
        Assert.Empty(await OnAsync(app, other));
    }

    [Fact]
    public async Task A_closed_card_stays_untouched()
    {
        await using var app = BankFeedApp.Start();
        var w = await StartAsync(app);
        await app.DbIn(async db =>
        {
            (await db.Set<Budgeting.Api.Accounts.Account>().SingleAsync(a => a.Id == w.Target)).IsClosed = true;
            await db.SaveChangesAsync();
        });

        await PulledAsync(app, w, [Row("tx-1", "2026-11-12", "-80.00")]);

        await OrdinaryAsync(app, w);
    }

    [Fact]
    public async Task A_card_closed_while_the_pull_runs_gets_no_leg_and_the_next_pull_brings_the_row_in_as_an_ordinary_one()
    {
        await using var app = BankFeedApp.Start();
        var w = await StartAsync(app);
        app.BeforeSave.Arm(db => db.ChangeTracker.Entries<Transaction>().Any(e => e.State == EntityState.Added), () => app.DbIn(async db =>
        {
            (await db.Set<Budgeting.Api.Accounts.Account>().SingleAsync(a => a.Id == w.Target)).IsClosed = true;
            await db.SaveChangesAsync();
        }));
        JsonObject[] rows = [Row("tx-1", "2026-11-12", "-80.00")];

        await PulledAsync(app, w, rows);

        Assert.True(app.BeforeSave.Ran);
        Assert.Empty(await OnAsync(app, w.Cash));
        Assert.Empty(await OnAsync(app, w.Target));
        await PulledAsync(app, w, rows);
        await OrdinaryAsync(app, w);
    }

    [Fact]
    public async Task A_typed_row_is_matched_first()
    {
        await using var app = BankFeedApp.Start();
        var w = await StartAsync(app);
        var typed = await MatchKit.TypedAsync(w.Api, w.Cash, "2026-11-11", -8000);

        await PulledAsync(app, w, [Row("tx-1", "2026-11-12", "-80.00")]);

        Assert.Equal(typed, Assert.Single(await OnAsync(app, w.Cash)).Id);
        Assert.Empty(await OnAsync(app, w.Target));
    }

    [Fact]
    public async Task Linking_and_moving_the_start_date_bring_history_in_as_ordinary_rows()
    {
        await using var app = BankFeedApp.Start();
        var api = new TestApi(app.Client());
        var cash = await api.CreateAccount(BudgetKit.Name("Everyday")); // its starting balance comes from the bank, so its start may move
        var card = await api.CreateAccount(BudgetKit.Name("Invented Card"), "credit", -50000);
        var connection = await PullKit.SeedConnectionAsync(app);
        var w = new World(api, cash, card, connection, await PayeeAsync(app, Payee, card));
        PullKit.List(app, CashBank);
        Lists(app, [Row("tx-1", "2026-11-12", "-80.00")]);
        var path = $"/api/budgets/{TestHost.DefaultBudgetId}/accounts/{cash}/bank-link";

        await BankFeedApp.Json(await app.Keep(app.Client().PutAsJsonAsync(path, new { connectionId = connection, bankAccountId = CashBank, startDate = "2026-11-01" })));
        await OrdinaryAsync(app, w);
        Lists(app, [Row("tx-0", "2026-10-15", "-70.00"), Row("tx-1", "2026-11-12", "-80.00")]);
        await BankFeedApp.Json(await app.Keep(app.Client().PatchAsync(path, JsonContent.Create(new { startDate = "2026-10-01" }))));
        await OrdinaryAsync(app, w, "tx-0");
    }

    [Fact]
    public async Task Http_ingest_never_makes_a_payment()
    {
        await using var app = BankFeedApp.Start();
        var w = await StartAsync(app);

        await w.Api.Ingest(w.Cash, new { importId = "http:1", date = "2026-11-12", amountCents = -8000, payeeName = Payee });

        Assert.Equal(((Guid?)null, w.PayeeId), (Assert.Single(await OnAsync(app, w.Cash)).TransferAccountId, Assert.Single(await OnAsync(app, w.Cash)).PayeeId));
        Assert.Empty(await OnAsync(app, w.Target));
    }

    // ---------------------------------------------------------------- getting out of it

    [Fact]
    public async Task A_deleted_payment_is_not_brought_back_by_a_later_pull()
    {
        await using var app = BankFeedApp.Start();
        var w = await StartAsync(app);
        JsonObject[] rows = [Row("tx-1", "2026-11-12", "-80.00")];
        await PulledAsync(app, w, rows);
        await w.Api.Ok(w.Api.Delete($"/api/transactions/{(await LegsAsync(app, w)).Other.Id}"));

        await PulledAsync(app, w, rows);

        Assert.Empty(await OnAsync(app, w.Cash));
        Assert.Empty(await OnAsync(app, w.Target));
    }

    [Fact]
    public async Task Choosing_a_payee_makes_it_an_ordinary_row_and_removes_the_waiting_leg()
    {
        await using var app = BankFeedApp.Start();
        var w = await StartAsync(app);
        await PulledAsync(app, w, [Row("tx-1", "2026-11-12", "-80.00")]);
        var (cash, _) = await LegsAsync(app, w);

        await w.Api.Ok(w.Api.Patch($"/api/transactions/{cash.Id}", new { transferAccountId = (Guid?)null, payeeName = Payee, categoryId = await w.Api.Spending() }));

        await OrdinaryAsync(app, w);
        Assert.Empty(await OnAsync(app, w.Target));
    }

    /// <summary>A payment from the bank whose card side the bank's own row has merged into.</summary>
    private static async Task<(Transaction Cash, Transaction Other)> MergedAsync(BankFeedApp app, World w, string cardDate = "2026-11-17")
    {
        JsonObject[] cash = [Row("tx-1", "2026-11-12", "-80.00")];
        await PulledAsync(app, w, cash);
        await PulledAsync(app, w, cash, [Row("tx-2", cardDate, "80.00", "INVENTED THANK YOU")]);
        var legs = await LegsAsync(app, w);
        Assert.NotNull(await MatchKit.MatchOfAsync(app, legs.Other.Id));
        return legs;
    }

    private static async Task<string> StateAsync(BankFeedApp app, World w)
    {
        var rows = (await OnAsync(app, w.Cash)).Concat(await OnAsync(app, w.Target)).OrderBy(t => t.Id);
        var matches = new List<Budgeting.Api.BankFeed.BankMatch>();
        await app.DbIn(async db => matches = await db.Set<Budgeting.Api.BankFeed.BankMatch>().AsNoTracking().OrderBy(m => m.Id).ToListAsync());
        foreach (var t in rows) t.Revision = 0;
        return JsonSerializer.Serialize(rows) + JsonSerializer.Serialize(matches);
    }

    private static async Task<string?> NameOfAsync(BankFeedApp app, Guid? payee)
    {
        (string Name, bool Provisional)? found = null;
        await app.DbIn(async db => found = await db.Set<Payee>().Where(p => p.Id == payee).Select(p => new ValueTuple<string, bool>(p.Name, p.IsProvisional)).SingleOrDefaultAsync());
        return found is { } f ? f.Name + (f.Provisional ? " (provisional)" : "") : null;
    }

    [Theory]
    [InlineData("an ordinary row")]
    [InlineData("a transfer with another account")]
    public async Task An_edit_that_drops_the_banks_own_leg_keeps_it_as_the_banks_plain_row_and_undo_puts_it_all_back(string into)
    {
        await using var app = BankFeedApp.Start();
        var w = await StartAsync(app);
        var (cash, other) = await MergedAsync(app, w);
        await w.Api.Ok(w.Api.Patch($"/api/transactions/{other.Id}", new { state = "cleared" })); // approved: it waits again once dropped
        var second = await w.Api.CreateAccount(BudgetKit.Name("Invented Second Card"), "credit", -1000);
        var before = await StateAsync(app, w);

        var answer = await w.Api.Ok(w.Api.Patch($"/api/transactions/{cash.Id}", into == "an ordinary row"
            ? new { transferAccountId = (Guid?)null, payeeName = "Invented Grocer", categoryId = await w.Api.Spending() }
            : (object)new { transferAccountId = second }));

        var kept = (await MatchKit.RowAsync(app, other.Id))!;
        // Back on the bank's own date, not the payment's.
        Assert.Equal((w.Target, 8000L, new DateOnly(2026, 11, 17), (string?)MatchKit.ImportIdOf(CardBank, "tx-2"), (Guid?)null, (Guid?)null, (Guid?)null, false, TransactionState.Uncleared, true),
            (kept.AccountId, kept.AmountCents, kept.Date, kept.ImportId, kept.TransferAccountId, kept.TransferPairId, kept.CategoryId, kept.IsIncome, kept.State, kept.NeedsApproval));
        Assert.Equal("INVENTED THANK YOU (provisional)", await NameOfAsync(app, kept.PayeeId));
        Assert.Contains("INVENTED DETAIL 42", kept.Memo);
        Assert.Null(await MatchKit.MatchOfAsync(app, other.Id));
        Assert.Equal(0, await MatchKit.TombstonesAsync(app, w.Target));
        if (into != "an ordinary row") Assert.Equal(8000L, Assert.Single(await OnAsync(app, second)).AmountCents);

        var after = await StateAsync(app, w);
        var step = answer.GetProperty("undoStepId").GetGuid();
        await w.Api.Ok(w.Api.Post($"/api/undo-steps/{step}/undo", null));
        Assert.Equal(before, await StateAsync(app, w));
        await w.Api.Ok(w.Api.Post($"/api/undo-steps/{step}/redo", null));
        Assert.Equal(after, await StateAsync(app, w));
    }

    [Fact]
    public async Task A_payee_rule_names_the_kept_bank_row()
    {
        await using var app = BankFeedApp.Start();
        var w = await StartAsync(app);
        var (cash, other) = await MergedAsync(app, w);
        var ruled = await PayeeAsync(app, "Invented Bank", null);
        await w.Api.Ok(w.Api.Post($"/api/payees/{ruled}/rules", new { kind = "contains", text = "THANK YOU" }));

        await w.Api.Ok(w.Api.Patch($"/api/transactions/{cash.Id}", new { transferAccountId = (Guid?)null, payeeName = "Invented Grocer", categoryId = await w.Api.Spending() }));

        Assert.Equal(ruled, (await MatchKit.RowAsync(app, other.Id))!.PayeeId);
    }

    [Fact]
    public async Task Dropping_a_bank_leg_that_was_never_a_match_keeps_it_with_its_note_and_no_payee()
    {
        await using var app = BankFeedApp.Start();
        var w = await StartAsync(app);
        var (cash, other) = await MergedAsync(app, w);

        // From the card's side: the cash leg is the bank's own row, which came in as the payment.
        await w.Api.Ok(w.Api.Patch($"/api/transactions/{other.Id}", new { transferAccountId = (Guid?)null, payeeName = "Invented Grocer", categoryId = await w.Api.Spending() }));

        var kept = (await MatchKit.RowAsync(app, cash.Id))!;
        Assert.Equal((cash.ImportId, cash.Memo, (Guid?)null, (Guid?)null, true), (kept.ImportId, kept.Memo, kept.PayeeId, kept.TransferAccountId, kept.NeedsApproval));
        Assert.Equal(0, await MatchKit.TombstonesAsync(app, w.Cash));
    }

    [Fact]
    public async Task Dropping_the_cash_side_of_a_loan_payment_takes_its_payment_category_off()
    {
        await using var app = BankFeedApp.Start();
        var w = await StartAsync(app, "loan");
        var (cash, other) = await MergedAsync(app, w);

        await w.Api.Ok(w.Api.Patch($"/api/transactions/{other.Id}", new { transferAccountId = (Guid?)null, payeeName = "Invented Lender" }));

        var kept = (await MatchKit.RowAsync(app, cash.Id))!;
        Assert.Equal((cash.ImportId, (Guid?)null, (Guid?)null), (kept.ImportId, kept.CategoryId, kept.TransferAccountId)); // the payment category goes with the payment
    }

    [Fact]
    public async Task A_reconciled_bank_leg_still_refuses_to_be_dropped_and_deleting_the_payment_still_deletes_both()
    {
        await using var app = BankFeedApp.Start();
        var w = await StartAsync(app);
        var (cash, other) = await MergedAsync(app, w);
        await MatchKit.SetAsync(app, other.Id, t => { t.State = TransactionState.Reconciled; t.NeedsApproval = false; });
        var refused = await w.Api.Patch($"/api/transactions/{cash.Id}", new { transferAccountId = (Guid?)null, payeeName = "Invented Grocer", categoryId = await w.Api.Spending() });
        Assert.Equal(TransactionRules.OtherLegReconciled, await TestApi.Problem(refused, HttpStatusCode.Conflict));
        await MatchKit.SetAsync(app, other.Id, t => t.State = TransactionState.Cleared);

        await w.Api.Ok(w.Api.Delete($"/api/transactions/{cash.Id}"));

        Assert.Empty(await OnAsync(app, w.Target));
        Assert.Equal((1, 1), (await MatchKit.TombstonesAsync(app, w.Cash), await MatchKit.TombstonesAsync(app, w.Target)));
    }

    // ---------------------------------------------------------------- unmatch and merge

    [Fact]
    public async Task Unmatching_a_merged_payment_gives_back_the_waiting_leg_and_the_banks_row()
    {
        await using var app = BankFeedApp.Start();
        var w = await StartAsync(app);
        var (_, other) = await MergedAsync(app, w);

        await w.Api.Ok(w.Api.Post($"/api/transactions/{other.Id}/unmatch", null));

        var leg = (await LegsAsync(app, w)).Other;
        Assert.Equal((other.Id, (string?)null, false, new DateOnly(2026, 11, 12)), (leg.Id, leg.ImportId, leg.NeedsApproval, leg.Date));
        var bank = Assert.Single(await OnAsync(app, w.Target), t => t.ImportId is not null);
        Assert.Equal((new DateOnly(2026, 11, 17), true, (Guid?)null), (bank.Date, bank.NeedsApproval, bank.TransferAccountId));
    }

    [Fact]
    public async Task Merging_the_payments_cash_leg_into_a_typed_row_takes_the_waiting_leg_with_it()
    {
        await using var app = BankFeedApp.Start();
        var w = await StartAsync(app);
        JsonObject[] rows = [Row("tx-1", "2026-11-12", "-80.00")];
        await PulledAsync(app, w, rows);
        var (cash, _) = await LegsAsync(app, w);
        var typed = await MatchKit.TypedAsync(w.Api, w.Cash, "2026-11-30", -8000);

        await w.Api.Ok(w.Api.Post("/api/transactions/merge", new { bankId = cash.Id, typedId = typed }));

        Assert.Equal((typed, cash.ImportId), (Assert.Single(await OnAsync(app, w.Cash)).Id, Assert.Single(await OnAsync(app, w.Cash)).ImportId));
        Assert.Empty(await OnAsync(app, w.Target));
        Assert.Equal(0, await MatchKit.TombstonesAsync(app, w.Cash));
    }

    [Fact]
    public async Task Merging_the_cash_leg_of_a_payment_the_card_has_seen_too_is_refused()
    {
        await using var app = BankFeedApp.Start();
        var w = await StartAsync(app);
        var (cash, _) = await MergedAsync(app, w);
        var typed = await MatchKit.TypedAsync(w.Api, w.Cash, "2026-11-30", -8000);

        await TestApi.Problem(await w.Api.Post("/api/transactions/merge", new { bankId = cash.Id, typedId = typed }), HttpStatusCode.Conflict);

        await LegsAsync(app, w);
    }

    [Fact]
    public async Task A_transfer_typed_by_hand_whose_cash_side_the_bank_has_matched_takes_the_seven_days()
    {
        await using var app = BankFeedApp.Start();
        var w = await StartAsync(app, set: false);
        await w.Api.CreateTransaction(new { accountId = w.Cash, date = "2026-11-12", amountCents = -8000, transferAccountId = w.Target });
        JsonObject[] cash = [Row("tx-1", "2026-11-12", "-80.00")];
        await PulledAsync(app, w, cash);

        await PulledAsync(app, w, cash, [Row("tx-2", "2026-11-19", "80.00")]);

        Assert.Equal(MatchKit.ImportIdOf(CardBank, "tx-2"), (await LegsAsync(app, w)).Other.ImportId);
        Assert.Single(await OnAsync(app, w.Target));
    }
}
