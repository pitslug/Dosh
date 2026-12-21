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
/// <c>BudgetAccessFilter</c> or <c>BudgetRemoval</c>, or read only by <c>/mcp</c> from an assistant's key, whose two changing tools may be allowed one save), and refuses to be set again to a different budget, so a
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

    private Guid? _assistantChanges;
    private bool _assistantChangesAsked;

    /// <summary>
    /// Lets the next save of this read-only request write what the AI assistant's two tools write (docs/SPEC.md 4.42, "What such a
    /// request can save"), for the key the request was let in by: <see cref="AppDbContext"/> takes it at that save, lets through only
    /// that list, and throws on anything else. Asked once, by the tools, after their arguments are read; good for one save, after which
    /// the request is read only again.
    /// </summary>
    public void AllowAssistantChanges(Guid keyId)
    {
        if (!IsReadOnly) throw new InvalidOperationException("Only a request on an assistant's key is allowed the assistant's changes.");
        if (_assistantChangesAsked) throw new InvalidOperationException("The assistant's changes are allowed once a request.");
        _assistantChangesAsked = true;
        _assistantChanges = keyId;
    }

    /// <summary>The key whose changes the coming save may write, or null; taken, so no later save may.</summary>
    internal Guid? TakeAssistantChanges()
    {
        var keyId = _assistantChanges;
        _assistantChanges = null;
        return keyId;
    }
}
