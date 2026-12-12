using System.Net;
using Budgeting.Api.Tests.Undo;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Accounts;

/// <summary>
/// An account's kind changes only while it has no transactions (docs/SPEC.md 4.8), and a hand write is judged against the
/// account's kind as it read it (income only on cash). Hand writes are not serialisable, so a write that judged the account
/// holds it at the kind read (<c>Account.Group</c> is a concurrency token): a kind change landing between that judgement and
/// the save makes the write answer 409 with nothing saved, so no row the engine refuses is ever stored. Interleaved by hand at
/// the write's save. Each test has its own database. All names and figures are invented.
/// </summary>
public sealed class KindChangeRaceTests : IDisposable
{
    private readonly UndoApp _app = new();
    private TestApi Api => _app.Api;

    public void Dispose() => _app.Dispose();

    /// <summary>At the first save that adds a transaction on <paramref name="account"/>, makes the account a card.</summary>
    private void MakeItACardAtTheSave(Guid account, Action<HttpStatusCode> changed)
    {
        _app.Race.When = db => db.ChangeTracker.Entries<Transaction>().Any(e => e.Entity.AccountId == account && e.State == EntityState.Added);
        _app.Race.Race = async () => changed((await Api.Patch($"/api/accounts/{account}", new { group = "credit" })).StatusCode);
    }

    private async Task AssertRefusedAndNothingLandedAsync(HttpResponseMessage response, HttpStatusCode? changed, Guid account)
    {
        Assert.True(_app.Race.Ran);
        Assert.Equal(HttpStatusCode.OK, changed);
        await TestApi.Problem(response, HttpStatusCode.Conflict);
        var any = true;
        await _app.WithDbAsync(async db => any = await db.Set<Transaction>().AnyAsync(t => t.AccountId == account));
        Assert.False(any);
        Assert.Equal("credit", (await Api.Account(account)).Str("group"));
        // Nothing the engine refuses was stored, so the budget still reads.
        await Api.Get("/api/budget/2026-11");
    }

    [Fact]
    public async Task Income_entered_on_a_cash_account_that_becomes_a_card_before_the_save_answers_409()
    {
        var account = await Api.CreateAccount("Everyday");
        HttpStatusCode? changed = null;
        MakeItACardAtTheSave(account, s => changed = s);

        var response = await Api.Post("/api/transactions", new { accountId = account, date = "2026-11-10", amountCents = 50_000, isIncome = true });

        await AssertRefusedAndNothingLandedAsync(response, changed, account);
    }

    [Fact]
    public async Task An_ingested_row_given_income_on_a_cash_account_that_becomes_a_card_before_the_save_answers_409()
    {
        var account = await Api.CreateAccount("Everyday");
        // A payee whose rows have been income gives the next one income (docs/SPEC.md 4.12), judged on the account as cash.
        var other = await Api.CreateAccount("Savings");
        await Api.CreateTransaction(new { accountId = other, date = "2026-11-01", amountCents = 90_000, isIncome = true, payeeName = "Employer" });
        HttpStatusCode? changed = null;
        MakeItACardAtTheSave(account, s => changed = s);

        var response = await Api.Post($"/api/ingest/accounts/{account}/transactions",
            new { source = "testbank", transactions = new[] { new { importId = "kind:a", date = "2026-11-12", amountCents = 90_000L, payeeName = "Employer" } } });

        await AssertRefusedAndNothingLandedAsync(response, changed, account);
    }

    [Fact]
    public async Task An_undo_that_puts_income_back_on_a_cash_account_that_becomes_a_card_before_the_save_answers_409()
    {
        var account = await Api.CreateAccount("Everyday");
        var row = (await Api.CreateTransaction(new { accountId = account, date = "2026-11-10", amountCents = 50_000, isIncome = true })).Id();
        // Deleting the only row leaves the account with no transactions, so its kind may change again.
        var delete = UndoApp.StepOf(await Api.Ok(Api.Delete($"/api/transactions/{row}")));
        HttpStatusCode? changed = null;
        MakeItACardAtTheSave(account, s => changed = s);

        var response = await _app.UndoResponse(delete);

        await AssertRefusedAndNothingLandedAsync(response, changed, account);
    }

    [Fact]
    public async Task A_hand_write_holds_the_kind_without_changing_it_and_two_entries_on_one_account_do_not_clash()
    {
        var account = await Api.CreateAccount("Everyday");
        _app.Race.When = db => db.ChangeTracker.Entries<Transaction>().Any(e => e.Entity.AccountId == account && e.State == EntityState.Added);
        _app.Race.Race = async () => await Api.CreateTransaction(new { accountId = account, date = "2026-11-11", amountCents = 1_000, isIncome = true });

        await Api.CreateTransaction(new { accountId = account, date = "2026-11-10", amountCents = 50_000, isIncome = true });

        Assert.True(_app.Race.Ran);
        Assert.Equal(2, (await Api.Transactions(account)).GetArrayLength());
        Assert.Equal("cash", (await Api.Account(account)).Str("group"));
    }

    /// <summary>
    /// The other order: the kind change has read "no transactions" and a hand write commits before the kind change saves. The
    /// token does not stop this one (the hold writes the kind unchanged); Postgres does: the kind change is serialisable and the hold
    /// is a physical update of the account row, so the kind change's update of a row changed since its snapshot fails (40001) and it
    /// answers 409. Needs two connections, so Postgres only (CI).
    /// </summary>
    [Budgets.PostgresFact]
    public async Task A_kind_change_that_read_no_transactions_answers_409_when_a_hand_write_commits_before_its_save()
    {
        var account = await Api.CreateAccount("Everyday");
        HttpStatusCode? entered = null;
        _app.Race.When = db => db.ChangeTracker.Entries<Budgeting.Api.Accounts.Account>()
            .Any(e => e.Entity.Id == account && e.State == EntityState.Modified && e.Entity.Group == Budgeting.Api.Accounts.AccountGroup.Credit);
        _app.Race.Race = async () => entered = (await Api.Post("/api/transactions", new { accountId = account, date = "2026-11-10", amountCents = 50_000, isIncome = true })).StatusCode;

        var response = await Api.Patch($"/api/accounts/{account}", new { group = "credit" });

        Assert.True(_app.Race.Ran);
        Assert.Equal(HttpStatusCode.OK, entered);
        await TestApi.Problem(response, HttpStatusCode.Conflict);
        Assert.Equal("cash", (await Api.Account(account)).Str("group"));
        Assert.Equal(1, (await Api.Transactions(account)).GetArrayLength());
        await Api.Get("/api/budget/2026-11");
    }
}
