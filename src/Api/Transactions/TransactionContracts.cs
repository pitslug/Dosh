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

/// <summary>Any of the create fields, or <c>state</c>, or <c>unlock: true</c>. Read through a PatchBody.</summary>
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
    Guid? ScheduledItemId,
    DateOnly? ScheduledDate);

public enum BulkAction { Clear, Unclear, SetCategory, Delete }

public sealed record BulkInput(List<Guid>? Ids, BulkAction? Action, Guid? CategoryId);

/// <summary><c>UndoStepId</c>: the undo step the action recorded (docs/SPEC.md 4.14), null when it changed nothing.</summary>
public sealed record BulkResult(int Changed, int SkippedReconciled, int SkippedNoCategory, Guid? UndoStepId = null);

public sealed record SplitView(Guid Id, Guid? CategoryId, string? CategoryName, long AmountCents, string Memo);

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
    IReadOnlyList<SplitView> Splits,
    long RunningBalanceCents,
    Guid? ScheduledItemId,
    DateOnly? ScheduledDate,
    long? ExpectedAmountCents)
{
    /// <summary>The undo step the write that returned this recorded (docs/SPEC.md 4.14); always null in lists.</summary>
    public Guid? UndoStepId { get; init; }
}

/// <summary>What a delete answers: the undo step it recorded.</summary>
public sealed record UndoStepAnswer(Guid? UndoStepId);

/// <summary>An expected row from a bill or pay; <see cref="Kind"/> is <c>bill</c> or <c>pay</c>.</summary>
public sealed record ExpectedView(Guid ScheduledItemId, DateOnly Date, string Name, long AmountCents, Guid? CategoryId, string Kind);

public sealed record TransactionList(IReadOnlyList<TransactionView> Transactions, IReadOnlyList<ExpectedView> Expected);
