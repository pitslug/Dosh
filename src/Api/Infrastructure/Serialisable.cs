using System.Data;
using Budgeting.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Infrastructure;

/// <summary>
/// The serialisable transaction the check-then-save writers share (allocations, categories, needs): the work, from its reads to
/// its save, and the commit in one transaction, so two requests at once cannot both pass a check only one of them should.
/// </summary>
public static class Serialisable
{
    public const string ClashText = "This change clashed with another change made at the same time. Nothing was saved; try again.";

    /// <summary>
    /// Runs <paramref name="work"/> and commits in one serialisable transaction. A lock wait that ran out is
    /// <see cref="ApiProblem.DatabaseBusy"/>, never retried and never worded as another person's change (docs/SPEC.md 4.33). A
    /// clash <paramref name="isClash"/> recognises (by default a serialisation failure, <see cref="Budget.BudgetService.IsSerialisationClash"/>)
    /// throws what <paramref name="answer"/> gives (by default 409 <see cref="ClashText"/>); nothing was saved. Anything else
    /// goes through untouched.
    /// </summary>
    public static async Task<T> RunAsync<T>(AppDbContext db, Func<Task<T>> work, Func<Exception, bool>? isClash = null,
        Func<Exception, ApiProblem>? answer = null)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        try
        {
            var result = await work();
            await transaction.CommitAsync();
            return result;
        }
        catch (Exception busy) when (Budget.BudgetService.IsDatabaseBusy(busy))
        {
            throw ApiProblem.DatabaseBusy();
        }
        catch (Exception e) when (isClash is null ? Budget.BudgetService.IsSerialisationClash(e) : isClash(e))
        {
            throw answer?.Invoke(e) ?? ApiProblem.Conflict(ClashText);
        }
    }
}
