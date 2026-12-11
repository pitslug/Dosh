using Budgeting.Api.Accounts;
using Budgeting.Api.BankFeed;
using Budgeting.Api.Data;
using Budgeting.Api.Payees;
using Budgeting.Api.Transactions;

namespace Budgeting.Api.Undo;

/// <summary>
/// Every stored column of a <see cref="Transaction"/> except <c>BudgetId</c>; <c>Revision</c> is kept beside the image,
/// never in it, and never compared. A test fails if <see cref="Transaction"/> gains a stored column this does not carry.
/// <see cref="CreatedAt"/> is held to the microsecond, as Postgres keeps it.
/// </summary>
public sealed record TransactionImage(
    Guid Id,
    Guid AccountId,
    DateOnly Date,
    long AmountCents,
    Guid? PayeeId,
    Guid? CategoryId,
    string Memo,
    TransactionState State,
    bool NeedsApproval,
    bool IsIncome,
    bool IsStartingBalance,
    bool IsBalancing,
    string? ImportId,
    Guid? TransferAccountId,
    Guid? TransferPairId,
    Guid? SplitParentId,
    DateTimeOffset CreatedAt,
    string? ImportHash)
{
    public static TransactionImage From(Transaction t) => new(
        t.Id, t.AccountId, t.Date, t.AmountCents, t.PayeeId, t.CategoryId, t.Memo, t.State, t.NeedsApproval, t.IsIncome, t.IsStartingBalance,
        t.IsBalancing, t.ImportId, t.TransferAccountId, t.TransferPairId, t.SplitParentId,
        Timestamps.ToMicroseconds(t.CreatedAt), t.ImportHash);

    /// <summary>
    /// The fields that tie a context row (a transfer's other leg the change left alone) to its transaction: its state,
    /// memo and the rest may move on without making the step stale.
    /// </summary>
    public bool SameTies(TransactionImage other) =>
        (AccountId, TransferAccountId, TransferPairId, SplitParentId, Date, AmountCents, CategoryId, IsIncome)
        == (other.AccountId, other.TransferAccountId, other.TransferPairId, other.SplitParentId, other.Date, other.AmountCents, other.CategoryId, other.IsIncome);

    /// <summary>Writes every field onto a row with this id.</summary>
    public void WriteFieldsTo(Transaction t)
    {
        t.AccountId = AccountId;
        t.Date = Date;
        t.AmountCents = AmountCents;
        t.PayeeId = PayeeId;
        t.CategoryId = CategoryId;
        t.Memo = Memo;
        t.State = State;
        t.NeedsApproval = NeedsApproval;
        t.IsIncome = IsIncome;
        t.IsStartingBalance = IsStartingBalance;
        t.IsBalancing = IsBalancing;
        t.ImportId = ImportId;
        t.TransferAccountId = TransferAccountId;
        t.TransferPairId = TransferPairId;
        t.SplitParentId = SplitParentId;
        t.CreatedAt = CreatedAt;
        t.ImportHash = ImportHash;
    }
}

public sealed record TombstoneImage(Guid Id, Guid AccountId, string ImportId)
{
    public static TombstoneImage From(ImportTombstone t) => new(t.Id, t.AccountId, t.ImportId);
}

/// <summary>Every stored column of a <see cref="BankMatch"/> except <c>BudgetId</c> (docs/SPEC.md 4.19): a match a register write made or removed.</summary>
public sealed record BankMatchImage(Guid Id, Guid TransactionId, DateOnly TypedDate, TransactionState TypedState, bool TypedNeedsApproval,
    DateOnly BankDate, long BankAmountCents, string BankPayeeName, string? BankMemo, bool DateMoved = true)
{
    public static BankMatchImage From(BankMatch m) =>
        new(m.Id, m.TransactionId, m.TypedDate, m.TypedState, m.TypedNeedsApproval, m.BankDate, m.BankAmountCents, m.BankPayeeName, m.BankMemo, m.DateMoved);

    public BankMatch ToMatch() => new()
    {
        Id = Id, TransactionId = TransactionId, TypedDate = TypedDate, TypedState = TypedState, TypedNeedsApproval = TypedNeedsApproval,
        BankDate = BankDate, BankAmountCents = BankAmountCents, BankPayeeName = BankPayeeName, BankMemo = BankMemo, DateMoved = DateMoved,
    };
}

/// <summary>
/// Every stored column of a <see cref="PayeeRule"/> except <c>BudgetId</c> (docs/SPEC.md 4.12, "Payee rules"): the rule a register
/// write made or changed automatically. <see cref="CreatedAt"/> is held to the microsecond, as Postgres keeps it.
/// </summary>
public sealed record PayeeRuleImage(Guid Id, PayeeRuleKind Kind, string Text, string NormalisedText, Guid PayeeId, DateTimeOffset CreatedAt)
{
    public static PayeeRuleImage From(PayeeRule r) => new(r.Id, r.Kind, r.Text, r.NormalisedText, r.PayeeId, Timestamps.ToMicroseconds(r.CreatedAt));

    /// <summary>Writes every field onto a rule with this id.</summary>
    public void WriteFieldsTo(PayeeRule r)
    {
        r.Kind = Kind;
        r.Text = Text;
        r.NormalisedText = NormalisedText;
        r.PayeeId = PayeeId;
        r.CreatedAt = CreatedAt;
    }

    public PayeeRule ToRule() => new() { Id = Id, Kind = Kind, Text = Text, NormalisedText = NormalisedText, PayeeId = PayeeId, CreatedAt = CreatedAt };
}

public sealed record ReconciliationImage(Guid Id, Guid AccountId, DateTimeOffset At, long BalanceCents)
{
    public static ReconciliationImage From(Reconciliation r) => new(r.Id, r.AccountId, Timestamps.ToMicroseconds(r.At), r.BalanceCents);
}

/// <summary>
/// One whole-transaction row in a register step: its image before and after the change (null where it did not exist),
/// the revision beside each, and whether it is a context row.
/// </summary>
public sealed class TransactionEntry
{
    public Guid Id { get; set; }
    public TransactionImage? Before { get; set; }
    public int? BeforeRevision { get; set; }
    public TransactionImage? After { get; set; }
    public int? AfterRevision { get; set; }

    /// <summary>The other leg of a transfer (or a line under it) that the change left alone.</summary>
    public bool Context { get; set; }
}

/// <summary>A bank match a register write made (merge) or removed (unmatch, delete): its image before and after (null where it did not exist).</summary>
public sealed class BankMatchEntry
{
    public Guid Id { get; set; }
    public BankMatchImage? Before { get; set; }
    public BankMatchImage? After { get; set; }
}

public sealed class TombstoneEntry
{
    public Guid Id { get; set; }
    public TombstoneImage? Before { get; set; }
    public TombstoneImage? After { get; set; }
}

/// <summary>A payee rule a register write made, changed or removed: its image before and after (null where it did not exist).</summary>
public sealed class PayeeRuleEntry
{
    public Guid Id { get; set; }
    public PayeeRuleImage? Before { get; set; }
    public PayeeRuleImage? After { get; set; }
}

/// <summary>The card or loan a payee is set to pay (<see cref="Payee.PaymentAccountId"/>), before and after a register write taught it.</summary>
public sealed record PayeePaymentEntry(Guid PayeeId, Guid? Before, Guid? After);

public sealed class ReconciliationEntry
{
    public Guid Id { get; set; }
    public ReconciliationImage? Before { get; set; }
    public ReconciliationImage? After { get; set; }
}

/// <summary>An allocation the change wrote. A missing row and a row of zero are the same thing here.</summary>
public sealed record AllocationEntry(int Month, Guid CategoryId, long Before, long After);

/// <summary>
/// What <see cref="UndoStep.Rows"/> holds: the register lists or the allocation list, by the step's kind; a register step may
/// also hold allocations, those its write moved with a category change. A step from before has none (the list reads empty).
/// </summary>
public sealed class StepRows
{
    public List<TransactionEntry> Transactions { get; set; } = [];
    public List<TombstoneEntry> Tombstones { get; set; } = [];
    public List<ReconciliationEntry> Reconciliations { get; set; } = [];
    public List<AllocationEntry> Allocations { get; set; } = [];

    /// <summary>The payee rules the write made or changed automatically (docs/SPEC.md 4.12); a step from before has none.</summary>
    public List<PayeeRuleEntry> PayeeRules { get; set; } = [];

    /// <summary>The payment a payee was taught by the write (docs/SPEC.md 4.24); a step from before has none.</summary>
    public List<PayeePaymentEntry> PayeePayments { get; set; } = [];

    /// <summary>The bank matches the write made or removed (docs/SPEC.md 4.19); a step from before has none.</summary>
    public List<BankMatchEntry> BankMatches { get; set; } = [];
}
