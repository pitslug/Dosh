using Budgeting.Api.BankFeed;
using Budgeting.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Budgeting.Api.Tests.BankFeed;

/// <summary>
/// Two pulls of one connection never both write (docs/SPEC.md 4.18 "Pulling"), interleaved by hand: the second pull runs
/// inside the first one's token save. All values are synthetic.
/// </summary>
public class BankFeedPullRaceTests
{
    private const string Bank = "acct-race-1";

    private static bool SavesAConnection(DbContext db) =>
        db.ChangeTracker.Entries<BankConnection>().Any(e => e.State == EntityState.Modified);

    [Fact]
    public async Task A_second_pull_of_a_connection_finds_the_lock_and_sends_nothing()
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        await PullKit.LinkAsync(app, connection, account, Bank);
        app.Openfeed.TransactionPages.Add([StubOpenfeed.Transaction("tx-1")]);
        PullSummary? inner = null;
        var (before, after) = (0, 0);
        app.BeforeSave.Arm(SavesAConnection, async () =>
        {
            before = app.Openfeed.Requests.Count;
            inner = await PullKit.PullAsync(app, connection);
            after = app.Openfeed.Requests.Count;
        });

        var outer = await PullKit.PullAsync(app, connection);

        Assert.True(app.BeforeSave.Ran);
        Assert.True(inner!.Busy);
        Assert.Equal(before, after);
        Assert.False(outer.Busy);
        Assert.Equal(1, PullKit.Refreshes(app));
        Assert.Single(await PullKit.RowsAsync(app, account));
    }

    [Fact]
    public async Task A_pull_whose_token_save_clashes_on_the_revision_ends_without_writing()
    {
        await using var app = BankFeedApp.Start();
        var account = await PullKit.AccountAsync(app);
        var connection = await PullKit.SeedConnectionAsync(app);
        await PullKit.LinkAsync(app, connection, account, Bank);
        app.Openfeed.TransactionPages.Add([StubOpenfeed.Transaction("tx-1")]);
        PullSummary? inner = null;
        // Another process: its own lock, so only the revision can stop one of them.
        app.BeforeSave.Arm(SavesAConnection, async () =>
        {
            await using var scope = app.Factory.Services.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<CurrentBudget>().Set(TestHost.DefaultBudgetId);
            var puller = ActivatorUtilities.CreateInstance<BankFeedPuller>(scope.ServiceProvider, new BankFeedLocks());
            inner = await puller.PullConnectionAsync(connection, CancellationToken.None);
        });

        var outer = await PullKit.PullAsync(app, connection);

        Assert.True(app.BeforeSave.Ran);
        Assert.Single(inner!.Links);
        Assert.Empty(outer.Links);
        Assert.Single(await PullKit.RowsAsync(app, account));
        // Only the inner pull's data calls were made: the outer one stopped at its token save.
        Assert.Single(PullKit.DataCalls(app), r => r.Uri.AbsolutePath == PullKit.DataPath(Bank, "transactions"));
        Assert.Contains("Bank feed save lost", app.Logs.All);
    }
}
