using System.Data;
using System.Data.Common;
using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Budgeting.Api.Tests.Infrastructure;

/// <summary>
/// The one serialisable transaction the check-then-save writers share: the work and the commit in one transaction asked for at
/// <see cref="IsolationLevel.Serializable"/>; a lock wait that ran out is 409 <c>database_busy</c>; a clash the caller names
/// (a serialisation failure unless it names another) is its answer, by default the 409 "try again"; nothing else is caught.
/// </summary>
public class SerialisableTests
{
    private sealed class TransactionLevels : DbTransactionInterceptor
    {
        public List<IsolationLevel> Seen { get; } = [];

        public override ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(DbConnection connection,
            TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
        {
            lock (Seen) Seen.Add(eventData.IsolationLevel);
            return ValueTask.FromResult(result);
        }
    }

    private static async Task<T> InScopeAsync<T>(TestHost host, Func<AppDbContext, Task<T>> act)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await act(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    private static Task<bool> StoredAsync(TestHost host, string key) =>
        InScopeAsync(host, db => db.Set<Setting>().AnyAsync(s => s.Key == key));

    private static PostgresException SerialisationFailure() => new("could not serialize", "ERROR", "ERROR", "40001");

    [Fact]
    public async Task The_work_and_its_commit_run_in_one_serialisable_transaction()
    {
        var levels = new TransactionLevels();
        using var host = new TestHost();
        host.Interceptors.Add(levels);
        _ = host.Services; // start-up's own transactions are not the helper's
        lock (levels.Seen) levels.Seen.Clear();
        var key = "serialisable-" + Guid.NewGuid();
        var answer = await InScopeAsync(host, db => Serialisable.RunAsync(db, async () =>
        {
            Assert.NotNull(db.Database.CurrentTransaction);
            db.Add(new Setting { Key = key, Value = "1" });
            await db.SaveChangesAsync();
            return 7;
        }));
        Assert.Equal(7, answer);
        Assert.Equal(new[] { IsolationLevel.Serializable }, levels.Seen);
        Assert.True(await StoredAsync(host, key));
    }

    [Fact]
    public async Task A_serialisation_failure_is_the_409_try_again_and_nothing_is_kept()
    {
        using var host = new TestHost();
        var key = "serialisable-" + Guid.NewGuid();
        var refused = await Assert.ThrowsAsync<ApiProblem>(() => InScopeAsync(host, db => Serialisable.RunAsync<int>(db, async () =>
        {
            db.Add(new Setting { Key = key, Value = "1" });
            await db.SaveChangesAsync();
            throw new DbUpdateException("save failed", SerialisationFailure());
        })));
        Assert.Equal((409, null, "This change clashed with another change made at the same time. Nothing was saved; try again."),
            (refused.Status, refused.Code, refused.Message));
        Assert.False(await StoredAsync(host, key));
    }

    [Fact]
    public async Task A_lock_wait_that_ran_out_is_database_busy_even_where_the_caller_names_its_own_clash()
    {
        using var host = new TestHost();
        var refused = await Assert.ThrowsAsync<ApiProblem>(() => InScopeAsync(host, db => Serialisable.RunAsync<int>(db,
            () => throw new SqliteException("database is locked", 5), isClash: _ => true, answer: _ => ApiProblem.Conflict("own", "own"))));
        Assert.Equal((409, ApiProblem.DatabaseBusyCode, ApiProblem.DatabaseBusyDetail), (refused.Status, refused.Code, refused.Message));
    }

    [Fact]
    public async Task A_caller_may_name_its_own_clashes_and_answer()
    {
        using var host = new TestHost();
        var unique = new DbUpdateException("save failed", new PostgresException("duplicate", "ERROR", "ERROR", "23505", constraintName: "IX_Needs_CategoryId"));
        var refused = await Assert.ThrowsAsync<ApiProblem>(() => InScopeAsync(host, db => Serialisable.RunAsync<int>(db, () => throw unique,
            isClash: e => UniqueClash.On(e, UniqueIndex.Named("IX_Needs_CategoryId", "Needs.CategoryId")), answer: _ => ApiProblem.Conflict("own words", "own_code"))));
        Assert.Equal((409, "own_code", "own words"), (refused.Status, refused.Code, refused.Message));

        // Naming its own clashes replaces the default: a serialisation failure is then not caught.
        var failure = new DbUpdateException("save failed", SerialisationFailure());
        Assert.Same(failure, await Assert.ThrowsAsync<DbUpdateException>(() => InScopeAsync(host, db => Serialisable.RunAsync<int>(db, () => throw failure,
            isClash: e => UniqueClash.On(e, UniqueIndex.Named("IX_Needs_CategoryId", "Needs.CategoryId"))))));
    }

    [Fact]
    public async Task A_caller_that_asks_for_it_is_run_once_more_from_a_cleared_tracker()
    {
        using var host = new TestHost();
        var key = "serialisable-" + Guid.NewGuid();
        var tracked = new List<int>();
        var answer = await InScopeAsync(host, db => Serialisable.RunAsync(db, async () =>
        {
            tracked.Add(db.ChangeTracker.Entries().Count());
            db.Add(new Setting { Key = key, Value = $"{tracked.Count}" });
            if (tracked.Count == 1) throw new DbUpdateException("save failed", SerialisationFailure());
            await db.SaveChangesAsync();
            return tracked.Count;
        }, retryOnce: true));

        Assert.Equal(2, answer);
        Assert.Equal([0, 0], tracked);
        Assert.Equal("2", await InScopeAsync(host, db => db.Set<Setting>().Where(s => s.Key == key).Select(s => s.Value).SingleAsync()));
    }

    [Fact]
    public async Task A_second_clash_is_answered_and_a_lock_wait_is_never_run_again()
    {
        using var host = new TestHost();
        var runs = 0;
        var refused = await Assert.ThrowsAsync<ApiProblem>(() => InScopeAsync(host, db => Serialisable.RunAsync<int>(db,
            () => { runs++; throw new DbUpdateException("save failed", SerialisationFailure()); }, answer: _ => ApiProblem.Conflict("own", "own"), retryOnce: true)));
        Assert.Equal((2, "own"), (runs, refused.Code));

        runs = 0;
        refused = await Assert.ThrowsAsync<ApiProblem>(() => InScopeAsync(host, db => Serialisable.RunAsync<int>(db,
            () => { runs++; throw new SqliteException("database is locked", 5); }, retryOnce: true)));
        Assert.Equal((1, ApiProblem.DatabaseBusyCode), (runs, refused.Code));
    }

    [Fact]
    public async Task The_transaction_is_over_before_a_clash_is_answered()
    {
        using var host = new TestHost();
        bool? open = null;
        await Assert.ThrowsAsync<ApiProblem>(() => InScopeAsync(host, db => Serialisable.RunAsync<int>(db,
            () => throw new DbUpdateException("save failed", SerialisationFailure()),
            answer: _ => { open = db.Database.CurrentTransaction is not null; return ApiProblem.Conflict("own", "own"); })));
        Assert.False(open);
    }

    [Fact]
    public async Task Anything_else_goes_through_untouched()
    {
        using var host = new TestHost();
        var bug = new InvalidOperationException("a bug");
        Assert.Same(bug, await Assert.ThrowsAsync<InvalidOperationException>(() => InScopeAsync(host, db => Serialisable.RunAsync<int>(db, () => throw bug))));
        var problem = ApiProblem.BadInput("refused before the save");
        Assert.Same(problem, await Assert.ThrowsAsync<ApiProblem>(() => InScopeAsync(host, db => Serialisable.RunAsync<int>(db, () => throw problem))));
    }
}
