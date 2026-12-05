using Budgeting.Api.Accounts;
using Budgeting.Api.Infrastructure;

namespace Budgeting.Api.Transactions;

/// <summary>
/// What a reconcile locks on a transaction (brief 5.3, docs/SPEC.md 4.4): everything that affects a balance or the
/// statement. A row's category, its income flag and the categories of its existing split lines are not here: they move
/// budget figures only, so a person may change them on a reconciled row without an unlock (owner, 2 December 2026).
/// Every other stored column of <see cref="Transaction"/> left out is one a hand edit never sets: <c>Id</c>,
/// <c>BudgetId</c>, <c>Revision</c> (it rises on any change), <c>CreatedAt</c>, <c>ImportId</c>, <c>ImportHash</c>,
/// <c>IsBalancing</c>, <c>SplitParentId</c> and <c>TransferPairId</c> (a transfer is judged by <see cref="TransferAccountId"/>).
/// A new stored column is added here, or named in this list as left open, in the same change.
/// <see cref="NewPayeeName"/> is a payee name that answers to no payee yet (a new payee would be created).
/// <see cref="Lines"/> is each split line's amount and memo in order, null for a row that is not a split.
/// </summary>
public sealed record ReconciledFields(
    Guid AccountId,
    DateOnly Date,
    long AmountCents,
    Guid? PayeeId,
    string? NewPayeeName,
    string Memo,
    TransactionState State,
    bool NeedsApproval,
    Guid? TransferAccountId,
    bool IsStartingBalance,
    IReadOnlyList<(long? AmountCents, string Memo)>? Lines)
{
    /// <summary>A stored row's locked fields; <paramref name="lines"/> are its split lines (none for a plain row).</summary>
    public static ReconciledFields Of(Transaction row, IEnumerable<Transaction>? lines = null)
    {
        var split = lines?.Select(l => ((long?)l.AmountCents, l.Memo)).ToList();
        return new(row.AccountId, row.Date, row.AmountCents, row.PayeeId, null, row.Memo, row.State, row.NeedsApproval, row.TransferAccountId,
            row.IsStartingBalance, split is { Count: > 0 } ? split : null);
    }

    public bool SameAs(ReconciledFields other) =>
        this with { Lines = null } == other with { Lines = null }
        && (Lines is null ? other.Lines is null : other.Lines is not null && Lines.SequenceEqual(other.Lines));
}

/// <summary>
/// The one rule for what a person may change on a reconciled row without an unlock: anything outside
/// <see cref="ReconciledFields"/>, as long as every locked field keeps its value. A locked field sent with the value it
/// already has is no change. Compared on the result of a hand write before it is saved: a PATCH's row and lines, and a
/// transfer's kept other leg. Bulk setCategory changes only the category and income flag, so it cannot reach a locked
/// field and needs no comparison. Importers and ingest never use it, so they gain nothing: they still refuse any change
/// to a reconciled row.
/// </summary>
public static class ReconciledLock
{
    public const string Refusal = "This transaction is reconciled. Unlock it before changing it.";

    /// <summary>Refuses, with <paramref name="because"/> or the lock's own words, unless every locked field is unchanged.</summary>
    public static void Require(ReconciledFields before, ReconciledFields after, string? because = null)
    {
        if (!before.SameAs(after)) throw ApiProblem.Conflict(because ?? Refusal);
    }
}
