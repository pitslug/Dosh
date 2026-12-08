using System.Net;
using System.Text.Json;
using Budgeting.Api.BankFeed;
using Budgeting.Api.Payees;
using Budgeting.Api.Tests.Undo;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Payees;

/// <summary>
/// The payee rule made automatically (docs/SPEC.md 4.12, "Payee rules", "Made automatically"): a hand edit that changes the
/// payee of a bank feed row still waiting for approval, from a provisional payee to another, saves the rule equals the
/// provisional payee's name and moves the provisional payee's other waiting rows, in the same save and undo step. Bank feed
/// rows are stored straight into the database, as a pull leaves them. All names and figures are invented.
/// </summary>
public class PayeeRuleAutomaticTests
{
    private const string Raw = "INVENTED MART 5434 NOWHERE";

    internal sealed record Seeded(Guid Account, Guid Provisional, List<Guid> Rows);

    /// <summary>A provisional payee named <paramref name="name"/> and <paramref name="count"/> rows naming it, as the feed leaves them.</summary>
    internal static async Task<Seeded> SeedAsync(UndoApp app, int count = 1, string name = Raw, bool provisional = true, bool waiting = true,
        bool fed = true, Guid? account = null)
    {
        var accountId = account ?? await app.Api.CreateAccount(BudgetKitName("Everyday"));
        var payee = new Payee { Name = name, IsProvisional = provisional };
        // An approved row has been cleared, so it has a category.
        Guid? category = waiting ? null : await app.Api.Spending();
        var ids = new List<Guid>();
        await app.WithDbAsync(async db =>
        {
            if (await db.Set<PayeeName>().AnyAsync(n => n.NormalisedName == Payee.Normalise(name)))
                payee = await db.Set<PayeeName>().Where(n => n.NormalisedName == Payee.Normalise(name)).Join(db.Set<Payee>(), n => n.PayeeId, p => p.Id, (n, p) => p).SingleAsync();
            else
            {
                db.Add(payee);
                db.Add(new PayeeName { PayeeId = payee.Id, Name = name, NormalisedName = Payee.Normalise(name) });
            }
            for (var i = 0; i < count; i++)
            {
                var row = new Transaction
                {
                    AccountId = accountId, Date = new DateOnly(2026, 11, 2 + i), AmountCents = -1234 - i, PayeeId = payee.Id, CategoryId = category, Memo = "",
                    State = waiting ? TransactionState.Uncleared : TransactionState.Cleared, NeedsApproval = waiting,
                    ImportId = fed ? FeedRows.ImportIdFor("acct-auto", Guid.NewGuid().ToString()) : "http:" + Guid.NewGuid(),
                    CreatedAt = Budgeting.Api.Data.Timestamps.ToMicroseconds(DateTimeOffset.UtcNow),
                };
                db.Add(row);
                ids.Add(row.Id);
            }
            await db.SaveChangesAsync();
        });
        return new Seeded(accountId, payee.Id, ids);
    }

    /// <summary>A waiting bank feed split row naming <paramref name="payee"/>: its lines carry the parent's payee and no import id.</summary>
    internal static async Task<(Guid Parent, List<Guid> Lines)> SeedSplitAsync(UndoApp app, Guid account, Guid payee)
    {
        var category = await app.Api.Spending();
        var parent = new Transaction
        {
            AccountId = account, Date = new DateOnly(2026, 11, 9), AmountCents = -3000, PayeeId = payee, Memo = "", State = TransactionState.Uncleared,
            NeedsApproval = true, ImportId = FeedRows.ImportIdFor("acct-auto", Guid.NewGuid().ToString()),
            CreatedAt = Budgeting.Api.Data.Timestamps.ToMicroseconds(DateTimeOffset.UtcNow),
        };
        var lines = Enumerable.Range(0, 2).Select(i => new Transaction
        {
            AccountId = account, Date = parent.Date, AmountCents = -1500, PayeeId = payee, CategoryId = category, Memo = "", SplitParentId = parent.Id,
            State = TransactionState.Uncleared, NeedsApproval = true, CreatedAt = parent.CreatedAt.AddMicroseconds(i + 1),
        }).ToList();
        await app.WithDbAsync(async db =>
        {
            db.Add(parent);
            db.AddRange(lines);
            await db.SaveChangesAsync();
        });
        return (parent.Id, lines.Select(l => l.Id).ToList());
    }

    private static string BudgetKitName(string prefix) => Budgeting.Api.Tests.Budgets.BudgetKit.Name(prefix);

    internal static async Task<List<PayeeRule>> RulesAsync(UndoApp app)
    {
        List<PayeeRule> rules = [];
        await app.WithDbAsync(async db => rules = await db.Set<PayeeRule>().AsNoTracking().ToListAsync());
        return rules;
    }

    internal static async Task<Transaction> RowAsync(UndoApp app, Guid id)
    {
        Transaction? row = null;
        await app.WithDbAsync(async db => row = await db.Set<Transaction>().AsNoTracking().SingleAsync(t => t.Id == id));
        return row!;
    }

    private static async Task<Guid?> PayeeIdNamedAsync(UndoApp app, string name)
    {
        Guid? id = null;
        await app.WithDbAsync(async db => id = await db.Set<Payee>().Where(p => p.Name == name).Select(p => (Guid?)p.Id).SingleOrDefaultAsync());
        return id;
    }

    private static Task<JsonElement> RenamePayee(UndoApp app, Guid row, string payeeName, bool approve = false) =>
        approve ? app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { payeeName, approveIfReady = true }))
            : app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { payeeName }));

    private static void AssertNoRuleMade(JsonElement answer) =>
        Assert.True(answer.GetProperty("ruleMade").ValueKind == JsonValueKind.Null, "A rule was made: " + answer.GetRawText());

    // ---------------------------------------------------------------- made

    [Fact]
    public async Task Changing_a_waiting_bank_rows_payee_from_a_provisional_payee_saves_an_equals_rule_and_moves_its_other_waiting_rows()
    {
        using var app = new UndoApp();
        var seeded = await SeedAsync(app, count: 3);
        // A waiting row on another account names the same provisional payee: it moves too.
        var elsewhere = await SeedAsync(app, count: 1);
        Assert.Equal(seeded.Provisional, elsewhere.Provisional);

        var answer = await RenamePayee(app, seeded.Rows[0], "Invented Mart");

        var mart = (await PayeeIdNamedAsync(app, "Invented Mart"))!.Value;
        var rule = Assert.Single(await RulesAsync(app));
        Assert.Equal((PayeeRuleKind.Equals, Raw, Payee.Normalise(Raw), mart), (rule.Kind, rule.Text, rule.NormalisedText, rule.PayeeId));
        foreach (var id in seeded.Rows.Concat(elsewhere.Rows)) Assert.Equal(mart, (await RowAsync(app, id)).PayeeId);
        // The moved rows stay waiting: only the edited row was edited.
        Assert.True((await RowAsync(app, seeded.Rows[1])).NeedsApproval);
        var made = answer.GetProperty("ruleMade");
        Assert.Equal(("equals", Raw, "Invented Mart", 3), (made.Str("kind"), made.Str("text"), made.Str("payeeName"), made.GetProperty("moved").GetInt32()));
        // One step holds the edit, the moved rows and the rule.
        UndoApp.StepOf(answer);
    }

    [Fact]
    public async Task Save_that_approves_the_waiting_row_while_changing_its_payee_still_makes_the_rule()
    {
        using var app = new UndoApp();
        var category = await app.Api.Spending();
        var seeded = await SeedAsync(app, count: 2);

        var answer = await app.Api.Ok(app.Api.Patch($"/api/transactions/{seeded.Rows[0]}", new { payeeName = "Invented Mart", categoryId = category, approveIfReady = true }));

        Assert.True(answer.GetProperty("approvedNow").GetBoolean());
        Assert.Equal(1, answer.GetProperty("ruleMade").GetProperty("moved").GetInt32());
        Assert.Single(await RulesAsync(app));
    }

    [Fact]
    public async Task A_rule_with_the_same_kind_and_text_is_replaced_not_added()
    {
        using var app = new UndoApp();
        var seeded = await SeedAsync(app);
        await app.Api.CreateTransaction(new { accountId = seeded.Account, date = "2026-11-01", amountCents = -100, payeeName = "Invented Old Mart", categoryId = await app.Api.Spending() });
        var old = (await PayeeIdNamedAsync(app, "Invented Old Mart"))!.Value;
        var existing = PayeeRuleArrivalTests.Rule(PayeeRuleKind.Equals, "invented mart 5434   nowhere", old);
        await app.WithDbAsync(async db =>
        {
            db.Add(existing);
            await db.SaveChangesAsync();
        });

        await RenamePayee(app, seeded.Rows[0], "Invented Mart");

        var rule = Assert.Single(await RulesAsync(app));
        Assert.Equal((existing.Id, await PayeeIdNamedAsync(app, "Invented Mart")), (rule.Id, (Guid?)rule.PayeeId));
    }

    [Fact]
    public async Task The_provisional_payees_waiting_rows_on_a_closed_account_are_not_moved_so_undo_never_meets_one()
    {
        using var app = new UndoApp();
        var seeded = await SeedAsync(app, count: 2);
        var closed = await SeedAsync(app, count: 1);
        await PayeeRuleWindowTests.CloseAsync(app, closed.Account);

        var answer = await RenamePayee(app, seeded.Rows[0], "Invented Mart");

        Assert.Equal(1, answer.GetProperty("ruleMade").GetProperty("moved").GetInt32());
        Assert.Equal(closed.Provisional, (await RowAsync(app, closed.Rows[0])).PayeeId);
        await app.Undo(UndoApp.StepOf(answer));
        Assert.Equal(seeded.Provisional, (await RowAsync(app, seeded.Rows[1])).PayeeId);
    }

    [Fact]
    public async Task A_waiting_split_rows_lines_move_with_it()
    {
        using var app = new UndoApp();
        var seeded = await SeedAsync(app, count: 1);
        var split = await SeedSplitAsync(app, seeded.Account, seeded.Provisional);

        var answer = await RenamePayee(app, seeded.Rows[0], "Invented Mart");

        var mart = (await PayeeIdNamedAsync(app, "Invented Mart"))!.Value;
        Assert.Equal(1, answer.GetProperty("ruleMade").GetProperty("moved").GetInt32());
        foreach (var id in split.Lines.Prepend(split.Parent)) Assert.Equal(mart, (await RowAsync(app, id)).PayeeId);
    }

    [Fact]
    public async Task Undo_is_refused_as_changed_afterwards_when_a_moved_row_was_approved_since()
    {
        using var app = new UndoApp();
        var category = await app.Api.Spending();
        var seeded = await SeedAsync(app, count: 2);
        var step = UndoApp.StepOf(await RenamePayee(app, seeded.Rows[0], "Invented Mart"));
        await app.Api.Ok(app.Api.Patch($"/api/transactions/{seeded.Rows[1]}", new { categoryId = category, approveIfReady = true }));

        await UndoApp.Refused(await app.UndoResponse(step), HttpStatusCode.Conflict, Budgeting.Api.Undo.UndoService.StaleCode);

        Assert.Single(await RulesAsync(app));
    }

    // ---------------------------------------------------------------- not made (each clause alone)

    [Fact]
    public async Task No_rule_for_a_row_already_approved()
    {
        using var app = new UndoApp();
        var seeded = await SeedAsync(app, count: 2, waiting: false);

        AssertNoRuleMade(await RenamePayee(app, seeded.Rows[0], "Invented Mart"));

        Assert.Empty(await RulesAsync(app));
        Assert.Equal(seeded.Provisional, (await RowAsync(app, seeded.Rows[1])).PayeeId);
    }

    [Fact]
    public async Task No_rule_for_a_waiting_row_that_did_not_come_from_the_bank_feed()
    {
        using var app = new UndoApp();
        var seeded = await SeedAsync(app, count: 2, fed: false);

        AssertNoRuleMade(await RenamePayee(app, seeded.Rows[0], "Invented Mart"));

        Assert.Empty(await RulesAsync(app));
        Assert.Equal(seeded.Provisional, (await RowAsync(app, seeded.Rows[1])).PayeeId);
    }

    [Fact]
    public async Task No_rule_when_the_old_payee_is_not_provisional()
    {
        using var app = new UndoApp();
        var seeded = await SeedAsync(app, count: 2, provisional: false);

        AssertNoRuleMade(await RenamePayee(app, seeded.Rows[0], "Invented Mart"));

        Assert.Empty(await RulesAsync(app));
        Assert.Equal(seeded.Provisional, (await RowAsync(app, seeded.Rows[1])).PayeeId);
    }

    [Fact]
    public async Task No_rule_when_the_payee_stays_the_same()
    {
        using var app = new UndoApp();
        var seeded = await SeedAsync(app, count: 2);

        // Another spelling of the same name resolves to the same payee: no change of payee.
        AssertNoRuleMade(await RenamePayee(app, seeded.Rows[0], "invented mart 5434 nowhere"));

        Assert.Empty(await RulesAsync(app));
        Assert.Equal(seeded.Provisional, (await RowAsync(app, seeded.Rows[1])).PayeeId);
    }

    [Fact]
    public async Task No_rule_from_an_edit_that_leaves_the_payee_alone_from_approving_or_from_a_bulk_change()
    {
        using var app = new UndoApp();
        var category = await app.Api.Spending();
        var seeded = await SeedAsync(app, count: 3);

        AssertNoRuleMade(await app.Api.Ok(app.Api.Patch($"/api/transactions/{seeded.Rows[0]}", new { memo = "changed" })));
        AssertNoRuleMade(await app.Api.Ok(app.Api.Patch($"/api/transactions/{seeded.Rows[0]}", new { categoryId = category, approveIfReady = true })));
        await app.Api.Ok(app.Api.Post("/api/transactions/bulk", new { ids = new[] { seeded.Rows[1] }, action = "setCategory", categoryId = category }));
        await app.Api.Ok(app.Api.Patch($"/api/transactions/{seeded.Rows[1]}", new { state = "cleared" }));

        Assert.Empty(await RulesAsync(app));
        Assert.Equal(seeded.Provisional, (await RowAsync(app, seeded.Rows[2])).PayeeId);
    }

    // ---------------------------------------------------------------- undo and redo

    [Fact]
    public async Task Undo_puts_the_rows_back_and_removes_the_rule_and_redo_makes_them_again()
    {
        using var app = new UndoApp();
        var seeded = await SeedAsync(app, count: 3);

        var step = await app.RoundTripAsync(() => RenamePayee(app, seeded.Rows[0], "Invented Mart"));

        // The round trip ends undone.
        Assert.Empty(await RulesAsync(app));
        foreach (var id in seeded.Rows) Assert.Equal(seeded.Provisional, (await RowAsync(app, id)).PayeeId);
        await app.Redo(step);
        var mart = (await PayeeIdNamedAsync(app, "Invented Mart"))!.Value;
        var rule = Assert.Single(await RulesAsync(app));
        Assert.Equal((PayeeRuleKind.Equals, Raw, mart), (rule.Kind, rule.Text, rule.PayeeId));
        foreach (var id in seeded.Rows) Assert.Equal(mart, (await RowAsync(app, id)).PayeeId);
    }

    [Fact]
    public async Task Undo_of_an_edit_that_replaced_a_rule_puts_the_replaced_rule_back()
    {
        using var app = new UndoApp();
        var seeded = await SeedAsync(app, count: 2);
        await app.Api.CreateTransaction(new { accountId = seeded.Account, date = "2026-11-01", amountCents = -100, payeeName = "Invented Old Mart", categoryId = await app.Api.Spending() });
        var old = (await PayeeIdNamedAsync(app, "Invented Old Mart"))!.Value;
        var existing = PayeeRuleArrivalTests.Rule(PayeeRuleKind.Equals, Raw, old);
        await app.WithDbAsync(async db =>
        {
            db.Add(existing);
            await db.SaveChangesAsync();
        });

        var step = UndoApp.StepOf(await RenamePayee(app, seeded.Rows[0], "Invented Mart"));
        await app.Undo(step);

        var back = Assert.Single(await RulesAsync(app));
        Assert.Equal((existing.Id, PayeeRuleKind.Equals, Raw, old), (back.Id, back.Kind, back.Text, back.PayeeId));
        await app.Redo(step);
        Assert.Equal((existing.Id, await PayeeIdNamedAsync(app, "Invented Mart")), (Assert.Single(await RulesAsync(app)).Id, (Guid?)Assert.Single(await RulesAsync(app)).PayeeId));
    }

    [Fact]
    public async Task Undo_is_refused_as_changed_afterwards_when_the_rule_was_removed_since()
    {
        using var app = new UndoApp();
        var seeded = await SeedAsync(app, count: 2);
        var step = UndoApp.StepOf(await RenamePayee(app, seeded.Rows[0], "Invented Mart"));
        var rule = Assert.Single(await RulesAsync(app));
        Assert.Equal(HttpStatusCode.NoContent, (await app.Api.Delete($"/api/payee-rules/{rule.Id}")).StatusCode);

        await UndoApp.Refused(await app.UndoResponse(step), HttpStatusCode.Conflict, Budgeting.Api.Undo.UndoService.StaleCode);

        Assert.Equal((await PayeeIdNamedAsync(app, "Invented Mart"))!.Value, (await RowAsync(app, seeded.Rows[1])).PayeeId);
    }

    [Fact]
    public async Task Redo_is_refused_as_changed_afterwards_when_another_rule_took_the_text_meanwhile()
    {
        using var app = new UndoApp();
        var seeded = await SeedAsync(app, count: 1);
        var step = UndoApp.StepOf(await RenamePayee(app, seeded.Rows[0], "Invented Mart"));
        await app.Undo(step);
        var mart = (await PayeeIdNamedAsync(app, "Invented Mart"))!.Value;
        await app.WithDbAsync(async db =>
        {
            db.Add(PayeeRuleArrivalTests.Rule(PayeeRuleKind.Equals, Raw, mart));
            await db.SaveChangesAsync();
        });

        await UndoApp.Refused(await app.RedoResponse(step), HttpStatusCode.Conflict, Budgeting.Api.Undo.UndoService.StaleCode);
    }
}
