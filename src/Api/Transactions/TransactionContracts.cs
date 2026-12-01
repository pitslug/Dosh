namespace Budgeting.Api.Transactions;

public sealed record SplitInput(Guid? CategoryId, long? AmountCents, string? Memo);

public sealed record CreateTransactionInput(
    Guid? AccountId,
    DateOnly? Date,
    long? AmountCents,
    string? PayeeName,
    Guid? CategoryId,
    string? Memo,
    bool? Cleared,
    bool? IsIncome,
    Guid? TransferAccountId,
    List<SplitInput>? Splits);

/// <summary>
/// Any of the create fields, or <c>state</c>, or <c>unlock: true</c>. Read through a PatchBody. <c>approveIfReady: true</c>
/// (the register's Save on a row waiting for approval) also approves and clears the row if it may then be cleared, and is
/// ignored on a row that is not waiting.
/// </summary>
public sealed record PatchTransactionInput(
    Guid? AccountId,
    DateOnly? Date,
    long? AmountCents,
    string? PayeeName,
    Guid? CategoryId,
    string? Memo,
    bool? Cleared,
    bool? IsIncome,
    Guid? TransferAccountId,
    List<SplitInput>? Splits,
    TransactionState? State,
    bool? Unlock,
    bool? ApproveIfReady = null);

public enum BulkAction { Clear, Unclear, SetCategory, Delete }

public sealed record BulkInput(List<Guid>? Ids, BulkAction? Action, Guid? CategoryId);

/// <summary><c>UndoStepId</c>: the undo step the action recorded (docs/SPEC.md 4.14), null when it changed nothing.</summary>
public sealed record BulkResult(int Changed, int SkippedReconciled, int SkippedNoCategory, Guid? UndoStepId = null);

public sealed record SplitView(Guid Id, Guid? CategoryId, string? CategoryName, long AmountCents, string Memo);

/// <summary>
/// A transfer's budget effect, the same on both legs whichever leg stores it (SPEC 2.4, 4.4). Between cash and a loan or
/// tracking account it is the cash leg's category or income (both empty when none is set); between cash and a card it is
/// the card's payment category, <see cref="Fixed"/>, since the card leg's payment activity is not a stored category. Null
/// on a transfer with no budget effect and on a row that is not a transfer. Display only: nothing is stored for it.
/// </summary>
public sealed record TransferCategoryView(Guid? CategoryId, string? CategoryName, bool IsIncome, bool Fixed);

public sealed record TransactionView(
    Guid Id,
    Guid BudgetId,
    Guid AccountId,
    DateOnly Date,
    long AmountCents,
    Guid? PayeeId,
    string? PayeeName,
    Guid? CategoryId,
    string? CategoryName,
    string Memo,
    TransactionState State,
    bool NeedsApproval,
    bool NeedsAttention,
    bool NeedsCategory,
    bool IsIncome,
    bool IsStartingBalance,
    Guid? TransferAccountId,
    TransferCategoryView? TransferCategory,
    IReadOnlyList<SplitView> Splits,
    long RunningBalanceCents)
{
    /// <summary>The undo step the write that returned this recorded (docs/SPEC.md 4.14); always null in lists.</summary>
    public Guid? UndoStepId { get; init; }
}

/// <summary>What a delete answers: the undo step it recorded.</summary>
public sealed record UndoStepAnswer(Guid? UndoStepId);

/// <summary>An account's register: real transactions only (a need by a date or a pay never appears in it, SPEC 4.15).</summary>
public sealed record TransactionList(IReadOnlyList<TransactionView> Transactions);
