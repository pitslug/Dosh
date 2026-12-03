using System.Net;
using Budgeting.Api.Accounts;
using Budgeting.Api.Tests.Undo;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Accounts;

/// <summary>
/// A state change already in that state does nothing (AGENTS.md), even when the other request lands while this one is
/// running: a close that loses to another close of the same account, or a reopen that loses to another reopen, answers as
/// the no-op it would have been, though <see cref="Account.IsClosed"/> is a concurrency token. A close or reopen racing a
/// change to the other state still answers 409. Interleaved by hand. Each test has its own database. Invented names.
/// </summary>
public sealed class AccountCloseRaceTests : IDisposable
{
    private readonly UndoApp _app = new();
    private TestApi Api => _app.Api;

    public void Dispose() => _app.Dispose();

    private async Task<bool> ClosedAsync(Guid account) => (await Api.Account(account)).GetProperty("isClosed").GetBoolean();

    [Fact]
    public async Task A_close_that_another_close_beat_answers_as_the_no_op_it_would_have_been()
    {
        var account = await Api.CreateAccount("Spare Cash");
        HttpStatusCode? other = null;
        // The close reads the account before its transaction; the other close lands as that transaction starts.
        _app.BeforeTransaction.Race = async () => other = (await Api.Post($"/api/accounts/{account}/close", null)).StatusCode;

        var response = await Api.Post($"/api/accounts/{account}/close", null);

        Assert.True(_app.BeforeTransaction.Ran);
        Assert.Equal(HttpStatusCode.OK, other);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(await ClosedAsync(account));
    }

    [Fact]
    public async Task A_reopen_that_another_reopen_beat_answers_as_the_no_op_it_would_have_been()
    {
        var account = await Api.CreateAccount("Spare Cash");
        await Api.Ok(Api.Post($"/api/accounts/{account}/close", null));
        HttpStatusCode? other = null;
        _app.Race.When = db => db.ChangeTracker.Entries<Account>().Any(e => e.Entity.Id == account && e.State == EntityState.Modified);
        _app.Race.Race = async () => other = (await Api.Post($"/api/accounts/{account}/reopen", null)).StatusCode;

        var response = await Api.Post($"/api/accounts/{account}/reopen", null);

        Assert.True(_app.Race.Ran);
        Assert.Equal(HttpStatusCode.OK, other);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(await ClosedAsync(account));
    }

    [Fact]
    public async Task An_account_edit_that_a_close_lands_before_answers_409_and_the_close_stands()
    {
        var account = await Api.CreateAccount("Spare Cash");
        HttpStatusCode? closed = null;
        // A rename reads the account open; a close lands before the rename saves: the rename is refused.
        _app.Race.When = db => db.ChangeTracker.Entries<Account>().Any(e => e.Entity.Id == account && e.State == EntityState.Modified && e.Entity.Name == "Renamed Cash");
        _app.Race.Race = async () => closed = (await Api.Post($"/api/accounts/{account}/close", null)).StatusCode;

        var rename = await Api.Patch($"/api/accounts/{account}", new { name = "Renamed Cash" });

        Assert.True(_app.Race.Ran);
        Assert.Equal(HttpStatusCode.OK, closed);
        Assert.Equal("This change clashed with another change saved at the same time. Nothing was saved; try again.", await TestApi.Problem(rename, HttpStatusCode.Conflict));
        Assert.True(await ClosedAsync(account));
    }
}
