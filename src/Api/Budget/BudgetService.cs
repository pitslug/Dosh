using System.Data;
using System.Data.Common;
using Budgeting.Api.Accounts;
using Budgeting.Api.Categories;
using Budgeting.Api.Data;
using Budgeting.Api.Undo;
using Budgeting.Engine;
using Budgeting.Engine.Needs;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Budget;

/// <summary>The budget endpoints of SPEC 4.6: read a month, allocate, fund underfunded, runway.</summary>
public sealed class BudgetService(AppDbContext db, BudgetSnapshotLoader loader, CurrentBudget current, UndoJournal journal)
{
    public async Task<BudgetMonthView> MonthAsync(YearMonth month, Scale scale, BudgetMode mode) =>
        BudgetMonthShaper.Shape(BudgetComputation.Run(await loader.LoadAsync(), month), scale, mode) with { BudgetId = current.Required };

    public async Task<RunwayView> RunwayAsync(YearMonth month, Scale scale) =>
        RunwayShaper.Shape(BudgetComputation.Run(await loader.LoadAsync(), month), scale);

    /// <summary>
    /// Sets what is allocated to a leaf category in the month (replacing, not adding). Payment categories may be
    /// allocated to. A zero allocation removes the row, so an empty month never counts as a month with data. Records its
    /// undo step (docs/SPEC.md 4.14) with the save, and prunes old steps once the transaction has committed.
    /// </summary>
    public async Task SetAllocationAsync(YearMonth month, Guid categoryId, AllocationInput input)
    {
        await SerialisableAsync(async () =>
        {
            await SetAllocationInTransactionAsync(month, categoryId, input);
            return true;
        });
        await journal.PruneAsync();
    }

    /// <summary>Fund underfunded, read and saved in one serialisable database transaction, with its undo step; prunes after.</summary>
    public async Task<(long Total, List<FundedCategory> Funded, List<FundedCategory> LeftShort)> FundUnderfundedAsync(YearMonth month, FundUnderfundedInput? input)
    {
        var result = await SerialisableAsync(() => FundUnderfundedInTransactionAsync(month, input));
        await journal.PruneAsync();
        return result;
    }

    /// <summary>
    /// Runs undo or redo of an allocation step (docs/SPEC.md 4.14) in the same serialisable transaction that serialises
    /// every allocation write, from reading the present amounts to the one save.
    /// </summary>
    internal Task<T> InAllocationTransactionAsync<T>(Func<Task<T>> work) => SerialisableAsync(work);

    /// <summary>
    /// Runs a check-then-save in one serialisable database transaction, so two requests at once cannot both pass a
    /// check that only one of them should (two allocations that each fit alone but not together). A clash the
    /// database detects is a 409 asking to try again; nothing was saved.
    /// </summary>
    private async Task<T> SerialisableAsync<T>(Func<Task<T>> work)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        try
        {
            var result = await work();
            await transaction.CommitAsync();
            return result;
        }
        catch (Exception e) when (IsSerialisationClash(e))
        {
            throw ApiProblem.Conflict("This change clashed with another change made at the same time. Nothing was saved; try again.");
        }
    }

    /// <summary>
    /// True when the database refused the transaction because it could not be serialised (SQLSTATE 40001). The failure
    /// may come from the commit, bare, or from a save, where it arrives wrapped by EF Core and by the provider (seen on
    /// Postgres), so the whole chain of inner exceptions is searched.
    /// </summary>
    internal static bool IsSerialisationClash(Exception? e)
    {
        for (; e is not null; e = e.InnerException)
            if (e is DbException { SqlState: "40001" }) return true;
        return false;
    }

    private async Task SetAllocationInTransactionAsync(YearMonth month, Guid categoryId, AllocationInput input)
    {
        var amount = input.AllocatedCents ?? throw ApiProblem.BadInput("allocatedCents is required.");
        var category = await db.Set<Category>().FindAsync(categoryId) ?? throw ApiProblem.NotFound($"There is no category with id {categoryId}.");
        if (await CategoryRules.HasItemsAsync(db, categoryId))
            throw ApiProblem.Conflict($"{category.Name} holds line items. Allocate to its line items instead.");

        var row = await db.Set<Allocation>().FirstOrDefaultAsync(a => a.Month == month.Key && a.CategoryId == categoryId);
        if (amount > (row?.AmountCents ?? 0) && await MoneyInHandRefusalAsync([(month, categoryId, amount)]) is string refusal)
            throw ApiProblem.Conflict(refusal);
        Put(row, month, categoryId, amount);
        await journal.RecordAsync(UndoKind.Allocation);
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// SPEC 4.6, only allocate money you have: with these allocations set, the words refusing them if Unallocated would be
    /// below zero in any of their months or in today's month, or null. Only a change that raises what is allocated is
    /// checked; a decrease is always allowed. Undo checks a whole step at once with the same rule and words.
    /// </summary>
    internal async Task<string?> MoneyInHandRefusalAsync(IReadOnlyList<(YearMonth Month, Guid CategoryId, long AmountCents)> allocations)
    {
        var snapshot = await loader.LoadAsync();
        var changed = snapshot;
        foreach (var (month, categoryId, amount) in allocations) changed = changed.WithAllocation(month, categoryId, amount);
        foreach (var month in allocations.Select(a => a.Month).Distinct().Order())
        {
            var after = BudgetComputation.Unallocated(changed, month);
            if (!after.InMonth.IsNegative && !after.InCurrentMonth.IsNegative) continue;

            var before = BudgetComputation.Unallocated(snapshot, month);
            var (binding, held) = after.InMonth.IsNegative ? (month, before.InMonth) : (snapshot.CurrentMonth, before.InCurrentMonth);
            var inHand = held.IsPositive ? $"Only {CentsText.Format(held.Cents)} is unallocated in {binding}" : $"Nothing is unallocated in {binding}";
            return $"{inHand}, so this allocation would spend money you do not have. Allocate less, or add income first.";
        }
        return null;
    }

    /// <summary>
    /// Tops up each underfunded leaf category, critical first, then important, then flexible, and within a priority
    /// in display order, until Unallocated reaches zero; the last one may be partly funded and Unallocated never goes
    /// below zero. Hidden categories are skipped. With <c>categoryIds</c>, only those leaves (or the line items of
    /// those categories) are funded. Every candidate not funded in full is reported as left short.
    /// </summary>
    private async Task<(long Total, List<FundedCategory> Funded, List<FundedCategory> LeftShort)> FundUnderfundedInTransactionAsync(YearMonth month, FundUnderfundedInput? input)
    {
        var snapshot = await loader.LoadAsync();
        var computation = BudgetComputation.Run(snapshot, month);
        var view = BudgetMonthShaper.Shape(computation, Scale.Month, BudgetMode.Now);
        var underfunded = view.Groups.SelectMany(g => g.Categories).SelectMany(c => c.Items.Count == 0 ? [c] : c.Items)
            .ToDictionary(c => c.Id, c => c.Figures.UnderfundedCents);

        var filter = input?.CategoryIds?.ToHashSet();
        // Allocating in the month also comes off today's Unallocated, which already counts the viewed month's own
        // cash overspending (a month's overspending reduces Unallocated from the next month). So the money in hand
        // is the smaller of the two, never below zero, as for a single allocation.
        var remaining = Math.Max(0, Math.Min(computation.MonthResult.Unallocated.Cents, computation.CurrentResult.Unallocated.Cents));
        var funded = new List<FundedCategory>();
        var leftShort = new List<FundedCategory>();
        // OrderBy is stable, so display order holds within each priority.
        foreach (var (leaf, hidden) in BudgetOrder.Leaves(snapshot).OrderBy(l => l.Leaf.Priority))
        {
            if (hidden) continue;
            if (filter is not null && !filter.Contains(leaf.Id) && !(leaf.ParentId is Guid p && filter.Contains(p))) continue;
            var need = underfunded.GetValueOrDefault(leaf.Id);
            if (need <= 0) continue;
            var amount = Math.Max(0, Math.Min(need, remaining));
            remaining -= amount;
            if (amount > 0) funded.Add(new FundedCategory(leaf.Id, amount));
            if (amount < need) leftShort.Add(new FundedCategory(leaf.Id, need - amount));
        }

        if (funded.Count > 0)
        {
            var ids = funded.Select(f => f.CategoryId).ToList();
            var rows = await db.Set<Allocation>().Where(a => a.Month == month.Key && ids.Contains(a.CategoryId)).ToDictionaryAsync(a => a.CategoryId);
            foreach (var f in funded)
            {
                var row = rows.GetValueOrDefault(f.CategoryId);
                Put(row, month, f.CategoryId, (row?.AmountCents ?? 0) + f.AmountCents);
            }
            await journal.RecordAsync(UndoKind.Allocation);
            await db.SaveChangesAsync();
        }
        return (funded.Sum(f => f.AmountCents), funded, leftShort);
    }

    /// <summary>Sets one allocation; zero removes the row, so an empty month never counts as a month with data.</summary>
    internal void Put(Allocation? row, YearMonth month, Guid categoryId, long amount)
    {
        if (amount == 0)
        {
            if (row is not null) db.Remove(row);
            return;
        }
        if (row is null) db.Add(new Allocation { Month = month.Key, CategoryId = categoryId, AmountCents = amount });
        else row.AmountCents = amount;
    }
}
