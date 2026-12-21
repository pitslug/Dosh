using System.Net;
using Budgeting.Api.Tests.Undo;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Transactions;

/// <summary>
/// A delete holds the account it judged open (security review, 21 December 2026): a close landing between the delete's read and
/// its save fails the delete, so a closed account never ends with a balance. Interleaved by hand. Invented names.
/// </summary>
public sealed class ClosedAccountRaceTests : IDisposable
{
    private readonly UndoApp _app = new();
    private TestApi Api => _app.Api;

    public void Dispose() => _app.Dispose();

    [Fact]
    public async Task A_delete_that_a_close_lands_before_answers_409_and_the_row_stays()
    {
        var jar = await Api.CreateAccount("Race Jar");
        var spend = (await Api.CreateTransaction(new { accountId = jar, date = "2026-11-10", amountCents = -500, categoryId = await Api.Spending() })).Id();
        await Api.CreateTransaction(new { accountId = jar, date = "2026-11-09", amountCents = 500, isIncome = true });
        HttpStatusCode? closed = null;
        _app.Race.When = db => db.ChangeTracker.Entries<Transaction>().Any(e => e.Entity.Id == spend && e.State == EntityState.Deleted);
        _app.Race.Race = async () => closed = (await Api.Post($"/api/accounts/{jar}/close", null)).StatusCode;

        var delete = await Api.Delete($"/api/transactions/{spend}");

        Assert.True(_app.Race.Ran);
        Assert.Equal(HttpStatusCode.OK, closed);
        Assert.Equal(HttpStatusCode.Conflict, delete.StatusCode);
        Assert.NotNull(await _app.RowAsync(spend));
        Assert.Equal(0, (await Api.Account(jar)).Cents("balanceCents"));
    }
}
