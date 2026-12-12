using Budgeting.Api.Accounts;
using Budgeting.Api.Categories;
using Budgeting.Api.Infrastructure;

namespace Budgeting.Api.Transactions;

/// <summary>Which caller is asking: they differ on when a row may be without a category (SPEC 3).</summary>
public enum ShapeMode
{
    /// <summary>A new row typed in by hand: it needs a category to be saved at all, unless it is a plain row on a loan.</summary>
    HandNew,

    /// <summary>A stored row edited by hand: it may lose its category only while uncleared, unless it is a system row or a plain row on a loan.</summary>
    HandEdit,

    /// <summary>A row from the ingest endpoint: always uncleared and waiting for approval, so it may have no category (as may a plain row on a loan from any caller).</summary>
    Ingest,

    /// <summary>A row written by an import: it may have no category only while uncleared, as a starting balance, or as a plain row on a loan.</summary>
    Import,

    /// <summary>
    /// A stored row put back by undo or redo (docs/SPEC.md 4.14): as for an import, it may have no category only while
    /// uncleared, as a starting balance or a balancing row, or as a plain row on a loan; every other rule is as for a hand edit.
    /// </summary>
    Restore,
}

/// <summary>The rule a draft broke. Stable, so an importer can report it without parsing words.</summary>
public enum ShapeRule
{
    AccountNotFound,
    AccountClosed,
    TransferToSameAccount,
    TransferAccountNotFound,
    TransferAccountClosed,
    TransferNotAllowed,
    SplitTransfer,
    SplitWithCategory,
    SplitIncome,
    SplitLineWithoutCategory,
    CategoryNotFound,
    CategoryHasItems,
    PaymentCategoryOnCard,
    SplitLineMemoTooLong,
    SplitLineWithoutAmount,
    SplitLinesDoNotAddUp,
    IncomeWithCategory,
    TransferWithoutEffectCategorised,
    IncomeNotOnCash,
    StartingBalanceShape,
    IngestNotUncleared,
    CategoryRequired,
    ClearedNeedsCategory,
    LoanPaymentCategory,
    AmountTooLarge,
}

/// <summary>A refusal: the rule, the HTTP status the write paths answer with, and the words they show.</summary>
public sealed record ShapeRefusal(ShapeRule Rule, int Status, string Detail, string? Code = null)
{
    public ApiProblem ToProblem() =>
        Status == StatusCodes.Status409Conflict ? ApiProblem.Conflict(Detail)
        : Code is null ? ApiProblem.BadInput(Detail)
        : ApiProblem.BadInput(Detail, Code);
}

/// <summary>What a transaction would be once written. For a transfer the category and income flag are the whole
/// transfer's budget effect, whichever leg ends up carrying it.</summary>
public sealed record ShapeDraft(
    Guid AccountId,
    Guid? TransferAccountId,
    long AmountCents,
    Guid? CategoryId,
    bool IsIncome,
    TransactionState State,
    IReadOnlyList<SplitInput>? Splits,
    bool IsStartingBalance = false)
{
    /// <summary>The balancing row a reconcile adds; only <see cref="ShapeMode.Restore"/> reads it.</summary>
    public bool IsBalancing { get; init; }

    /// <summary>
    /// What the caller says about a transfer's other leg: <see cref="Transactions.OtherLeg.None"/> for a row that is not a
    /// transfer, otherwise the other leg's state once written (a kept leg's, or a new leg's Uncleared), or that the other
    /// side is checked on its own (imports). Required, so no caller can leave it out; <see cref="TransactionShape.Check"/>
    /// refuses a draft whose choice does not fit it.
    /// </summary>
    public required OtherLeg OtherLeg { get; init; }
}

/// <summary>
/// A transfer's other leg as <see cref="TransactionShape.Check"/> judges it. Whether a transfer needs a category is judged
/// on the stricter state of its two legs, never only on the leg the draft is for.
/// </summary>
public readonly record struct OtherLeg
{
    private enum Kind { Unstated, None, Known, OnItsOwn }

    private readonly Kind _kind;

    private OtherLeg(Kind kind, TransactionState? state)
    {
        _kind = kind;
        State = state;
    }

    /// <summary>The other leg's state once written, when the draft is judged with it.</summary>
    public TransactionState? State { get; }

    /// <summary>The draft is not a transfer.</summary>
    public static OtherLeg None => new(Kind.None, null);

    /// <summary>A new or replaced other leg: it starts Uncleared.</summary>
    public static OtherLeg StartsUncleared => new(Kind.Known, TransactionState.Uncleared);

    /// <summary>A kept other leg, with the state it keeps (or is given) once written.</summary>
    public static OtherLeg Kept(TransactionState state) => new(Kind.Known, state);

    /// <summary>
    /// The importer's and ingest's choice: each side of a transfer arrives with its own state and is checked on its own
    /// (the other side by its own call), so this draft is judged on its own state.
    /// </summary>
    public static OtherLeg JudgedOnItsOwn => new(Kind.OnItsOwn, null);

    internal bool IsStated => _kind != Kind.Unstated;

    internal bool IsNone => _kind == Kind.None;
}

/// <summary>The facts about an account the rules need. <see cref="PaymentCategoryId"/>: a card's or loan's payment category.</summary>
public sealed record ShapeAccount(Guid Id, string Name, AccountGroup Group, bool IsClosed, Guid? PaymentCategoryId = null)
{
    public static ShapeAccount From(Account a) => new(a.Id, a.Name, a.Group, a.IsClosed, a.PaymentCategoryId);
}

/// <summary>The facts about a category the rules need. <see cref="HasItems"/>: it holds line items, so it is not a leaf.</summary>
public sealed record ShapeCategory(Guid Id, string Name, CategoryKind Kind, bool HasItems)
{
    public static ShapeCategory From(Category c, bool hasItems) => new(c.Id, c.Name, c.Kind, hasItems);
}

/// <summary>
/// The stored row a draft replaces, when there is one. <see cref="Transfer"/>: for a transfer leg, the transfer's stored
/// budget effect and its other leg's state, which a loan payment is judged against (<see cref="TransactionShape.LoanPaymentOnWrite"/>).
/// </summary>
public sealed record ShapeExisting(Guid AccountId, Guid? TransferAccountId, TransactionState State, bool MayBeUncategorised)
{
    public StoredTransfer? Transfer { get; init; }

    public static ShapeExisting From(Transaction t) => new(t.AccountId, t.TransferAccountId, t.State, TransactionRules.MayBeUncategorised(t));

    /// <summary>The stored row with its transfer's effect, read from whichever leg stores it, and its other leg's state.</summary>
    public static ShapeExisting From(Transaction t, Transaction? otherLeg) => From(t) with
    {
        Transfer = t.TransferAccountId is null ? null
            : new StoredTransfer(t.CategoryId ?? otherLeg?.CategoryId, t.IsIncome || (otherLeg?.IsIncome ?? false), otherLeg?.State),
    };
}

/// <summary>A stored transfer's budget effect (on whichever leg holds it) and its other leg's state, null when that leg is missing.</summary>
public sealed record StoredTransfer(Guid? CategoryId, bool IsIncome, TransactionState? OtherLegState);

/// <summary>
/// What a hand write may store as a loan payment's budget effect (<see cref="TransactionShape.LoanPaymentOnWrite"/>):
/// <see cref="Gives"/> the loan's payment category, or else keeps <see cref="Kept"/>, the stored effect.
/// </summary>
public sealed record LoanPaymentWrite(Guid Payment, bool Gives, StoredTransfer? Kept)
{
    /// <summary>
    /// Whether a write may store this effect: the payment category, always (on a reconciled cash leg only when the person names
    /// it); or, when the write does not give it, exactly the effect stored.
    /// </summary>
    public bool Accepts(Guid? categoryId, bool isIncome) =>
        (categoryId == Payment && !isIncome) || (!Gives && Kept is { } kept && kept.CategoryId == categoryId && kept.IsIncome == isIncome);
}

/// <summary>
/// The one set of rules for what a transaction may be (SPEC 2.4, 3 and 4.11): accounts open, transfers between
/// allowed accounts, split lines that are leaves and add up, income only on cash, payment categories never on
/// card spending, the starting-balance limits, and when a category may be missing. Pure: everything it needs
/// is passed in, so the hand-entry path, ingest and an import planner all ask the same question. An id the
/// draft names that is missing from <c>accounts</c> or <c>categories</c> is a refusal, so a caller loads every
/// id the draft names and passes what it found.
/// </summary>
public static class TransactionShape
{
    public const string StartingBalanceRefusal = "A starting balance has only a date, an amount and a memo, so its {0} cannot be set.";

    /// <summary>The refusal of a row beyond <see cref="Import.ImportPlanner.MaxCents"/> either way (<see cref="AmountBounds"/>).</summary>
    public static readonly string AmountTooLargeRefusal = AmountBounds.Beyond("The amount");

    /// <summary>The refusal of a split line beyond the bound.</summary>
    public static readonly string SplitLineTooLargeRefusal = AmountBounds.Beyond("A split line's amount");

    public const string IncomeWithCategoryRefusal = "Income goes to Unallocated, so it takes no category.";

    public const string LoanPaymentRefusal = "A payment to or from a loan always uses the loan's payment category, so it takes no other category or income.";
    public const string LoanPaymentCode = "loan_payment_category";

    /// <summary>
    /// The category a loan payment (<see cref="TransactionRules.IsLoanPayment"/>) between these accounts takes when written by
    /// hand: the loan's payment category (owner, 4 December 2026). Null for any other pair, or a loan with none.
    /// </summary>
    public static Guid? LoanPaymentCategory(ShapeAccount account, ShapeAccount other) =>
        !TransactionRules.IsLoanPayment(account.Group, other.Group) ? null
        : account.Group == AccountGroup.Loan ? account.PaymentCategoryId
        : other.PaymentCategoryId;

    /// <summary>
    /// The one rule for a loan payment's category on a hand write (owner, 4 December 2026; review B1 and A1): null when the
    /// draft between these accounts is not a loan payment (or the loan has no payment category). A hand write gives it the
    /// loan's payment category only while the loan is open and the transfer's stored cash leg is not reconciled (a new or
    /// moved transfer has none stored); otherwise it keeps the stored effect, and the payment category is taken only when the
    /// person names it. The writer, bulk, <see cref="Check"/> and the register's read (<c>onWriteCategoryId</c>) all ask it.
    /// </summary>
    /// <param name="existing">The stored row the draft replaces, with its transfer (<see cref="ShapeExisting.From(Transaction, Transaction?)"/>), or null.</param>
    public static LoanPaymentWrite? LoanPaymentOnWrite(ShapeAccount account, ShapeAccount other, ShapeExisting? existing)
    {
        if (LoanPaymentCategory(account, other) is not Guid payment) return null;
        var loan = account.Group == AccountGroup.Loan ? account : other;
        var kept = existing is { Transfer: { } stored } && existing.AccountId == account.Id && existing.TransferAccountId == other.Id ? stored : null;
        var cashLegState = kept is null ? (TransactionState?)null : account.Group == AccountGroup.Cash ? existing!.State : kept.OtherLegState;
        return new LoanPaymentWrite(payment, !loan.IsClosed && cashLegState != TransactionState.Reconciled, kept);
    }

    /// <summary>
    /// Whether bulk setCategory to Unallocated may make this stored plain row income (docs/SPEC.md 4.4): <see cref="Check"/> on
    /// the row as it would be (income, no category, its own state), as a hand edit of the stored row. The bulk write skips a
    /// row it refuses. Call it only for a row bulk setCategory reaches (<see cref="TransactionRules.SkipForBulkCategory"/>).
    /// </summary>
    public static bool AcceptsIncome(Transaction row, IReadOnlyDictionary<Guid, ShapeAccount> accounts) =>
        Check(new ShapeDraft(row.AccountId, null, row.AmountCents, null, IsIncome: true, row.State, null) { OtherLeg = OtherLeg.None },
            ShapeMode.HandEdit, accounts, NoCategories, ShapeExisting.From(row)) is null;

    private static readonly IReadOnlyDictionary<Guid, ShapeCategory> NoCategories = new Dictionary<Guid, ShapeCategory>();

    /// <summary>Checks the draft in the order the write paths always have; returns the first refusal, or null.</summary>
    /// <param name="existing">The stored row being replaced, or null for a new row.</param>
    public static ShapeRefusal? Check(
        ShapeDraft draft,
        ShapeMode mode,
        IReadOnlyDictionary<Guid, ShapeAccount> accounts,
        IReadOnlyDictionary<Guid, ShapeCategory> categories,
        ShapeExisting? existing = null)
    {
        if (!draft.OtherLeg.IsStated || draft.OtherLeg.IsNone != (draft.TransferAccountId is null))
            throw new InvalidOperationException("A draft states its other leg: OtherLeg.None exactly when it is not a transfer.");
        // Amounts from outside are bounded before anything else is judged (AmountBounds): the engine's arithmetic is checked, and
        // a transfer's other leg is its negation, which long.MinValue does not have.
        if (!AmountBounds.Holds(draft.AmountCents)) return Bad(ShapeRule.AmountTooLarge, AmountTooLargeRefusal);
        if (!accounts.TryGetValue(draft.AccountId, out var account))
            return Bad(ShapeRule.AccountNotFound, $"There is no account with id {draft.AccountId}.");
        if (account.IsClosed && existing?.AccountId != account.Id)
            return Conflict(ShapeRule.AccountClosed, $"{account.Name} is closed. Reopen it to add transactions.");

        ShapeAccount? other = null;
        if (draft.TransferAccountId is Guid otherId)
        {
            if (otherId == draft.AccountId) return Bad(ShapeRule.TransferToSameAccount, "A transfer needs two different accounts.");
            if (!accounts.TryGetValue(otherId, out other)) return Bad(ShapeRule.TransferAccountNotFound, $"There is no account with id {otherId}.");
            if (other.IsClosed && existing?.TransferAccountId != other.Id)
                return Conflict(ShapeRule.TransferAccountClosed, $"{other.Name} is closed. Reopen it to transfer to it.");
            if (!TransactionRules.IsAllowedTransfer(account.Group, other.Group))
                return Bad(ShapeRule.TransferNotAllowed, "A card can only transfer to or from a cash account or another card, not a loan or tracking account.");
        }

        if (draft.Splits is not null && CheckSplits(draft, account, other, categories) is { } splitRefusal) return splitRefusal;

        if (draft.CategoryId is Guid categoryId)
        {
            if (draft.IsIncome) return Bad(ShapeRule.IncomeWithCategory, IncomeWithCategoryRefusal);
            if (CheckCategory(categoryId, account, categories) is { } categoryRefusal) return categoryRefusal;
        }

        var transferWithoutEffect = false;
        if (other is not null)
        {
            transferWithoutEffect = TransactionRules.IsTransferWithoutBudgetEffect(account.Group, other.Group);
            if ((draft.CategoryId is not null || draft.IsIncome) && transferWithoutEffect)
                return Bad(ShapeRule.TransferWithoutEffectCategorised,
                    "This transfer takes no category or income. Only the cash side of a transfer with a loan or tracking account does.");
            // By hand a loan payment, either way, carries the loan's payment category (owner, 4 December 2026), or keeps the
            // effect stored where a write does not give it (LoanPaymentOnWrite); the writer sets it when the request names none.
            // Imports, ingest and undo keep what the source or the image has.
            if (mode is ShapeMode.HandNew or ShapeMode.HandEdit && LoanPaymentOnWrite(account, other, existing) is { } loanPayment
                && !loanPayment.Accepts(draft.CategoryId, draft.IsIncome))
                return new ShapeRefusal(ShapeRule.LoanPaymentCategory, StatusCodes.Status400BadRequest, LoanPaymentRefusal, LoanPaymentCode);
        }
        else if (draft.IsIncome && account.Group != AccountGroup.Cash)
        {
            return Bad(ShapeRule.IncomeNotOnCash, "Only a cash account receives income.");
        }

        if (draft.IsStartingBalance && StartingBalanceField(draft) is string field)
            return Conflict(ShapeRule.StartingBalanceShape, string.Format(StartingBalanceRefusal, field));

        // A plain row outside the budget takes no category (TransactionRules.PlainRowTakesNoCategory: a plain row on a loan).
        // A draft for a transfer is the whole transfer, so one between a loan or tracking account and cash still needs one.
        var plainRowTakesNone = other is null && TransactionRules.PlainRowTakesNoCategory(account.Group);
        return CheckCategoryPresent(draft, mode, existing, transferWithoutEffect, plainRowTakesNone);
    }

    /// <summary>The first thing a starting balance cannot have that the draft gives it, or null.</summary>
    public static string? StartingBalanceField(ShapeDraft draft) =>
        draft.TransferAccountId is not null ? "transfer account"
        : draft.Splits is { Count: > 0 } ? "splits"
        : draft.CategoryId is not null ? "category"
        : draft.IsIncome ? "income flag"
        : null;

    private static ShapeRefusal? CheckSplits(ShapeDraft draft, ShapeAccount account, ShapeAccount? other, IReadOnlyDictionary<Guid, ShapeCategory> categories)
    {
        if (other is not null) return Bad(ShapeRule.SplitTransfer, "A transfer cannot be split.");
        if (draft.CategoryId is not null) return Bad(ShapeRule.SplitWithCategory, "A split takes its categories from its lines, so leave categoryId empty.");
        if (draft.IsIncome) return Bad(ShapeRule.SplitIncome, "Income cannot be split.");
        long total = 0;
        foreach (var line in draft.Splits!)
        {
            if (line.CategoryId is not Guid lineCategoryId) return Bad(ShapeRule.SplitLineWithoutCategory, "Every split line needs a categoryId.");
            if (CheckCategory(lineCategoryId, account, categories) is { } refusal) return refusal;
            if (line.Memo?.Trim() is { Length: > FieldLimits.Memo })
                return Bad(ShapeRule.SplitLineMemoTooLong, $"A split line's memo is too long: it can be at most {FieldLimits.Memo} characters.");
            if (line.AmountCents is not long amount) return Bad(ShapeRule.SplitLineWithoutAmount, "Every split line needs an amountCents.");
            if (!AmountBounds.Holds(amount)) return Bad(ShapeRule.AmountTooLarge, SplitLineTooLargeRefusal);
            // Checked, so lines can never wrap round to "add up"; bounded lines reach it only past nine million of them.
            try
            {
                total = checked(total + amount);
            }
            catch (OverflowException)
            {
                return Bad(ShapeRule.AmountTooLarge, SplitLineTooLargeRefusal);
            }
        }
        return total == draft.AmountCents
            ? null
            : Bad(ShapeRule.SplitLinesDoNotAddUp,
                $"The split lines add up to {CentsText.Format(total)} but the transaction is {CentsText.Format(draft.AmountCents)}.");
    }

    /// <summary>A category must exist, be a leaf, and never be a payment category on card spending.</summary>
    private static ShapeRefusal? CheckCategory(Guid categoryId, ShapeAccount account, IReadOnlyDictionary<Guid, ShapeCategory> categories)
    {
        if (!categories.TryGetValue(categoryId, out var category))
            return Bad(ShapeRule.CategoryNotFound, $"There is no category with id {categoryId}.");
        if (category.HasItems) return Bad(ShapeRule.CategoryHasItems, $"{category.Name} holds line items. Choose one of its line items instead.");
        if (account.Group == AccountGroup.Credit && category.Kind != CategoryKind.Normal)
            return Bad(ShapeRule.PaymentCategoryOnCard, $"{category.Name} is a payment category. Spending on a card must use a normal category.");
        return null;
    }

    /// <summary>
    /// Everything needs a category (SPEC 3). By hand, a new row needs one to be saved at all, and no row becomes or
    /// stays cleared without one except the system rows. From ingest a row is always uncleared and may wait for one.
    /// From an import a row may be without one only while uncleared, or as a starting balance. A row outside the
    /// budget (<see cref="TransactionRules.PlainRowTakesNoCategory"/>: a plain row on a loan) never needs one, from any caller.
    /// </summary>
    private static ShapeRefusal? CheckCategoryPresent(ShapeDraft draft, ShapeMode mode, ShapeExisting? existing, bool transferWithoutEffect, bool takesNoCategory)
    {
        if (mode == ShapeMode.Ingest && draft.State != TransactionState.Uncleared)
            return Bad(ShapeRule.IngestNotUncleared, "A row from ingest arrives uncleared and waits for approval.");
        if (takesNoCategory) return null;
        if (TransactionRules.HasCategory(draft.CategoryId, draft.IsIncome, draft.Splits is not null, transferWithoutEffect)) return null;

        // A transfer is one transaction: it is as settled as its more settled leg, whichever leg the request names.
        var state = Stricter(draft.State, draft.OtherLeg.State);
        switch (mode)
        {
            case ShapeMode.HandNew:
                return Bad(ShapeRule.CategoryRequired, TransactionRules.ChooseCategory);
            case ShapeMode.HandEdit:
                if (existing is null) return Bad(ShapeRule.CategoryRequired, TransactionRules.ChooseCategory);
                if (state == TransactionState.Uncleared || existing.MayBeUncategorised) return null;
                return Conflict(ShapeRule.ClearedNeedsCategory, existing.State switch
                {
                    TransactionState.Cleared => "This transaction is cleared, so it needs a category. Un-clear it before removing its category.",
                    TransactionState.Reconciled => "This transaction is reconciled, so it needs a category.",
                    _ => OtherSideNeedsCategory(draft.OtherLeg) ?? "Choose a category before clearing this transaction.",
                });
            case ShapeMode.Ingest:
                return null;
            case ShapeMode.Restore:
                if (state == TransactionState.Uncleared || draft.IsStartingBalance || draft.IsBalancing) return null;
                return Conflict(ShapeRule.ClearedNeedsCategory,
                    (draft.State == TransactionState.Uncleared ? OtherSideNeedsCategory(draft.OtherLeg) : null) ?? "Choose a category before clearing this transaction.");
            default:
                if (state == TransactionState.Uncleared || draft.IsStartingBalance || existing?.MayBeUncategorised == true) return null;
                return Conflict(ShapeRule.ClearedNeedsCategory, "Choose a category before clearing this transaction.");
        }
    }

    /// <summary>The words for an open leg refused because its other leg is settled, or null when that leg is open.</summary>
    private static string? OtherSideNeedsCategory(OtherLeg leg) => leg.State switch
    {
        TransactionState.Cleared => "The other side of this transfer is cleared, so it needs a category.",
        TransactionState.Reconciled => "The other side of this transfer is reconciled, so it needs a category.",
        _ => null,
    };

    /// <summary>The more settled of a leg's state and its other leg's: Reconciled, then Cleared, then Uncleared.</summary>
    private static TransactionState Stricter(TransactionState state, TransactionState? other) =>
        other is TransactionState o && o > state ? o : state;

    private static ShapeRefusal Bad(ShapeRule rule, string detail) => new(rule, StatusCodes.Status400BadRequest, detail);

    private static ShapeRefusal Conflict(ShapeRule rule, string detail) => new(rule, StatusCodes.Status409Conflict, detail);
}
