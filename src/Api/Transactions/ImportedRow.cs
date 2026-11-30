namespace Budgeting.Api.Transactions;

/// <summary>
/// The other side of an imported transfer: its own account, import id, state, approval and memo (SPEC 4.11, "a
/// transfer is one pair: each leg has its own side's import id, state and memo").
/// </summary>
public sealed record ImportedTransferSide(Guid AccountId, string ImportId, TransactionState State, bool NeedsApproval, string Memo);

/// <summary>
/// A row as an import wants it written. Never bound from a request body: only the importer builds one.
/// <para>
/// <see cref="CategoryId"/> and <see cref="IsIncome"/> are the whole row's budget effect; on a transfer they land on
/// whichever leg carries an effect (the cash side of a transfer with a loan or tracking account), never on the other.
/// A transfer has no payee. <see cref="Splits"/> null means no split.
/// </para>
/// </summary>
public sealed record ImportedRow(
    Guid AccountId,
    string ImportId,
    DateOnly Date,
    long AmountCents,
    string? PayeeName,
    Guid? CategoryId,
    bool IsIncome,
    string Memo,
    TransactionState State,
    bool NeedsApproval,
    IReadOnlyList<SplitInput>? Splits = null,
    ImportedTransferSide? Transfer = null,
    bool IsStartingBalance = false);
