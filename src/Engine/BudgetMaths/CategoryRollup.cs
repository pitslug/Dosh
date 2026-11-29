namespace Budgeting.Engine.BudgetMaths;

/// <summary>
/// Sums leaf category figures into their parents. Parents are never calculated or stored; they are always
/// the sum of the leaves under them (spec 2.4).
/// </summary>
public static class CategoryRollup
{
    /// <summary>
    /// Returns the leaf rows unchanged plus one row for every ancestor, each the sum of every leaf under it.
    /// Works for any depth, so a map that also sends categories to their group gives group totals too.
    /// </summary>
    /// <param name="leaves">One month's leaf figures, for example from <see cref="BudgetMonth.Categories"/>.</param>
    /// <param name="parentOf">Child id to parent id. Leaves with no entry are top level.</param>
    /// <exception cref="ArgumentException">
    /// A leaf appears twice, a leaf is itself someone's parent, or the parent map has a cycle.
    /// </exception>
    public static IReadOnlyDictionary<Guid, CategoryMonth> Rollup(
        IEnumerable<CategoryMonth> leaves, IReadOnlyDictionary<Guid, Guid> parentOf)
    {
        ArgumentNullException.ThrowIfNull(leaves);
        ArgumentNullException.ThrowIfNull(parentOf);

        var parents = parentOf.Values.ToHashSet();
        var leafRows = new Dictionary<Guid, CategoryMonth>();
        foreach (var leaf in leaves)
        {
            if (parents.Contains(leaf.CategoryId))
                throw new ArgumentException($"Category {leaf.CategoryId} has children, so its figures must come from a rollup.");
            if (!leafRows.TryAdd(leaf.CategoryId, leaf))
                throw new ArgumentException($"Category {leaf.CategoryId} appears more than once.");
        }

        var result = new Dictionary<Guid, CategoryMonth>(leafRows);
        foreach (var leaf in leafRows.Values.OrderBy(l => l.CategoryId))
        {
            var seen = new HashSet<Guid> { leaf.CategoryId };
            var current = leaf.CategoryId;
            while (parentOf.TryGetValue(current, out var parent))
            {
                if (!seen.Add(parent)) throw new ArgumentException($"The parent map has a cycle through {parent}.");
                result[parent] = result.TryGetValue(parent, out var sum) ? sum.Plus(leaf, parent) : leaf with { CategoryId = parent };
                current = parent;
            }
        }
        return result;
    }
}
