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
    bool? Unlock);

public enum BulkAction { Clear, Unclear, SetCategory, Delete }

public sealed record BulkInput(List<Guid>? Ids, BulkAction? Action, Guid? CategoryId);

public sealed record BulkResult(int Changed, int SkippedReconciled, int SkippedNoCategory);

public sealed record SplitView(Guid Id, Guid? CategoryId, string? CategoryName, long AmountCents, string Memo);

public sealed record TransactionView(
    Guid Id,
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
    bool IsIncome,
    bool IsStartingBalance,
    Guid? TransferAccountId,
    IReadOnlyList<SplitView> Splits,
    long RunningBalanceCents);

/// <summary>An expected row from a bill or pay. Always empty until scheduled items exist.</summary>
public sealed record ExpectedView(Guid ScheduledItemId, DateOnly Date, string Name, long AmountCents, Guid? CategoryId);

public sealed record TransactionList(IReadOnlyList<TransactionView> Transactions, IReadOnlyList<ExpectedView> Expected);
