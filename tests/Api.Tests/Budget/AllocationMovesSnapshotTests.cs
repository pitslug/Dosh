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
    public async Task The_moves_read_asks_for_a_repeatable_read_transaction()
    {
        var levels = new TransactionLevels();
        using var app = new FixedDateApp("2026-11-20", levels);
        var groceries = await app.Api.NewCategory("Groceries");
        levels.Clear();

        await app.Api.Get($"/api/budget/2026-11/categories/{groceries}/moves");

        Assert.Equal([IsolationLevel.RepeatableRead], levels.Seen);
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
