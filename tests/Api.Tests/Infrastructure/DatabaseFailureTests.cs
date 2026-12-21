using System.Net;
using Budgeting.Api.Tests.Budget;
using Budgeting.Api.Transactions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace Budgeting.Api.Tests.Infrastructure;

/// <summary>
/// A failed save is answered 409 "try again" only when another change caused it: a concurrency token, a serialisation failure,
/// a unique or a foreign-key constraint, on either database. Anything else is a bug and takes the 500 path (security review of
/// 21 December 2026). The failure is thrown before the SQL runs: this tests the mapping, not the database.
/// </summary>
public class DatabaseFailureTests
{
    private const string ClashWords = "This change clashed with another change saved at the same time. Nothing was saved; try again.";

    /// <summary>Throws the armed exception from the next save that changes a transaction.</summary>
    private sealed class FailingSave : SaveChangesInterceptor
    {
        public Exception? Armed { get; set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (Armed is { } failure && eventData.Context!.ChangeTracker.Entries<Transaction>().Any(e => e.State == EntityState.Modified))
            {
                Armed = null;
                throw failure;
            }
            return ValueTask.FromResult(result);
        }
    }

    public static TheoryData<string> Clashes => ["concurrency", "sqlite unique", "sqlite primary key", "sqlite foreign key", "sqlite restrict foreign key", "postgres unique", "postgres foreign key", "serialisation", "deadlock"];

    public static TheoryData<string> Bugs => ["plain", "sqlite not null", "postgres bad text"];

    private static Exception Failure(string kind) => kind switch
    {
        "concurrency" => new DbUpdateConcurrencyException("raced"),
        "sqlite unique" => new DbUpdateException("raced", new SqliteException("unique", 19, 2067)),
        "sqlite primary key" => new DbUpdateException("raced", new SqliteException("primary key", 19, 1555)),
        "sqlite foreign key" => new DbUpdateException("raced", new SqliteException("foreign key", 19, 787)),
        // A Restrict foreign key's delete is refused by its action's trigger (seen racing a payee's delete).
        "sqlite restrict foreign key" => new DbUpdateException("raced", new SqliteException("foreign key", 19, 1811)),
        "postgres unique" => new DbUpdateException("raced", new PostgresException("unique", "ERROR", "ERROR", "23505")),
        "postgres foreign key" => new DbUpdateException("raced", new PostgresException("foreign key", "ERROR", "ERROR", "23503")),
        "serialisation" => new DbUpdateException("raced", new PostgresException("serialise", "ERROR", "ERROR", "40001")),
        "deadlock" => new DbUpdateException("raced", new PostgresException("deadlock", "ERROR", "ERROR", "40P01")),
        "sqlite not null" => new DbUpdateException("bug", new SqliteException("not null", 19, 1299)),
        "postgres bad text" => new DbUpdateException("bug", new PostgresException("NUL in text", "ERROR", "ERROR", "22021")),
        _ => new DbUpdateException("bug", new InvalidOperationException("bug")),
    };

    private static async Task<HttpResponseMessage> FailedEditAsync(string kind)
    {
        var failing = new FailingSave();
        using var app = new FixedDateApp("2026-12-10", failing);
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 10_000);
        var row = (await app.Api.CreateTransaction(new { accountId = cash, date = "2026-12-05", amountCents = -100, categoryId = await app.Api.Spending() })).Id();
        failing.Armed = Failure(kind);
        var response = await app.Api.Patch($"/api/transactions/{row}", new { memo = "changed" });
        Assert.Null(failing.Armed);
        return response;
    }

    [Theory]
    [MemberData(nameof(Clashes))]
    public async Task A_save_another_change_refused_is_a_409_try_again(string kind)
    {
        Assert.Equal(ClashWords, await TestApi.Problem(await FailedEditAsync(kind), HttpStatusCode.Conflict));
    }

    [Theory]
    [MemberData(nameof(Bugs))]
    public async Task Any_other_failed_save_is_a_500_not_a_clash(string kind)
    {
        var response = await FailedEditAsync(kind);
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.DoesNotContain("try again", await response.Content.ReadAsStringAsync());
    }
}
