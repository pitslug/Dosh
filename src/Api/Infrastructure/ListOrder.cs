using Budgeting.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Infrastructure;

/// <summary>
/// The one rule of the three order writes (<c>PUT /accounts/order</c>, <c>/category-groups/order</c>, <c>/categories/order</c>,
/// docs/SPEC.md 4.32): the ids sent are exactly the rows the place holds as the write reads them, each numbered 0, 1, 2 in the
/// order sent, only a changed number written, in one serialisable transaction and one save; and <c>from</c>, the list as the
/// client saw it before the move, is exactly the place's current order (by number, then name with case ignored, then id), so an
/// order worked out from a stale list (another tab, a stale cache) moves nothing. Anything else, and any clash on the save, is
/// 409 <see cref="ChangedCode"/> with nothing saved.
/// </summary>
public static class ListOrder
{
    public const string ChangedCode = "order_changed";
    public const string ChangedText = "Something changed while this order was saving. Try again.";

    public static ApiProblem Changed() => ApiProblem.Conflict(ChangedText, ChangedCode);

    /// <summary>The ids of a request body: 400 when missing or empty.</summary>
    public static IReadOnlyList<Guid> RequireIds(IReadOnlyList<Guid>? ids) =>
        ids is { Count: > 0 } ? ids : throw ApiProblem.BadInput("ids is required: every row of the list, in its new order.");

    /// <summary>The list as the client saw it before the move: 400 when missing.</summary>
    public static IReadOnlyList<Guid> RequireFrom(IReadOnlyList<Guid>? from) =>
        from ?? throw ApiProblem.BadInput("from is required: every row of the list, in the order you saw it.");

    /// <summary>
    /// Numbers <paramref name="rows"/> in the order of <paramref name="ids"/>, setting only a number that changes; 409 unless
    /// the ids are exactly the rows (no repeat, none missing, none extra).
    /// </summary>
    public static void Apply<T>(IReadOnlyList<T> rows, IReadOnlyList<Guid> ids, IReadOnlyList<Guid> from, Func<T, Guid> idOf, Func<T, int> orderOf,
        Func<T, string> nameOf, Action<T, int> setOrder)
    {
        var current = rows.OrderBy(orderOf).ThenBy(nameOf, StringComparer.OrdinalIgnoreCase).ThenBy(idOf).Select(idOf);
        if (!current.SequenceEqual(from)) throw Changed();
        var byId = rows.ToDictionary(idOf);
        if (ids.Count != byId.Count || ids.Distinct().Count() != ids.Count || !ids.All(byId.ContainsKey)) throw Changed();
        for (var i = 0; i < ids.Count; i++)
        {
            var row = byId[ids[i]];
            if (orderOf(row) != i) setOrder(row, i);
        }
    }

    /// <summary>Runs <paramref name="stage"/> and the one save in a serialisable transaction; a clash on the save is <see cref="Changed"/>.</summary>
    public static async Task SaveAsync(AppDbContext db, Func<Task> stage)
    {
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
            await stage();
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
        }
        catch (Exception busy) when (Budgeting.Api.Budget.BudgetService.IsDatabaseBusy(busy))
        {
            // A lock wait that ran out is not another person's change: never retried, never worded as one (docs/SPEC.md 4.33).
            throw ApiProblem.DatabaseBusy();
        }
        catch (Exception e) when (e is DbUpdateConcurrencyException || Budget.BudgetService.IsSerialisationClash(e))
        {
            throw Changed();
        }
    }
}
