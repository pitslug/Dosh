using System.Net;
using Budgeting.Api.Payees;
using Budgeting.Api.Tests.Undo;
using Microsoft.EntityFrameworkCore;
using static Budgeting.Api.Tests.Payees.PayeeRuleAutomaticTests;

namespace Budgeting.Api.Tests.Payees;

/// <summary>
/// Payee rules under races (docs/SPEC.md 4.12, "Payee rules"), interleaved by hand with <see cref="UndoApp.Race"/>: a rule carries
/// a concurrency token, so every writer that read a rule writes with the revision it read, and its payee foreign key is Restrict,
/// so a delete or merge of the payee racing a new rule is refused rather than silently taking the rule. All names are invented.
/// </summary>
public class PayeeRuleRaceTests
{
    private const string Raw = "INVENTED MART 5434 NOWHERE";

    private static bool Saving<T>(DbContext db, EntityState state) where T : class => db.ChangeTracker.Entries<T>().Any(e => e.State == state);

    private static async Task<Guid> PayeeAsync(UndoApp app, string name)
    {
        var account = await app.Api.CreateAccount(Budgeting.Api.Tests.Budgets.BudgetKit.Name("Cash"));
        await app.Api.CreateTransaction(new { accountId = account, date = "2026-11-01", amountCents = -100, payeeName = name, categoryId = await app.Api.Spending() });
        return (await app.Api.Get("/api/payees/all")).EnumerateArray().Single(p => p.Str("name") == name).Id();
    }

    /// <summary>A payee no row names any more (its one row deleted), so it may be deleted.</summary>
    private static async Task<Guid> UnusedPayeeAsync(UndoApp app, string name)
    {
        var id = await PayeeAsync(app, name);
        var row = (await app.Api.Get("/api/transactions")).GetProperty("transactions").EnumerateArray().Single(t => t.Str("payeeName") == name).Id();
        await app.Api.Ok(app.Api.Delete($"/api/transactions/{row}"));
        return id;
    }

    private static async Task<Guid> AddRuleAsync(UndoApp app, Guid payee, string kind, string text) =>
        (await app.Api.Ok(app.Api.Post($"/api/payees/{payee}/rules", new { kind, text }))).GetProperty("payee").GetProperty("rules").EnumerateArray()
            .Single(r => r.Str("text") == text).Id();

    /// <summary>A rule stored straight into the database, so no waiting row moves when it is made.</summary>
    private static async Task<Guid> StoredRuleAsync(UndoApp app, Guid payee, string text)
    {
        var rule = PayeeRuleArrivalTests.Rule(PayeeRuleKind.Equals, text, payee);
        await app.WithDbAsync(async db =>
        {
            db.Add(rule);
            await db.SaveChangesAsync();
        });
        return rule.Id;
    }

    [Fact]
    public async Task A_rule_changed_in_the_window_before_an_undos_save_is_kept_and_the_undo_is_409()
    {
        using var app = new UndoApp();
        var seeded = await SeedAsync(app, count: 1);
        var old = await PayeeAsync(app, "Invented Old Mart");
        var rule = await StoredRuleAsync(app, old, Raw);
        var step = UndoApp.StepOf(await app.Api.Ok(app.Api.Patch($"/api/transactions/{seeded.Rows[0]}", new { payeeName = "Invented Mart" })));
        app.Race.When = db => Saving<Budgeting.Api.Undo.UndoStep>(db, EntityState.Modified);
        app.Race.Race = async () => await app.Api.Ok(app.Api.Patch($"/api/payee-rules/{rule}", new { text = "INVENTED MART 5434" }));

        var response = await app.UndoResponse(step);

        Assert.True(app.Race.Ran);
        Assert.Contains("try again", await UndoApp.Refused(response, HttpStatusCode.Conflict, code: null));
        Assert.Equal("INVENTED MART 5434", Assert.Single(await RulesAsync(app)).Text);
    }

    [Fact]
    public async Task An_edit_replacing_a_rule_changed_meanwhile_is_409_and_the_change_stands()
    {
        using var app = new UndoApp();
        var seeded = await SeedAsync(app, count: 1);
        var old = await PayeeAsync(app, "Invented Old Mart");
        var rule = await StoredRuleAsync(app, old, Raw);
        app.Race.When = db => Saving<PayeeRule>(db, EntityState.Modified);
        // A text no waiting row matches, so the change moves no row and only the rule's token can catch the clash.
        app.Race.Race = async () => await app.Api.Ok(app.Api.Patch($"/api/payee-rules/{rule}", new { text = "INVENTED NOTHING" }));

        var response = await app.Api.Patch($"/api/transactions/{seeded.Rows[0]}", new { payeeName = "Invented Mart" });

        Assert.True(app.Race.Ran);
        await UndoApp.Refused(response, HttpStatusCode.Conflict, code: null);
        var stored = Assert.Single(await RulesAsync(app));
        Assert.Equal(("INVENTED NOTHING", old), (stored.Text, stored.PayeeId));
    }

    [Fact]
    public async Task A_delete_of_a_rule_changed_meanwhile_is_409_and_the_rule_stays()
    {
        using var app = new UndoApp();
        var mart = await PayeeAsync(app, "Invented Mart");
        var rule = await AddRuleAsync(app, mart, "contains", "Invented Mart");
        app.Race.When = db => Saving<PayeeRule>(db, EntityState.Deleted);
        app.Race.Race = async () => await app.Api.Ok(app.Api.Patch($"/api/payee-rules/{rule}", new { text = "Invented Mart Two" }));

        var response = await app.Api.Delete($"/api/payee-rules/{rule}");

        Assert.True(app.Race.Ran);
        await UndoApp.Refused(response, HttpStatusCode.Conflict, code: null);
        Assert.Equal("Invented Mart Two", Assert.Single(await RulesAsync(app)).Text);
    }

    [Fact]
    public async Task A_change_of_a_rule_changed_meanwhile_is_409()
    {
        using var app = new UndoApp();
        var mart = await PayeeAsync(app, "Invented Mart");
        var rule = await AddRuleAsync(app, mart, "contains", "Invented Mart");
        app.Race.When = db => Saving<PayeeRule>(db, EntityState.Modified);
        app.Race.Race = async () => await app.Api.Ok(app.Api.Patch($"/api/payee-rules/{rule}", new { text = "Invented Mart Two" }));

        var response = await app.Api.Patch($"/api/payee-rules/{rule}", new { kind = "equals" });

        Assert.True(app.Race.Ran);
        await UndoApp.Refused(response, HttpStatusCode.Conflict, code: null);
        Assert.Equal((PayeeRuleKind.Contains, "Invented Mart Two"), (Assert.Single(await RulesAsync(app)).Kind, Assert.Single(await RulesAsync(app)).Text));
    }

    [Fact]
    public async Task Deleting_a_payee_while_a_rule_for_it_is_added_is_409_and_both_stay()
    {
        using var app = new UndoApp();
        var payee = await UnusedPayeeAsync(app, "Invented Kiosk");
        app.Race.When = db => Saving<Payee>(db, EntityState.Deleted);
        app.Race.Race = async () => await AddRuleAsync(app, payee, "equals", "INVENTED KIOSK 77");

        var response = await app.Api.Delete($"/api/payees/{payee}");

        Assert.True(app.Race.Ran);
        await UndoApp.Refused(response, HttpStatusCode.Conflict, code: null);
        Assert.Equal(payee, Assert.Single(await RulesAsync(app)).PayeeId);
    }

    [Fact]
    public async Task Merging_a_payee_while_a_rule_for_it_is_added_is_409_and_the_rule_stays()
    {
        using var app = new UndoApp();
        var first = await PayeeAsync(app, "Invented Kiosk");
        var into = await PayeeAsync(app, "Invented Store");
        app.Race.When = db => Saving<Payee>(db, EntityState.Deleted);
        app.Race.Race = async () => await AddRuleAsync(app, first, "equals", "INVENTED KIOSK 77");

        var response = await app.Api.Post($"/api/payees/{first}/merge", new { intoId = into });

        Assert.True(app.Race.Ran);
        await UndoApp.Refused(response, HttpStatusCode.Conflict, code: null);
        Assert.Equal(first, Assert.Single(await RulesAsync(app)).PayeeId);
    }

    [Fact]
    public async Task Two_edits_making_the_same_rule_at_once_leave_one_rule_and_the_second_is_409()
    {
        using var app = new UndoApp();
        var seeded = await SeedAsync(app, count: 2);
        app.Race.When = db => Saving<PayeeRule>(db, EntityState.Added);
        app.Race.Race = async () => await app.Api.Ok(app.Api.Patch($"/api/transactions/{seeded.Rows[1]}", new { payeeName = "Invented Other Mart" }));

        var response = await app.Api.Patch($"/api/transactions/{seeded.Rows[0]}", new { payeeName = "Invented Mart" });

        Assert.True(app.Race.Ran);
        await UndoApp.Refused(response, HttpStatusCode.Conflict, code: null);
        var rule = Assert.Single(await RulesAsync(app));
        Assert.Equal((Raw, (await RowAsync(app, seeded.Rows[1])).PayeeId), (rule.Text, (Guid?)rule.PayeeId));
    }
}
