using Budgeting.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Infrastructure;

/// <summary>
/// The one rule of the three order writes (<c>PUT /accounts/order</c>, <c>/category-groups/order</c>, <c>/categories/order</c>,
/// docs/SPEC.md 4.32): the ids sent are exactly the rows the place holds as the write reads them, each numbered 0, 1, 2 in the
/// order sent, only a changed number written, in one serialisable transaction and one save. Anything else, and any clash on
/// the save, is 409 <see cref="ChangedCode"/> with nothing saved.
/// </summary>
public static class ListOrder
{
    public const string ChangedCode = "order_changed";
    public const string ChangedText = "Something changed while this order was saving. Try again.";

    public static ApiProblem Changed() => ApiProblem.Conflict(ChangedText, ChangedCode);

    /// <summary>The ids of a request body: 400 when missing or empty.</summary>
    public static IReadOnlyList<Guid> RequireIds(IReadOnlyList<Guid>? ids) =>
        ids is { Count: > 0 } ? ids : throw ApiProblem.BadInput("ids is required: every row of the list, in its new order.");

    /// <summary>
    /// Numbers <paramref name="rows"/> in the order of <paramref name="ids"/>, setting only a number that changes; 409 unless
    /// the ids are exactly the rows (no repeat, none missing, none extra).
    /// </summary>
    public static void Apply<T>(IReadOnlyList<T> rows, IReadOnlyList<Guid> ids, Func<T, Guid> idOf, Func<T, int> orderOf, Action<T, int> setOrder)
    {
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
        catch (Exception e) when (e is DbUpdateConcurrencyException || Budget.BudgetService.IsSerialisationClash(e))
        {
            throw Changed();
        }
    }
}
