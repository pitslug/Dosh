namespace Budgeting.Api.Data;

/// <summary>
/// Marks budget data (docs/SPEC.md 4.10): the rows of one budget. Every such entity has a required
/// <see cref="BudgetId"/> with a foreign key and an index, and <see cref="AppDbContext"/> confines every query on it
/// to the current budget and stamps the current budget on every row it adds.
/// </summary>
public interface IBudgetOwned
{
    Guid BudgetId { get; set; }
}

/// <summary>
/// The budget a request is working in. Scoped, so it lives for one request. It starts unset, is set once (by
/// <c>BudgetAccessFilter</c> or <c>BudgetRemoval</c>, or read only by <c>/mcp</c> from an assistant's key), and refuses to be set again to a different budget, so a
/// request can never touch two budgets.
/// </summary>
public sealed class CurrentBudget
{
    private Guid? _id;

    /// <summary>The current budget, or null when none is set.</summary>
    public Guid? Id => _id;

    /// <summary>The current budget; throws when none is set.</summary>
    public Guid Required => _id ?? throw new InvalidOperationException("No budget is set for this request.");

    public void Set(Guid id)
    {
        if (id == Guid.Empty) throw new ArgumentException("A budget id cannot be empty.", nameof(id));
        if (_id is Guid existing && existing != id)
            throw new InvalidOperationException("The current budget is already set to a different budget.");
        _id = id;
    }

    /// <summary>True when this request may write nothing: <see cref="AppDbContext"/> refuses its saves (docs/SPEC.md 4.40).</summary>
    public bool IsReadOnly { get; private set; }

    /// <summary>Sets the budget for a request that only reads it. Nothing sets it back.</summary>
    public void SetReadOnly(Guid id)
    {
        Set(id);
        IsReadOnly = true;
    }
}
