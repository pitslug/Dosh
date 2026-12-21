using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Assistant;

/// <summary>
/// Checked (docs/SPEC.md 4.42): a person has looked at what the assistant did, so its marks go. The only remover of an
/// <see cref="AssistantMark"/> (deleting the row, and the whole budget, take it by cascade). It names marks by their
/// <see cref="AssistantMark.Id"/>, not rows, so a mark the assistant has written since the page read it is left; a mark already
/// gone is no error. An ordinary budget write: someone with view only is refused by <c>BudgetAccessFilter</c>. It changes no
/// transaction and records no undo step.
/// </summary>
internal static class AssistantChecked
{
    public const int MaxMarks = TransactionQueries.MaxPageSize;

    /// <summary>The first save and at most this many more after a clash.</summary>
    private const int MaxRetries = 5;

    /// <summary>Every try clashed: nothing was removed (docs/SPEC.md 4.42).</summary>
    public const string BusyCode = "assistant_checked_busy";
    public const string BusyWords = "Something changed while these were being checked. Try again.";

    public static void Map(RouteGroupBuilder budget) =>
        budget.MapGroup("").AddEndpointFilter<ApiErrorFilter>()
            .MapPost("/transactions/assistant-checked", (AssistantCheckedInput body, AppDbContext db, CancellationToken ct) => CheckAsync(body, db, ct));

    private static async Task<AssistantCheckedView> CheckAsync(AssistantCheckedInput body, AppDbContext db, CancellationToken ct)
    {
        var ids = body.MarkIds ?? throw ApiProblem.BadInput("markIds is required: 1 to 5,000 mark ids.");
        if (ids.Count is 0 or > MaxMarks) throw ApiProblem.BadInput("markIds must name 1 to 5,000 marks.");
        var named = ids.Distinct().ToList();

        for (var attempt = 0; ; attempt++)
        {
            // Read afresh each time: the token is what keeps a mark written since, because the row's key alone would delete it.
            var marks = await db.Set<AssistantMark>().Where(m => named.Contains(m.Id)).ToListAsync(ct);
            if (marks.Count == 0) return new AssistantCheckedView(0);
            db.RemoveRange(marks);
            try
            {
                await db.SaveChangesAsync(ct);
                return new AssistantCheckedView(marks.Count);
            }
            catch (DbUpdateConcurrencyException)
            {
                // A clash names only the one command that failed: read again which of the named marks are left, and try with those.
                db.ChangeTracker.Clear();
                if (attempt >= MaxRetries) throw ApiProblem.Conflict(BusyWords, BusyCode);
            }
        }
    }
}
