using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Budgeting.Api.Tests.Ingest.ImportKit;

namespace Budgeting.Api.Tests.Accounts;

/// <summary>
/// The account list's balance line (docs/SPEC.md 4.20): Cleared + To approve + Not cleared = Balance. All data is invented.
/// </summary>
public class BalanceLineTests(TestHost host) : IClassFixture<TestHost>
{
    private readonly TestApi _api = new(host.CreateClient());

    private async Task Line(Guid id, long cleared, long toApprove, long notCleared)
    {
        var a = await _api.Account(id);
        Assert.Equal((cleared, toApprove, notCleared), (a.Cents("clearedBalanceCents"), a.Cents("toApproveCents"), a.Cents("notClearedCents")));
        Assert.Equal(a.Cents("balanceCents"), cleared + toApprove + notCleared);
    }

    private Task Waiting(Guid parent) => InScopeAsync(host.Services, async (_, db) =>
    {
        foreach (var t in await db.Set<Transaction>().Where(t => t.Id == parent || t.SplitParentId == parent).ToListAsync()) t.NeedsApproval = true;
        await db.SaveChangesAsync();
    });

    [Fact]
    public async Task Waiting_not_cleared_cleared_and_reconciled_rows_each_count_once_in_their_own_figure()
    {
        var id = await _api.CreateAccount("Line Cash", openingCents: 100000);
        await Line(id, 100000, 0, 0);
        await _api.CreateTransaction(new { accountId = id, date = "2026-11-05", amountCents = -1000, categoryId = await _api.Spending(), cleared = true });
        await _api.Ok(_api.Post($"/api/accounts/{id}/reconcile", new { bankBalanceCents = 99000, addBalancingTransaction = false }));
        await _api.CreateTransaction(new { accountId = id, date = "2026-11-06", amountCents = -200, categoryId = await _api.Spending(), cleared = true });
        await _api.CreateTransaction(new { accountId = id, date = "2026-11-07", amountCents = -30, categoryId = await _api.Spending() });
        await Line(id, 98800, 0, -30);

        await AddAsync(host.Services, Plain(id, "line:waiting", -4000));
        // A split waiting for approval counts once, by its parent.
        var split = (await _api.CreateTransaction(new
        {
            accountId = id, date = "2026-11-08", amountCents = -500,
            splits = new object[] { new { categoryId = await _api.Spending(), amountCents = -300 }, new { categoryId = await _api.Spending(), amountCents = -200 } },
        })).Id();
        await Line(id, 98800, -4000, -530);
        await Waiting(split);

        await Line(id, 98800, -4500, -30);
    }

    [Fact]
    public async Task Money_in_and_out_waiting_add_to_their_net()
    {
        var id = await _api.CreateAccount("Line Net");
        await AddAsync(host.Services, Plain(id, "line:out", -700));
        await AddAsync(host.Services, Plain(id, "line:in", 1500));

        await Line(id, 0, 800, 0);
    }

    [Fact]
    public async Task A_tracking_account_has_none_to_approve()
    {
        var cash = await _api.CreateAccount("Line Source");
        var id = await _api.CreateAccount("Line Shares", group: "tracking", trackingKind: "investment", openingCents: 250000);
        await AddAsync(host.Services, Transfer(cash, "line:invest", id, "line:invest-shares", state: TransactionState.Uncleared, otherNeedsApproval: true));

        await Line(id, 250000, 0, 0);
    }
}
