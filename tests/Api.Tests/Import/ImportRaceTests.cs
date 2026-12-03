using System.Net;
using System.Text.Json;
using Budgeting.Api.Import;
using Budgeting.Api.Accounts;
using Budgeting.Api.Import.Ynab;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Import;

/// <summary>
/// The plan's reads are held to (SPEC 4.11): an import racing a reconcile or a memo edit of a row it plans to update,
/// interleaved by hand after the snapshot but before the writer loads the row, and after the load but before the save,
/// fails with 409, applies nothing, and leaves the row as the other writer left it.
/// </summary>
public class ImportRaceTests
{
    public enum Point { BeforeLoad, BeforeSave }

    public enum Racer { Reconcile, MemoEdit }

    private static async Task<Transaction> RowAsync(ImportApp app, string sourceId)
    {
        Transaction? row = null;
        await app.WithDbAsync(async db => row = await db.Set<Transaction>().AsNoTracking().SingleAsync(t => t.ImportId == "ynab:" + sourceId));
        return row!;
    }

    [Theory]
    [InlineData(Point.BeforeLoad, Racer.Reconcile)]
    [InlineData(Point.BeforeLoad, Racer.MemoEdit)]
    [InlineData(Point.BeforeSave, Racer.Reconcile)]
    [InlineData(Point.BeforeSave, Racer.MemoEdit)]
    public async Task An_import_racing_another_writer_of_a_row_it_updates_fails_and_applies_nothing(Point point, Racer racer)
    {
        using var app = new ImportApp();
        app.X = ExportBuilder.Household();
        await app.ImportOk();
        Guid cash = Guid.Empty;
        await app.WithDbAsync(async db => cash = (await db.Set<Account>().SingleAsync(a => a.ExternalId == "acct-everyday")).Id);
        var bakery = await RowAsync(app, "tx-bakery");
        var pay = await RowAsync(app, "tx-pay");

        app.X.Set("tx-bakery", nameof(YnabTransaction.Memo), "from the source");
        app.X.Set("tx-pay", nameof(YnabTransaction.Memo), "also from the source");
        app.X.Tx("acct-savings", 1_000, "2026-11-16", payee: "Interest", categoryId: "cat-fun", id: "tx-new-during-race");
        var preview = await app.PreviewOk();
        Assert.Equal(2, preview.Count("transactions", "updated"));

        var cleared = (await app.Api.Account(cash)).Cents("clearedBalanceCents");
        Func<Task> race = racer == Racer.Reconcile
            ? async () => await app.Api.Ok(app.Api.Post($"/api/accounts/{cash}/reconcile", new { bankBalanceCents = cleared }))
            : async () => await app.Api.Ok(app.Api.Patch($"/api/transactions/{bakery.Id}", new { memo = "the other writer" }));
        if (point == Point.BeforeLoad) app.BeforeLoad.Race = race;
        else app.BeforeTransaction.Race = race;

        var response = await app.Apply(preview.Str("planHash")!);

        Assert.True(point == Point.BeforeLoad ? app.BeforeLoad.Ran : app.BeforeTransaction.Ran);
        await TestApi.Problem(response, HttpStatusCode.Conflict);
        var after = await RowAsync(app, "tx-bakery");
        if (racer == Racer.Reconcile) Assert.Equal((TransactionState.Reconciled, "bread"), (after.State, after.Memo));
        else Assert.Equal("the other writer", after.Memo);
        Assert.NotEqual("also from the source", (await RowAsync(app, "tx-pay")).Memo);
        await app.WithDbAsync(async db => Assert.False(await db.Set<Transaction>().AnyAsync(t => t.ImportId == "ynab:tx-new-during-race")));
        Assert.Equal(pay.Memo, (await RowAsync(app, "tx-pay")).Memo);
    }

    /// <summary>
    /// The import rewrites a transfer because the source changed one leg's memo; a person edits the other leg's memo here
    /// after the writer loaded it. The writer leaves that leg's values as they were, so only holding and writing every held
    /// row notices the edit.
    /// </summary>
    [Fact]
    public async Task An_import_racing_an_edit_of_the_transfer_leg_it_does_not_change_fails()
    {
        using var app = new ImportApp();
        app.X = ExportBuilder.Household();
        await app.ImportOk();
        var cashSide = app.X.Transactions.Single(t => t.AccountId == "acct-everyday" && t.TransferAccountId == "acct-savings").Id!;
        var savingsSide = app.X.Transactions.Single(t => t.AccountId == "acct-savings" && t.TransferAccountId == "acct-everyday").Id!;
        var cashLeg = await RowAsync(app, cashSide);

        app.X.Set(savingsSide, nameof(YnabTransaction.Memo), "savings memo from the source");
        var preview = await app.PreviewOk();
        Assert.Equal(1, preview.Count("transactions", "updated"));
        app.BeforeTransaction.Race = async () => await app.Api.Ok(app.Api.Patch($"/api/transactions/{cashLeg.Id}", new { memo = "edited here meanwhile" }));

        await TestApi.Problem(await app.Apply(preview.Str("planHash")!), HttpStatusCode.Conflict);

        Assert.Equal("edited here meanwhile", (await RowAsync(app, cashSide)).Memo);
        Assert.Equal("", (await RowAsync(app, savingsSide)).Memo);
    }

    /// <summary>
    /// A person enters a row under a payee name the apply plans to create, after the plan was read: the payee name's unique
    /// index refuses the import's save. That is a clash like any other, so it answers <c>try-again</c>, and a fresh preview
    /// then applies (review of 3 December 2026).
    /// </summary>
    [Fact]
    public async Task An_import_racing_a_hand_entry_that_creates_the_payee_it_plans_answers_try_again_and_a_fresh_preview_applies()
    {
        using var app = new ImportApp();
        app.X = ExportBuilder.Household();
        await app.ImportOk();
        Guid cash = Guid.Empty;
        await app.WithDbAsync(async db => cash = (await db.Set<Account>().SingleAsync(a => a.ExternalId == "acct-everyday")).Id);
        app.X.Tx("acct-everyday", -700, "2026-11-16", payee: "Racing Kiosk", categoryId: "cat-fun", id: "tx-racing-kiosk");
        var preview = await app.PreviewOk();
        Func<Task> race = async () => await app.Api.CreateTransaction(new
        {
            accountId = cash, date = "2026-11-17", amountCents = -300, payeeName = "racing kiosk", categoryId = await app.Api.Spending(),
        });
        // When the writer's transaction starts: the plan, with the payee as a new name, was read before it.
        app.BeforeTransaction.Race = race;

        var response = await app.Apply(preview.Str("planHash")!);

        Assert.True(app.BeforeTransaction.Ran);
        Assert.Equal(ImportFeature.TryAgain, await TestApi.Problem(response, HttpStatusCode.Conflict));
        Assert.Equal(ImportFeature.TryAgainCode, JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("code").GetString());
        await app.WithDbAsync(async db => Assert.False(await db.Set<Transaction>().AnyAsync(t => t.ImportId == "ynab:tx-racing-kiosk")));

        await app.ImportOk();
        await app.WithDbAsync(async db => Assert.True(await db.Set<Transaction>().AnyAsync(t => t.ImportId == "ynab:tx-racing-kiosk")));
    }

    /// <summary>Replacing a split's lines changes only the lines; holding every line notices it.</summary>
    [Theory]
    [InlineData(Point.BeforeLoad)]
    [InlineData(Point.BeforeSave)]
    public async Task An_import_racing_a_replacement_of_a_splits_lines_fails_and_the_new_lines_stay(Point point)
    {
        using var app = new ImportApp();
        app.X = ExportBuilder.Household();
        await app.ImportOk();
        var splitSource = app.X.Subtransactions.First().TransactionId!;
        var split = await RowAsync(app, splitSource);
        Guid fun = Guid.Empty;
        await app.WithDbAsync(async db => fun = (await db.Set<Budgeting.Api.Categories.Category>().SingleAsync(c => c.ExternalId == "cat-fun")).Id);

        app.X.Set(splitSource, nameof(YnabTransaction.Memo), "memo from the source");
        var preview = await app.PreviewOk();
        Assert.Equal(1, preview.Count("transactions", "updated"));
        Func<Task> race = async () => await app.Api.Ok(app.Api.Patch($"/api/transactions/{split.Id}",
            new { splits = new[] { new { categoryId = fun, amountCents = -9_000L, memo = "one line now" } } }));
        if (point == Point.BeforeLoad) app.BeforeLoad.Race = race;
        else app.BeforeTransaction.Race = race;

        await TestApi.Problem(await app.Apply(preview.Str("planHash")!), HttpStatusCode.Conflict);

        await app.WithDbAsync(async db =>
        {
            var lines = await db.Set<Transaction>().Where(t => t.SplitParentId == split.Id).ToListAsync();
            Assert.Equal("one line now", Assert.Single(lines).Memo);
            Assert.Equal("", (await db.Set<Transaction>().SingleAsync(t => t.Id == split.Id)).Memo);
        });
    }
}
