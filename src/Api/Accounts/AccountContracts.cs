using Budgeting.Api.BankFeed;

namespace Budgeting.Api.Accounts;

/// <summary>
/// A loan's terms. On create, and whenever a loan gets its first terms, all but the offset are required. On PATCH of a loan
/// that has terms it replaces the rate, repayment, frequency and offset, and <c>NextDue</c> is optional: sent only when the
/// owner moves the next repayment, it moves the repayment need's schedule (docs/SPEC.md 4.8); left out, the schedule stays.
/// </summary>
public sealed record LoanInput(int? RateBasisPoints, long? RepaymentCents, LoanFrequency? Frequency, DateOnly? NextDue, Guid? OffsetAccountId);

/// <summary>
/// <c>BankLink</c> (admins only, a cash account, a card or a loan): the account and its bank feed are one write (docs/SPEC.md 4.18
/// "Link"); the starting balance then comes from the bank, so <c>openingCents</c> and <c>asAt</c> are left out.
/// </summary>
public sealed record CreateAccountInput(
    string? Name, AccountGroup? Group, TrackingKind? TrackingKind, long? OpeningCents, DateOnly? AsAt, LoanInput? Loan,
    BankLinkInput? BankLink = null);

/// <summary><c>rateFrom</c> is the date a changed loan rate applies from; today if omitted.</summary>
public sealed record UpdateAccountInput(string? Name, AccountGroup? Group, TrackingKind? TrackingKind, LoanInput? Loan, DateOnly? RateFrom);

/// <summary>The body of <c>PUT /accounts/order</c> (docs/SPEC.md 4.32): one group's open accounts in their new order, and <c>From</c>, as the client saw them.</summary>
public sealed record AccountOrderInput(AccountGroup? Group, List<Guid>? Ids, List<Guid>? From);

/// <summary>A rate and the date it starts (docs/SPEC.md 4.25).</summary>
public sealed record LoanRateInput(DateOnly? FromDate, int? RateBasisPoints);

/// <summary>One of a loan's rates, as the rate history lists them.</summary>
public sealed record LoanRateView(Guid Id, DateOnly FromDate, int RateBasisPoints);

public sealed record ReconcileInput(long? BankBalanceCents, bool? AddBalancingTransaction);

/// <summary><c>UndoStepId</c>: the undo step the reconcile recorded (docs/SPEC.md 4.14), null when nothing was reconciled.</summary>
public sealed record ReconcileResult(bool Reconciled, long DifferenceCents, int LockedCount, Guid? UndoStepId = null);

/// <summary><c>NextDue</c>: the repayment need's next date (docs/SPEC.md 4.2), null when the loan has no repayment need by a date.</summary>
public sealed record LoanView(int? RateBasisPoints, long RepaymentCents, LoanFrequency Frequency, DateOnly? NextDue, Guid? OffsetAccountId);

/// <summary>
/// <c>ToApproveCents</c> and <c>NotClearedCents</c>: with the cleared balance they add up to the balance (docs/SPEC.md 4.20).
/// <c>BankFeed</c>: the link view (docs/SPEC.md 4.18) for an admin, null for a member or an account with no feed.
/// <c>BankFeedStopped</c>: the feed is stopped (its view's <c>stopped</c>), for everyone, for the side panel's dot.
/// <c>OwingTodayCents</c>: a loan's amount owing from its rows dated today or earlier, the loan simulator's start balance
/// (<see cref="AccountBalances.OwingTodayAsync"/>, docs/SPEC.md 4.27); null on every other kind.
/// </summary>
public sealed record AccountView(
    Guid Id,
    Guid BudgetId,
    string Name,
    AccountGroup Group,
    TrackingKind? TrackingKind,
    long BalanceCents,
    long ClearedBalanceCents,
    long ToApproveCents,
    long NotClearedCents,
    bool IsClosed,
    bool HasTransactions,
    int AttentionCount,
    Guid? PaymentCategoryId,
    DateTimeOffset? LastReconciledAt,
    LoanView? Loan,
    BankFeedLinkView? BankFeed,
    bool BankFeedStopped,
    long? OwingTodayCents);
