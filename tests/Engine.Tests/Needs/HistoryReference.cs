using Budgeting.Engine.BudgetMaths;
using Budgeting.Engine.Needs;

namespace Budgeting.Engine.Tests.Needs;

/// <summary>
/// A category's history made by hand from a run, with every array copied and any added allocations worked forward month
/// by month at once (2.4 step 1: a carry is the Available before it, floored at zero, until a carry no longer changes), as
/// <see cref="NeedHistory.WithAllocationAdded"/> did before it read lazily. The reference for equivalence tests.
/// </summary>
internal static class HistoryReference
{
    public static NeedHistory Eager(BudgetResult result, Guid id, YearMonth? firstDataMonth, params (YearMonth Month, Money Add)[] added)
    {
        var rows = result.Months.Select(m => m.Categories.FirstOrDefault(c => c.CategoryId == id) ?? CategoryMonth.Empty(id)).ToList();
        var carries = rows.Select(r => r.Carry).ToArray();
        var allocations = rows.Select(r => r.Allocated).ToArray();
        var availables = rows.Select(r => r.Available).ToArray();
        var first = firstDataMonth;
        foreach (var a in added)
        {
            var k = a.Month - result.Months[0].Month;
            allocations[k] += a.Add;
            availables[k] += a.Add;
            for (var j = k + 1; j < carries.Length; j++)
            {
                var carry = availables[j - 1].ClampToZero();
                var change = carry - carries[j].ClampToZero();
                if (change.IsZero) break;
                carries[j] = carry;
                availables[j] += change;
            }
            first = first is { } known && known <= a.Month ? known : a.Month;
        }
        // The line's dated activity does not depend on allocations, so it is the run's own.
        return new NeedHistory(first, result.Months[0].Month, carries, allocations, availables, NeedHistory.DatedActivityOf(result, id));
    }
}
