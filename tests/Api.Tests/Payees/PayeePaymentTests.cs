using System.Net;
using System.Text.Json;
using Budgeting.Api.Payees;
using Budgeting.Api.Tests.Budgets;
using Budgeting.Api.Tests.Undo;
using Budgeting.Api.Undo;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Payees;

/// <summary>
/// The payee setting of payments from the bank (docs/SPEC.md 4.24): choosing it in the Payees window, learning it from an edit with
/// undo and redo, and what it does to unused payees, merges and a budget's deletion. All names and figures are invented.
/// </summary>
public class PayeePaymentTests
{
    private const string Raw = "INVENTED CARD PAYMENT 0042";

    private static async Task<Guid> PayeeAsync(UndoApp app, string name, Guid? pays = null)
    {
        var payee = new Payee { Name = name, PaymentAccountId = pays };
        await app.WithDbAsync(async db =>
        {
            db.Add(payee);
            db.Add(new PayeeName { PayeeId = payee.Id, Name = name, NormalisedName = Payee.Normalise(name) });
            await db.SaveChangesAsync();
        });
        return payee.Id;
    }

    private static async Task<(Guid? Pays, bool Provisional)> StoredAsync(UndoApp app, Guid id)
    {
        (Guid?, bool) stored = default;
        await app.WithDbAsync(async db =>
        {
            var p = await db.Set<Payee>().AsNoTracking().SingleAsync(p => p.Id == id);
            stored = (p.PaymentAccountId, p.IsProvisional);
        });
        return stored;
    }

    private static Task<Guid> CardAsync(UndoApp app, string name = "Invented Card") => app.Api.CreateAccount(name, "credit", -50000);

    private static Task<Guid> LoanAsync(UndoApp app) => app.Api.CreateAccount("Invented Loan", "loan", -500000,
        loan: new { rateBasisPoints = 500, repaymentCents = 80000, frequency = "monthly", nextDue = "2026-12-21" });

    private static Guid? Pays(JsonElement payee) => payee.GetProperty("paymentAccountId") is { ValueKind: JsonValueKind.String } v ? v.GetGuid() : null;

    private static async Task<JsonElement> ListedAsync(UndoApp app, Guid id) => Assert.Single((await app.Api.Get("/api/payees/all")).EnumerateArray(), p => p.Id() == id);

    private static Task<JsonElement> MakePayment(UndoApp app, Guid row, Guid account, bool dropCategory = false) =>
        app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", dropCategory ? new { transferAccountId = account, categoryId = (Guid?)null } : (object)new { transferAccountId = account }));

    private static void AssertNothingLearned(JsonElement answer) => Assert.Equal(JsonValueKind.Null, answer.GetProperty("paymentLearned").ValueKind);

    // ---------------------------------------------------------------- the setting

    [Fact]
    public async Task The_setting_takes_an_open_card_or_loan_or_nothing_and_confirms_the_payee()
    {
        using var app = new UndoApp();
        var (card, loan) = (await CardAsync(app), await LoanAsync(app));
        var payee = (await PayeeRuleAutomaticTests.SeedAsync(app)).Provisional;
        async Task<Guid?> Set(Guid? id) => Pays(await app.Api.Ok(app.Api.Patch($"/api/payees/{payee}", new { paymentAccountId = id })));

        Assert.Equal(card, await Set(card));
        Assert.Equal((card, false), await StoredAsync(app, payee));
        Assert.Equal(card, Pays(await ListedAsync(app, payee)));
        Assert.Equal(loan, await Set(loan));
        Assert.Null(await Set(null));
    }

    [Fact]
    public async Task Any_other_account_is_refused()
    {
        using var app = new UndoApp();
        var cash = await app.Api.CreateAccount("Everyday");
        var tracking = await app.Api.CreateAccount("House", group: "tracking", openingCents: 100, trackingKind: "property");
        var closed = await app.Api.CreateAccount("Closed Card", "credit");
        await app.Api.Ok(app.Api.Post($"/api/accounts/{closed}/close", null));
        var elsewhere = await app.Api.ForBudget(await BudgetKit.CreateBudgetAsync(app.Api.Client, BudgetKit.Name("Other"))).CreateAccount("Other Card", "credit", -1);
        var payee = await PayeeAsync(app, "Invented Payee");

        foreach (var id in new[] { cash, tracking, closed, elsewhere, Guid.NewGuid() })
            Assert.Equal("Choose an open card or loan.", await TestApi.Problem(await app.Api.Patch($"/api/payees/{payee}", new { paymentAccountId = id }), HttpStatusCode.BadRequest));

        Assert.Null((await StoredAsync(app, payee)).Pays);
    }

    [Fact]
    public async Task A_payee_set_to_be_a_payment_is_never_unused()
    {
        using var app = new UndoApp();
        var pays = await PayeeAsync(app, "Invented Payment", await CardAsync(app));
        var unused = await PayeeAsync(app, "Invented Unused");

        Assert.False((await ListedAsync(app, pays)).GetProperty("unused").GetBoolean());
        Assert.Equal("Invented Payment is used for payments, so it cannot be deleted. Merge it into another payee instead.",
            await TestApi.Problem(await app.Api.Delete($"/api/payees/{pays}"), HttpStatusCode.Conflict));
        var answer = await app.Api.Ok(app.Api.Post("/api/payees/delete-unused", new { expectedCount = 1 }));
        Assert.Equal(1, answer.GetProperty("deletedCount").GetInt32());
        Assert.DoesNotContain((await app.Api.Get("/api/payees/all")).EnumerateArray(), p => p.Id() == unused);
        Assert.Equal(pays, (await ListedAsync(app, pays)).Id());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_merge_keeps_the_targets_setting_or_takes_the_sources_when_it_has_none(bool targetHasOne)
    {
        using var app = new UndoApp();
        var (card, loan) = (await CardAsync(app), await LoanAsync(app));
        var source = await PayeeAsync(app, "Invented Source", card);
        var target = await PayeeAsync(app, "Invented Target", targetHasOne ? loan : null);

        var merged = await app.Api.Ok(app.Api.Post($"/api/payees/{source}/merge", new { intoId = target }));

        Assert.Equal(targetHasOne ? loan : card, Pays(merged));
    }

    // ---------------------------------------------------------------- learning it

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Making_a_waiting_bank_row_a_payment_teaches_its_provisional_payee_and_undo_takes_it_back(bool loan, bool approves)
    {
        using var app = new UndoApp();
        var account = loan ? await LoanAsync(app) : await CardAsync(app);
        var seeded = await PayeeRuleAutomaticTests.SeedAsync(app, count: 2, name: Raw);

        var answer = approves
            ? await app.Api.Ok(app.Api.Patch($"/api/transactions/{seeded.Rows[0]}", new { transferAccountId = account, approveIfReady = true }))
            : await MakePayment(app, seeded.Rows[0], account);

        var learned = answer.GetProperty("paymentLearned");
        Assert.Equal((Raw, loan ? "Invented Loan" : "Invented Card"), (learned.Str("payeeName"), learned.Str("accountName")));
        Assert.Equal((account, false), await StoredAsync(app, seeded.Provisional));
        // Rows already here are left alone.
        Assert.Null((await PayeeRuleAutomaticTests.RowAsync(app, seeded.Rows[1])).TransferAccountId);

        var step = UndoApp.StepOf(answer);
        await app.Undo(step);
        Assert.Equal((null, false), await StoredAsync(app, seeded.Provisional));
        Assert.Equal((seeded.Provisional, (Guid?)null), ((await app.RowAsync(seeded.Rows[0]))!.PayeeId!.Value, (await app.RowAsync(seeded.Rows[0]))!.TransferAccountId));
        await app.Redo(step);
        Assert.Equal((account, false), await StoredAsync(app, seeded.Provisional));
    }

    [Fact]
    public async Task A_setting_changed_since_makes_the_step_stale()
    {
        using var app = new UndoApp();
        var card = await CardAsync(app);
        var seeded = await PayeeRuleAutomaticTests.SeedAsync(app, name: Raw);
        var step = UndoApp.StepOf(await MakePayment(app, seeded.Rows[0], card));
        await app.Api.Ok(app.Api.Patch($"/api/payees/{seeded.Provisional}", new { paymentAccountId = (Guid?)null }));

        await UndoApp.Refused(await app.UndoResponse(step), HttpStatusCode.Conflict, UndoService.StaleCode);

        Assert.Equal(card, (await app.RowAsync(seeded.Rows[0]))!.TransferAccountId);
    }

    [Fact]
    public async Task A_step_stored_before_the_setting_existed_is_still_undone()
    {
        using var app = new UndoApp();
        var card = await CardAsync(app);
        var seeded = await PayeeRuleAutomaticTests.SeedAsync(app, name: Raw, provisional: false);
        var step = UndoApp.StepOf(await MakePayment(app, seeded.Rows[0], card));
        await app.WithDbAsync(async db =>
        {
            var stored = await db.Set<UndoStep>().SingleAsync(s => s.Id == step);
            Assert.Contains("\"payeePayments\":[],", stored.Rows);
            stored.Rows = stored.Rows.Replace("\"payeePayments\":[],", "");
            await db.SaveChangesAsync();
        });

        await app.Undo(step);

        Assert.Null((await app.RowAsync(seeded.Rows[0]))!.TransferAccountId);
    }

    [Theory]
    [InlineData("a confirmed payee")]
    [InlineData("money in")]
    [InlineData("an approved row")]
    [InlineData("not from the bank feed")]
    [InlineData("a transfer to a cash account")]
    [InlineData("a row already a payment")]
    public async Task Nothing_else_teaches_anything(string case_)
    {
        using var app = new UndoApp();
        var card = await CardAsync(app);
        var target = case_ == "a transfer to a cash account" ? await app.Api.CreateAccount("Savings") : card;
        var seeded = await PayeeRuleAutomaticTests.SeedAsync(app, name: Raw, provisional: case_ != "a confirmed payee", waiting: case_ != "an approved row",
            fed: case_ != "not from the bank feed");
        var row = seeded.Rows[0];
        if (case_ == "money in")
            await app.WithDbAsync(async db =>
            {
                (await db.Set<Budgeting.Api.Transactions.Transaction>().SingleAsync(t => t.Id == row)).AmountCents = 1234;
                await db.SaveChangesAsync();
            });
        if (case_ == "a row already a payment")
        {
            await MakePayment(app, row, target);
            // Provisional again, so only the row already being a payment stops it learning the second card.
            await app.WithDbAsync(async db =>
            {
                (await db.Set<Payee>().SingleAsync(p => p.Id == seeded.Provisional)).IsProvisional = true;
                await db.SaveChangesAsync();
            });
            target = await CardAsync(app, "Invented Second Card");
        }

        AssertNothingLearned(await MakePayment(app, row, target, dropCategory: case_ == "an approved row"));

        Assert.Equal(case_ == "a row already a payment" ? card : null, (await StoredAsync(app, seeded.Provisional)).Pays);
    }

    [Fact]
    public async Task An_edit_of_anything_else_learns_nothing()
    {
        using var app = new UndoApp();
        var seeded = await PayeeRuleAutomaticTests.SeedAsync(app, name: Raw);

        AssertNothingLearned(await app.Api.Ok(app.Api.Patch($"/api/transactions/{seeded.Rows[0]}", new { payeeName = "Invented Mart" })));
        Assert.Null((await StoredAsync(app, seeded.Provisional)).Pays);
    }
}
