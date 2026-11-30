namespace Budgeting.Api.Accounts;

/// <summary>A loan's terms. On create all but the offset are required; on PATCH it replaces the terms.</summary>
public sealed record LoanInput(int? RateBasisPoints, long? RepaymentCents, LoanFrequency? Frequency, DateOnly? NextDue, Guid? OffsetAccountId);

public sealed record CreateAccountInput(
    string? Name, AccountGroup? Group, TrackingKind? TrackingKind, long? OpeningCents, DateOnly? AsAt, LoanInput? Loan);

/// <summary><c>rateFrom</c> is the date a changed loan rate applies from; today if omitted.</summary>
public sealed record UpdateAccountInput(string? Name, AccountGroup? Group, TrackingKind? TrackingKind, LoanInput? Loan, DateOnly? RateFrom);

public sealed record ReconcileInput(long? BankBalanceCents, bool? AddBalancingTransaction);

/// <summary><c>UndoStepId</c>: the undo step the reconcile recorded (docs/SPEC.md 4.14), null when nothing was reconciled.</summary>
public sealed record ReconcileResult(bool Reconciled, long DifferenceCents, int LockedCount, Guid? UndoStepId = null);

public sealed record LoanView(int? RateBasisPoints, long RepaymentCents, LoanFrequency Frequency, DateOnly NextDue, Guid? OffsetAccountId);

public sealed record AccountView(
    Guid Id,
    Guid BudgetId,
    string Name,
    AccountGroup Group,
    TrackingKind? TrackingKind,
    long BalanceCents,
    long ClearedBalanceCents,
    bool IsClosed,
    bool HasTransactions,
    int AttentionCount,
    Guid? PaymentCategoryId,
    DateTimeOffset? LastReconciledAt,
    LoanView? Loan);
