using System.Data;
using System.Data.Common;
using System.Text.Json;
using Budgeting.Api.Budget;
using Budgeting.Api.Tests.Budgets;
using Budgeting.Api.Tests.Undo;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Budgeting.Api.Tests.Budget;

/// <summary>
/// The moves list reads its rows and the stored allocation in one snapshot (docs/SPEC.md 4.6, "Changes this month"), so a
/// write landing between the two reads cannot show as a gap the list does not have. The write is landed by hand just before
/// the allocation read, on its own connection, so the race needs Postgres and runs in CI; the isolation the read asks for is
/// shown on any database. All names and figures are invented.
/// </summary>
public class AllocationMovesSnapshotTests
{
    /// <summary>Runs <see cref="Race"/> once, just before the query tagged <see cref="AllocationMoves.StoredTag"/>.</summary>
    private sealed class RaceBeforeStoredRead : DbCommandInterceptor
    {
        public Func<Task>? Race { get; set; }
        public bool Ran { get; private set; }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (!Ran && Race is not null && command.CommandText.Contains(AllocationMoves.StoredTag, StringComparison.Ordinal))
            {
                Ran = true;
                await Race();
            }
            return result;
        }
    }

    private static List<string> Texts(JsonElement moves) => moves.GetProperty("lines").EnumerateArray()
        .Select(l => $"{l.Str("line")} {l.Cents("beforeCents")}>{l.Cents("afterCents")}").ToList();

    [Fact]
    public async Task The_moves_read_asks_for_a_repeatable_read_transaction_on_postgres_and_begins_its_own_deferred_one_on_sqlite()
    {
        var levels = new TransactionLevels();
        using var app = new FixedDateApp("2026-11-20", levels);
        var groceries = await app.Api.NewCategory("Groceries");
        levels.Clear();

        await app.Api.Get($"/api/budget/2026-11/categories/{groceries}/moves");

        // On sqlite EF Core's own begin is BEGIN IMMEDIATE, which takes the write lock (docs/SPEC.md 4.33), so the read
        // begins a deferred transaction on the connection and hands it to EF: none is begun through EF. That it never waits
        // for a writer is SqliteRealFileTests' moves-list test.
        var postgres = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("TEST_POSTGRES"));
        Assert.Equal(postgres ? [IsolationLevel.RepeatableRead] : [], levels.Seen);
    }

    /// <summary>Counts the queries that read the moves list's table.</summary>
    private sealed class MovesListReads : DbCommandInterceptor
    {
        public int Count { get; set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase)
                && command.CommandText.Contains("\"AllocationChanges\"", StringComparison.Ordinal)) Count++;
            return ValueTask.FromResult(result);
        }
    }

    /// <summary>
    /// Recording a write in the moves list reads nothing of the list inside the write's serialisable transaction on Postgres,
    /// where the database gives the sequence, so allocation writes to other categories or budgets cannot clash over it. On
    /// sqlite, which has no sequence for a column that is not the key and runs one writer at a time, the write reads the last
    /// sequence of its category and month once.
    /// </summary>
    [Fact]
    public async Task Recording_a_change_reads_the_moves_list_only_on_sqlite()
    {
        var reads = new MovesListReads();
        using var app = new FixedDateApp("2026-11-20", reads);
        var groceries = await app.Api.NewCategory("Groceries");
        reads.Count = 0;

        await app.Api.Ok(app.Api.Put($"/api/budget/2026-11/categories/{groceries}", new { allocatedCents = 1_000 }));

        var postgres = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("TEST_POSTGRES"));
        Assert.Equal(postgres ? 0 : 1, reads.Count);
    }

    [PostgresFact]
    public async Task A_write_landing_between_the_rows_read_and_the_allocation_read_shows_neither_half_and_no_gap()
    {
        var race = new RaceBeforeStoredRead();
        using var app = new FixedDateApp("2026-11-20", race);
        var groceries = await app.Api.NewCategory("Groceries");
        await app.Api.Ok(app.Api.Put($"/api/budget/2026-11/categories/{groceries}", new { allocatedCents = 10_000 }));
        race.Race = async () => await app.Api.Ok(app.Api.Put($"/api/budget/2026-11/categories/{groceries}", new { allocatedCents = 30_000 }));

        var during = await app.Api.Get($"/api/budget/2026-11/categories/{groceries}/moves");

        Assert.True(race.Ran);
        Assert.Equal(10_000L, during.Cents("allocatedCents"));
        Assert.Equal(["change 0>10000"], Texts(during));
        var after = await app.Api.Get($"/api/budget/2026-11/categories/{groceries}/moves");
        Assert.Equal(30_000L, after.Cents("allocatedCents"));
        Assert.Equal(["change 10000>30000", "change 0>10000"], Texts(after));
    }
}
