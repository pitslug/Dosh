using System.Net;
using System.Text.Json;
using Budgeting.Api.Payees;
using Budgeting.Api.Tests.Undo;
using Microsoft.EntityFrameworkCore;
using static Budgeting.Api.Tests.Payees.PayeeRuleAutomaticTests;

namespace Budgeting.Api.Tests.Payees;

/// <summary>
/// Payee rules in the Payees window (docs/SPEC.md 4.12, "Payee rules", "Payees window"): <c>rules</c> on <c>GET /payees/all</c>,
/// adding, changing and removing a rule, applying the rules to rows still waiting for approval, the clash refusal, confirming the
/// rule's payee, merge and Unused. Each test has a database of its own (<see cref="UndoApp"/>), because a rule acts on the whole
/// budget. All names and figures are invented.
/// </summary>
public class PayeeRuleWindowTests
{
    private const string Raw = "INVENTED MART 5434 NOWHERE";

    /// <summary>A payee a person typed, with one row.</summary>
    private static async Task<Guid> PayeeAsync(UndoApp app, string name)
    {
        var account = await app.Api.CreateAccount(Budgeting.Api.Tests.Budgets.BudgetKit.Name("Cash"));
        await app.Api.CreateTransaction(new { accountId = account, date = "2026-11-01", amountCents = -100, payeeName = name, categoryId = await app.Api.Spending() });
        return (await app.Api.Get("/api/payees/all")).EnumerateArray().Single(p => p.Str("name") == name).Id();
    }

    private static Task<HttpResponseMessage> AddRule(UndoApp app, Guid payee, string kind, string text) =>
        app.Api.Post($"/api/payees/{payee}/rules", new { kind, text });

    private static async Task<JsonElement> PayeeListed(UndoApp app, Guid id) =>
        (await app.Api.Get("/api/payees/all")).EnumerateArray().Single(p => p.Id() == id);

    private static async Task<Payee> StoredPayeeAsync(UndoApp app, Guid id)
    {
        Payee? payee = null;
        await app.WithDbAsync(async db => payee = await db.Set<Payee>().AsNoTracking().SingleAsync(p => p.Id == id));
        return payee!;
    }

    private static List<(string Kind, string Text)> RulesOf(JsonElement payee) =>
        payee.GetProperty("rules").EnumerateArray().Select(r => (r.Str("kind")!, r.Str("text")!)).ToList();

    // ---------------------------------------------------------------- read

    [Fact]
    public async Task Each_listed_payee_carries_its_rules_by_kind_then_text()
    {
        using var app = new UndoApp();
        var mart = await PayeeAsync(app, "Invented Mart");
        var bakery = await PayeeAsync(app, "Invented Bakery");
        await app.Api.Ok(AddRule(app, mart, "contains", "Mart b"));
        await app.Api.Ok(AddRule(app, mart, "contains", "MART A"));
        await app.Api.Ok(AddRule(app, mart, "equals", "Zed mart"));

        Assert.Equal([("equals", "Zed mart"), ("contains", "MART A"), ("contains", "Mart b")], RulesOf(await PayeeListed(app, mart)));
        Assert.Empty(RulesOf(await PayeeListed(app, bakery)));
        var rule = (await PayeeListed(app, mart)).GetProperty("rules")[0];
        Assert.Equal(JsonValueKind.String, rule.GetProperty("id").ValueKind);
    }

    // ---------------------------------------------------------------- add

    [Fact]
    public async Task Adding_a_rule_cleans_its_text_answers_the_payee_and_records_no_undo_step()
    {
        using var app = new UndoApp();
        var mart = await PayeeAsync(app, "Invented Mart");
        var steps = 0;
        await app.WithDbAsync(async db => steps = await db.Set<Budgeting.Api.Undo.UndoStep>().CountAsync());

        var answer = await app.Api.Ok(AddRule(app, mart, "contains", "  invented    mart  "));

        Assert.Equal(mart, answer.GetProperty("payee").Id());
        Assert.Equal([("contains", "invented mart")], RulesOf(answer.GetProperty("payee")));
        Assert.Equal(0, answer.GetProperty("applied").GetInt32());
        var stored = Assert.Single(await RulesAsync(app));
        Assert.Equal(("invented mart", "INVENTED MART", mart), (stored.Text, stored.NormalisedText, stored.PayeeId));
        await app.WithDbAsync(async db => Assert.Equal(steps, await db.Set<Budgeting.Api.Undo.UndoStep>().CountAsync()));
    }

    [Fact]
    public async Task Adding_a_rule_moves_the_waiting_rows_of_provisional_payees_it_now_matches_and_no_others()
    {
        using var app = new UndoApp();
        var mart = await PayeeAsync(app, "Invented Mart");
        var waiting = await SeedAsync(app, count: 2);
        // Each left alone for one reason only: approved; its payee not provisional; a name the rule does not match.
        var approved = await SeedAsync(app, name: "INVENTED MART 0001 APPROVED", waiting: false);
        var confirmed = await SeedAsync(app, name: "INVENTED MART 0002 CONFIRMED", provisional: false);
        var other = await SeedAsync(app, name: "INVENTED BAKERY 0003");

        var answer = await app.Api.Ok(AddRule(app, mart, "contains", "Invented Mart"));

        Assert.Equal(2, answer.GetProperty("applied").GetInt32());
        foreach (var id in waiting.Rows) Assert.Equal(mart, (await RowAsync(app, id)).PayeeId);
        Assert.Equal(approved.Provisional, (await RowAsync(app, approved.Rows[0])).PayeeId);
        Assert.Equal(confirmed.Provisional, (await RowAsync(app, confirmed.Rows[0])).PayeeId);
        Assert.Equal(other.Provisional, (await RowAsync(app, other.Rows[0])).PayeeId);
    }

    [Fact]
    public async Task Adding_a_rule_applies_every_rule_so_an_equals_rule_still_wins_the_rows_it_matches()
    {
        using var app = new UndoApp();
        var mart = await PayeeAsync(app, "Invented Mart");
        var exact = await PayeeAsync(app, "Invented Exact Mart");
        var waiting = await SeedAsync(app, count: 2);
        await app.WithDbAsync(async db =>
        {
            db.Add(PayeeRuleArrivalTests.Rule(PayeeRuleKind.Equals, Raw, exact));
            await db.SaveChangesAsync();
        });

        var answer = await app.Api.Ok(AddRule(app, mart, "contains", "Invented Mart"));

        Assert.Equal(2, answer.GetProperty("applied").GetInt32());
        foreach (var id in waiting.Rows) Assert.Equal(exact, (await RowAsync(app, id)).PayeeId);
    }

    [Fact]
    public async Task A_rule_made_for_a_provisional_payee_confirms_it()
    {
        using var app = new UndoApp();
        var seeded = await SeedAsync(app, name: "INVENTED KIOSK 77");

        await app.Api.Ok(AddRule(app, seeded.Provisional, "equals", "Invented Kiosk"));

        Assert.False((await StoredPayeeAsync(app, seeded.Provisional)).IsProvisional);
    }

    [Fact]
    public async Task A_rule_whose_kind_and_text_another_rule_has_is_refused_and_another_kind_is_not()
    {
        using var app = new UndoApp();
        var mart = await PayeeAsync(app, "Invented Mart");
        var bakery = await PayeeAsync(app, "Invented Bakery");
        await app.Api.Ok(AddRule(app, mart, "contains", "Invented Mart"));

        var refused = await AddRule(app, bakery, "contains", " INVENTED   mart ");

        Assert.Equal("Another rule already uses this text.", await UndoApp.Refused(refused, HttpStatusCode.Conflict, "payee_rule_exists"));
        await app.Api.Ok(AddRule(app, bakery, "equals", "Invented Mart"));
        Assert.Equal(2, (await RulesAsync(app)).Count);
    }

    [Fact]
    public async Task Adding_a_rule_refuses_an_unknown_payee_no_kind_and_empty_text()
    {
        using var app = new UndoApp();
        var mart = await PayeeAsync(app, "Invented Mart");

        await TestApi.Problem(await AddRule(app, Guid.NewGuid(), "equals", "x"), HttpStatusCode.NotFound);
        await TestApi.Problem(await app.Api.Post($"/api/payees/{mart}/rules", new { text = "x" }), HttpStatusCode.BadRequest);
        await TestApi.Problem(await AddRule(app, mart, "startsWith", "x"), HttpStatusCode.BadRequest);
        await TestApi.Problem(await AddRule(app, mart, "equals", "   "), HttpStatusCode.BadRequest);
        await TestApi.Problem(await AddRule(app, mart, "equals", new string('x', 201)), HttpStatusCode.BadRequest);
        Assert.Empty(await RulesAsync(app));
    }

    // ---------------------------------------------------------------- change

    [Fact]
    public async Task Changing_a_rules_text_applies_the_rules_to_waiting_rows()
    {
        using var app = new UndoApp();
        var mart = await PayeeAsync(app, "Invented Mart");
        var waiting = await SeedAsync(app, count: 2);
        var rule = (await app.Api.Ok(AddRule(app, mart, "contains", "Nothing Like It"))).GetProperty("payee").GetProperty("rules")[0].Id();

        var answer = await app.Api.Ok(app.Api.Patch($"/api/payee-rules/{rule}", new { text = "invented mart" }));

        Assert.Equal((mart, 2), (answer.GetProperty("payee").Id(), answer.GetProperty("applied").GetInt32()));
        foreach (var id in waiting.Rows) Assert.Equal(mart, (await RowAsync(app, id)).PayeeId);
    }

    [Fact]
    public async Task Changing_a_rules_kind_applies_the_rules_to_waiting_rows()
    {
        using var app = new UndoApp();
        var mart = await PayeeAsync(app, "Invented Mart");
        var waiting = await SeedAsync(app);
        var rule = (await app.Api.Ok(AddRule(app, mart, "equals", "Invented Mart"))).GetProperty("payee").GetProperty("rules")[0].Id();

        var answer = await app.Api.Ok(app.Api.Patch($"/api/payee-rules/{rule}", new { kind = "contains" }));

        Assert.Equal(1, answer.GetProperty("applied").GetInt32());
        Assert.Equal(mart, (await RowAsync(app, waiting.Rows[0])).PayeeId);
    }

    [Fact]
    public async Task Pointing_a_rule_at_another_payee_answers_that_payee_confirms_it_and_moves_the_waiting_rows_there()
    {
        using var app = new UndoApp();
        var mart = await PayeeAsync(app, "Invented Mart");
        var kiosk = await SeedAsync(app, name: "INVENTED KIOSK 77");
        var rule = (await app.Api.Ok(AddRule(app, mart, "contains", "Nothing Like It"))).GetProperty("payee").GetProperty("rules")[0].Id();
        var waiting = await SeedAsync(app, name: "NOTHING LIKE IT 9");
        // The add moved that row to Invented Mart only if it was there before the add; it was not, so it waits on its own payee.
        Assert.Equal(waiting.Provisional, (await RowAsync(app, waiting.Rows[0])).PayeeId);

        var answer = await app.Api.Ok(app.Api.Patch($"/api/payee-rules/{rule}", new { payeeId = kiosk.Provisional }));

        Assert.Equal((kiosk.Provisional, 1), (answer.GetProperty("payee").Id(), answer.GetProperty("applied").GetInt32()));
        Assert.False((await StoredPayeeAsync(app, kiosk.Provisional)).IsProvisional);
        Assert.Equal(kiosk.Provisional, (await RowAsync(app, waiting.Rows[0])).PayeeId);
        Assert.Empty(RulesOf(await PayeeListed(app, mart)));
    }

    [Fact]
    public async Task A_change_onto_another_rules_kind_and_text_is_refused()
    {
        using var app = new UndoApp();
        var mart = await PayeeAsync(app, "Invented Mart");
        await app.Api.Ok(AddRule(app, mart, "contains", "Invented Mart"));
        var rule = (await app.Api.Ok(AddRule(app, mart, "equals", "Invented Mart"))).GetProperty("payee").GetProperty("rules")[0].Id();

        var refused = await app.Api.Patch($"/api/payee-rules/{rule}", new { kind = "contains" });

        Assert.Equal("Another rule already uses this text.", await UndoApp.Refused(refused, HttpStatusCode.Conflict, "payee_rule_exists"));
        // Its own kind and text again is no clash.
        await app.Api.Ok(app.Api.Patch($"/api/payee-rules/{rule}", new { kind = "equals", text = "INVENTED MART" }));
    }

    [Fact]
    public async Task Changing_a_rule_refuses_an_unknown_rule_and_an_unknown_payee()
    {
        using var app = new UndoApp();
        var mart = await PayeeAsync(app, "Invented Mart");
        var rule = (await app.Api.Ok(AddRule(app, mart, "contains", "Invented Mart"))).GetProperty("payee").GetProperty("rules")[0].Id();

        await TestApi.Problem(await app.Api.Patch($"/api/payee-rules/{Guid.NewGuid()}", new { text = "x" }), HttpStatusCode.NotFound);
        await TestApi.Problem(await app.Api.Patch($"/api/payee-rules/{rule}", new { payeeId = Guid.NewGuid() }), HttpStatusCode.NotFound);
        await TestApi.Problem(await app.Api.Patch($"/api/payee-rules/{rule}", new { text = " " }), HttpStatusCode.BadRequest);
        Assert.Equal(mart, Assert.Single(await RulesAsync(app)).PayeeId);
    }

    // ---------------------------------------------------------------- delete

    [Fact]
    public async Task Deleting_a_rule_moves_nothing()
    {
        using var app = new UndoApp();
        var mart = await PayeeAsync(app, "Invented Mart");
        var rule = (await app.Api.Ok(AddRule(app, mart, "contains", "Invented Mart"))).GetProperty("payee").GetProperty("rules")[0].Id();
        var waiting = await SeedAsync(app);
        var exact = await PayeeAsync(app, "Invented Exact");
        // Removing the contains rule would leave this equals rule matching the row; deleting still moves nothing.
        await app.WithDbAsync(async db =>
        {
            db.Add(PayeeRuleArrivalTests.Rule(PayeeRuleKind.Equals, Raw, exact));
            await db.SaveChangesAsync();
        });

        Assert.Equal(HttpStatusCode.NoContent, (await app.Api.Delete($"/api/payee-rules/{rule}")).StatusCode);

        Assert.Equal(waiting.Provisional, (await RowAsync(app, waiting.Rows[0])).PayeeId);
        Assert.Equal(exact, Assert.Single(await RulesAsync(app)).PayeeId);
        await TestApi.Problem(await app.Api.Delete($"/api/payee-rules/{rule}"), HttpStatusCode.NotFound);
    }

    // ---------------------------------------------------------------- merge and unused

    [Fact]
    public async Task Merging_a_payee_moves_its_rules_to_the_payee_merged_into()
    {
        using var app = new UndoApp();
        var mart = await PayeeAsync(app, "Invented Mart");
        var store = await PayeeAsync(app, "Invented Store");
        await app.Api.Ok(AddRule(app, mart, "contains", "Invented Mart"));
        await app.Api.Ok(AddRule(app, store, "contains", "Invented Store"));

        var answer = await app.Api.Ok(app.Api.Post($"/api/payees/{mart}/merge", new { intoId = store }));

        Assert.Equal([("contains", "Invented Mart"), ("contains", "Invented Store")], RulesOf(answer));
        Assert.All(await RulesAsync(app), r => Assert.Equal(store, r.PayeeId));
    }

    [Fact]
    public async Task A_payee_a_rule_points_to_is_not_unused_so_neither_delete_removes_it()
    {
        using var app = new UndoApp();
        var mart = await PayeeAsync(app, "Invented Mart");
        var row = (await app.Api.Get("/api/transactions")).GetProperty("transactions").EnumerateArray().Single(t => t.Str("payeeName") == "Invented Mart").Id();
        await app.Api.Ok(app.Api.Delete($"/api/transactions/{row}"));
        Assert.True((await PayeeListed(app, mart)).GetProperty("unused").GetBoolean());

        var added = await app.Api.Ok(AddRule(app, mart, "contains", "Invented Mart"));

        Assert.False(added.GetProperty("payee").GetProperty("unused").GetBoolean());
        Assert.False((await PayeeListed(app, mart)).GetProperty("unused").GetBoolean());
        await TestApi.Problem(await app.Api.Post("/api/payees/delete-unused", new { expectedCount = 1 }), HttpStatusCode.Conflict);
        Assert.Equal(0, (await app.Api.Ok(app.Api.Post("/api/payees/delete-unused", new { expectedCount = 0 }))).GetProperty("deletedCount").GetInt32());
        Assert.Equal("Invented Mart is used by transactions or rules, so it cannot be deleted. Merge it into another payee instead.",
            await UndoApp.Refused(await app.Api.Delete($"/api/payees/{mart}"), HttpStatusCode.Conflict, null));
        Assert.Single(await RulesAsync(app));
    }

    [Fact]
    public async Task A_payee_used_only_by_transactions_keeps_its_own_refusal_words()
    {
        using var app = new UndoApp();
        var mart = await PayeeAsync(app, "Invented Mart");

        Assert.Equal("Invented Mart is used by transactions, so it cannot be deleted. Merge it into another payee instead.",
            await UndoApp.Refused(await app.Api.Delete($"/api/payees/{mart}"), HttpStatusCode.Conflict, null));
    }

    [Fact]
    public async Task Applying_the_rules_moves_a_waiting_split_rows_lines_with_it()
    {
        using var app = new UndoApp();
        var mart = await PayeeAsync(app, "Invented Mart");
        var seeded = await SeedAsync(app, count: 0);
        var split = await SeedSplitAsync(app, seeded.Account, seeded.Provisional);

        var answer = await app.Api.Ok(AddRule(app, mart, "contains", "Invented Mart"));

        Assert.Equal(1, answer.GetProperty("applied").GetInt32());
        foreach (var id in split.Lines.Prepend(split.Parent)) Assert.Equal(mart, (await RowAsync(app, id)).PayeeId);
    }

    [Fact]
    public async Task Applying_the_rules_leaves_waiting_rows_on_a_closed_account_where_they_are()
    {
        using var app = new UndoApp();
        var mart = await PayeeAsync(app, "Invented Mart");
        var open = await SeedAsync(app);
        var closed = await SeedAsync(app);
        await CloseAsync(app, closed.Account);

        var answer = await app.Api.Ok(AddRule(app, mart, "contains", "Invented Mart"));

        Assert.Equal(1, answer.GetProperty("applied").GetInt32());
        Assert.Equal(mart, (await RowAsync(app, open.Rows[0])).PayeeId);
        Assert.Equal(closed.Provisional, (await RowAsync(app, closed.Rows[0])).PayeeId);
    }

    /// <summary>Closes an account straight in the database: a close by hand refuses an account with waiting rows' balance.</summary>
    internal static async Task CloseAsync(UndoApp app, Guid account) => await app.WithDbAsync(async db =>
    {
        var row = await db.Set<Budgeting.Api.Accounts.Account>().SingleAsync(a => a.Id == account);
        row.IsClosed = true;
        await db.SaveChangesAsync();
    });
}
