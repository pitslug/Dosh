using System.Data;
using Budgeting.Api.Accounts;
using Budgeting.Api.Categories;
using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
using Budgeting.Engine;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Budget;

/// <summary>
/// What a line of the moves list is: a recorded change, a gap the list cannot explain, what it opened on, or (in place of
/// the opening line) a note that older recorded changes exist beyond the most one read shows.
/// </summary>
public enum MoveLineKind { Change, Gap, Opening, Older }

/// <summary>
/// One line of the moves list, newest first. Every line has the figure before, the figure after and the difference, all the
/// server's. A <see cref="MoveLineKind.Change"/> also has its id, when, kind, the other category of a move or of fund
/// underfunded from a category (null id: Unallocated; an id with a null name: a category since deleted).
/// </summary>
public sealed record MoveLineView(MoveLineKind Line, Guid? Id, DateTimeOffset? At, AllocationChangeKind? Kind,
    long BeforeCents, long AfterCents, long DeltaCents, Guid? OtherCategoryId, string? OtherCategoryName);

/// <summary><c>GET /budget/{month}/categories/{id}/moves</c>: the lines, and the allocation as stored now.</summary>
public sealed record MovesView(string Month, Guid CategoryId, long AllocatedCents, IReadOnlyList<MoveLineView> Lines);

/// <summary>
/// Reads the moves list of one category in one month (owner, 3 December 2026). The list proves itself: the importer, ingest
/// and anything from before the upgrade write no rows, so wherever the recorded figures do not join up the read says so, with
/// the server's figures, rather than letting the rows imply a history they do not have.
/// </summary>
public sealed class AllocationMoves(AppDbContext db)
{
    /// <summary>The most rows one read returns, newest first.</summary>
    public const int MaxRows = 200;

    /// <summary>Tags the read of the stored allocation, after the rows were read, so a test can land a write between the two.</summary>
    public const string StoredTag = "moves: read the stored allocation";

    /// <summary>
    /// The newest <see cref="MaxRows"/> rows, newest first, with a gap line wherever two rows do not join (a row's before
    /// figure is not the after figure of the row beneath it), a gap line on top when the newest row does not end at the stored
    /// allocation, and an opening line at the bottom when the oldest shown row does not start from zero; with no rows, only
    /// the opening line, when something is allocated. When more rows exist than are shown (one more is read to find out),
    /// the bottom line is an older line instead, always, from zero to what the newest row not shown ended at: those rows
    /// explain it, so nothing is called unexplained. That row is checked against the oldest shown row, and a gap line
    /// stands between them when the two do not join. The rows and the stored
    /// allocation are read in one snapshot. A category not in this budget is the same 404 as one that does not exist.
    /// </summary>
    public async Task<MovesView> ReadAsync(YearMonth month, Guid categoryId)
    {
        // One snapshot for the rows and the allocation, so a write landing between the two reads cannot show as a gap. A read
        // never takes sqlite's write lock (docs/SPEC.md 4.33): it begins deferred there.
        await using var transaction = await SqliteFile.BeginReadAsync(db.Database, IsolationLevel.RepeatableRead);
        if (!await db.Set<Category>().AnyAsync(c => c.Id == categoryId))
            throw ApiProblem.NotFound($"There is no category with id {categoryId}.");
        // In the order the writes were saved (the sequence), never by the clock's ticks, which are for display.
        var rows = await db.Set<AllocationChange>().AsNoTracking()
            .Where(c => c.CategoryId == categoryId && c.Month == month.Key)
            .OrderByDescending(c => c.Sequence)
            .Take(MaxRows + 1)
            .ToListAsync();
        // The row past the cap is read only to learn that older rows exist, and what it ended at.
        var beyond = rows.Count > MaxRows ? rows[MaxRows] : null;
        if (beyond is not null) rows.RemoveAt(MaxRows);
        var stored = await db.Set<Allocation>().TagWith(StoredTag).Where(a => a.CategoryId == categoryId && a.Month == month.Key)
            .Select(a => (long?)a.AmountCents).SingleOrDefaultAsync() ?? 0;
        var otherIds = rows.Select(r => r.OtherCategoryId).OfType<Guid>().Distinct().ToList();
        var names = await db.Set<Category>().Where(c => otherIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name);
        await transaction.CommitAsync();

        var lines = new List<MoveLineView>();
        long above = stored; // what the line above this row starts from: the stored figure for the newest row
        foreach (var row in rows)
        {
            if (row.AfterCents != above) lines.Add(Unexplained(MoveLineKind.Gap, row.AfterCents, above));
            lines.Add(new MoveLineView(MoveLineKind.Change, row.Id, new DateTimeOffset(row.AtTicks, TimeSpan.Zero), row.Kind,
                row.BeforeCents, row.AfterCents, row.AfterCents - row.BeforeCents, row.OtherCategoryId,
                row.OtherCategoryId is Guid other ? names.GetValueOrDefault(other) : null));
            above = row.BeforeCents;
        }
        if (beyond is not null)
        {
            // The row past the cap is checked against the oldest shown row like any other pair (review of 3 December 2026);
            // the older line then runs to what it ended at.
            if (beyond.AfterCents != above) lines.Add(Unexplained(MoveLineKind.Gap, beyond.AfterCents, above));
            lines.Add(Unexplained(MoveLineKind.Older, 0, beyond.AfterCents));
        }
        else if (above != 0) lines.Add(Unexplained(MoveLineKind.Opening, 0, above));
        return new MovesView(month.ToString(), categoryId, stored, lines);
    }

    private static MoveLineView Unexplained(MoveLineKind line, long before, long after) =>
        new(line, null, null, null, before, after, after - before, null, null);
}
