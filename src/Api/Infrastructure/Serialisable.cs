using System.Data;
using Budgeting.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Infrastructure;

/// <summary>
/// The serialisable transaction the check-then-save writers share (allocations, categories, needs, orders, valuations, loan
/// scenarios, a bank link): the work, from its reads to its save, and the commit in one transaction, so two requests at once
/// cannot both pass a check only one of them should.
/// </summary>
public static class Serialisable
{
    public const string ClashText = "This change clashed with another change made at the same time. Nothing was saved; try again.";

    /// <summary>
    /// Runs <paramref name="work"/> and commits in one serialisable transaction. A lock wait that ran out is
    /// <see cref="ApiProblem.DatabaseBusy"/>, never retried and never worded as another person's change (docs/SPEC.md 4.33). A
    /// clash <paramref name="isClash"/> recognises (by default a serialisation failure, <see cref="Budget.BudgetService.IsSerialisationClash"/>)
    /// throws what <paramref name="answer"/> gives (by default 409 <see cref="ClashText"/>); nothing was saved. With
    /// <paramref name="retryOnce"/> the first clash runs the work again instead, from a cleared change tracker, so the work must
    /// read everything it saves itself. Anything else goes through untouched. The transaction is over before any of these answers.
    /// </summary>
    public static async Task<T> RunAsync<T>(AppDbContext db, Func<Task<T>> work, Func<Exception, bool>? isClash = null,
        Func<Exception, ApiProblem>? answer = null, bool retryOnce = false, CancellationToken ct = default)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
                var result = await work();
                await transaction.CommitAsync(ct);
                return result;
            }
            catch (Exception busy) when (Budget.BudgetService.IsDatabaseBusy(busy))
            {
                throw ApiProblem.DatabaseBusy();
            }
            catch (Exception e) when (isClash is null ? Budget.BudgetService.IsSerialisationClash(e) : isClash(e))
            {
                if (!retryOnce || attempt == 2) throw answer?.Invoke(e) ?? ApiProblem.Conflict(ClashText);
                db.ChangeTracker.Clear();
            }
        }
    }

    /// <inheritdoc cref="RunAsync{T}"/>
    public static Task RunAsync(AppDbContext db, Func<Task> work, Func<Exception, bool>? isClash = null, Func<Exception, ApiProblem>? answer = null,
        CancellationToken ct = default) => RunAsync(db, async () => { await work(); return true; }, isClash, answer, ct: ct);
}
