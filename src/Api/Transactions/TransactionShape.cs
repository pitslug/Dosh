using Budgeting.Api.Accounts;
using Budgeting.Api.Categories;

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
}

/// <summary>A refusal: the rule, the HTTP status the write paths answer with, and the words they show.</summary>
public sealed record ShapeRefusal(ShapeRule Rule, int Status, string Detail)
{
    public ApiProblem ToProblem() => Status == StatusCodes.Status409Conflict ? ApiProblem.Conflict(Detail) : ApiProblem.BadInput(Detail);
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
    /// For a transfer, the state its other leg will have once written; null when the caller does not say (a new leg starts
    /// uncleared). Whether a transfer needs a category is judged on the stricter of the two legs' states.
    /// </summary>
    public TransactionState? OtherLegState { get; init; }
}

/// <summary>The facts about an account the rules need.</summary>
public sealed record ShapeAccount(Guid Id, string Name, AccountGroup Group, bool IsClosed)
{
    public static ShapeAccount From(Account a) => new(a.Id, a.Name, a.Group, a.IsClosed);
}

/// <summary>The facts about a category the rules need. <see cref="HasItems"/>: it holds line items, so it is not a leaf.</summary>
public sealed record ShapeCategory(Guid Id, string Name, CategoryKind Kind, bool HasItems)
{
    public static ShapeCategory From(Category c, bool hasItems) => new(c.Id, c.Name, c.Kind, hasItems);
}

/// <summary>The stored row a draft replaces, when there is one.</summary>
public sealed record ShapeExisting(Guid AccountId, Guid? TransferAccountId, TransactionState State, bool MayBeUncategorised)
{
    public static ShapeExisting From(Transaction t) => new(t.AccountId, t.TransferAccountId, t.State, TransactionRules.MayBeUncategorised(t));

    /// <summary>For a stored transfer leg, its other leg's stored state; its refusal words follow the stricter of the two.</summary>
    public TransactionState? OtherLegState { get; init; }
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

    /// <summary>Checks the draft in the order the write paths always have; returns the first refusal, or null.</summary>
    /// <param name="existing">The stored row being replaced, or null for a new row.</param>
    public static ShapeRefusal? Check(
        ShapeDraft draft,
        ShapeMode mode,
        IReadOnlyDictionary<Guid, ShapeAccount> accounts,
        IReadOnlyDictionary<Guid, ShapeCategory> categories,
        ShapeExisting? existing = null)
    {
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
            if (draft.IsIncome) return Bad(ShapeRule.IncomeWithCategory, "Income goes to Unallocated, so it takes no category.");
            if (CheckCategory(categoryId, account, categories) is { } categoryRefusal) return categoryRefusal;
        }

        var transferWithoutEffect = false;
        if (other is not null)
        {
            transferWithoutEffect = TransactionRules.IsTransferWithoutBudgetEffect(account.Group, other.Group);
            if ((draft.CategoryId is not null || draft.IsIncome) && transferWithoutEffect)
                return Bad(ShapeRule.TransferWithoutEffectCategorised,
                    "This transfer takes no category or income. Only the cash side of a transfer with a loan or tracking account does.");
        }
        else if (draft.IsIncome && account.Group != AccountGroup.Cash)
        {
            return Bad(ShapeRule.IncomeNotOnCash, "Only a cash account receives income.");
        }

        if (draft.IsStartingBalance && StartingBalanceField(draft) is string field)
            return Conflict(ShapeRule.StartingBalanceShape, string.Format(StartingBalanceRefusal, field));

        // A plain row on a loan has no budget effect, so it takes no category (owner, 1 December 2026). A draft for a
        // transfer is the whole transfer, so one between a loan or tracking account and cash still needs one.
        var plainLoanRow = account.Group == AccountGroup.Loan && other is null;
        return CheckCategoryPresent(draft, mode, existing, transferWithoutEffect, plainLoanRow);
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
            total += amount;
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
    /// budget (a plain row on a loan) never needs one, from any caller.
    /// </summary>
    private static ShapeRefusal? CheckCategoryPresent(ShapeDraft draft, ShapeMode mode, ShapeExisting? existing, bool transferWithoutEffect, bool takesNoCategory)
    {
        if (mode == ShapeMode.Ingest && draft.State != TransactionState.Uncleared)
            return Bad(ShapeRule.IngestNotUncleared, "A row from ingest arrives uncleared and waits for approval.");
        if (takesNoCategory) return null;
        if (TransactionRules.HasCategory(draft.CategoryId, draft.IsIncome, draft.Splits is not null, transferWithoutEffect)) return null;

        // A transfer is one transaction: it is as settled as its more settled leg, whichever leg the request names.
        var state = Stricter(draft.State, draft.OtherLegState);
        switch (mode)
        {
            case ShapeMode.HandNew:
                return Bad(ShapeRule.CategoryRequired, TransactionRules.ChooseCategory);
            case ShapeMode.HandEdit:
                if (existing is null) return Bad(ShapeRule.CategoryRequired, TransactionRules.ChooseCategory);
                if (state == TransactionState.Uncleared || existing.MayBeUncategorised) return null;
                return Conflict(ShapeRule.ClearedNeedsCategory, Stricter(existing.State, existing.OtherLegState) switch
                {
                    TransactionState.Cleared => "This transaction is cleared, so it needs a category. Un-clear it before removing its category.",
                    TransactionState.Reconciled => "This transaction is reconciled, so it needs a category.",
                    _ => "Choose a category before clearing this transaction.",
                });
            case ShapeMode.Ingest:
                return null;
            case ShapeMode.Restore:
                if (state == TransactionState.Uncleared || draft.IsStartingBalance || draft.IsBalancing) return null;
                return Conflict(ShapeRule.ClearedNeedsCategory, "Choose a category before clearing this transaction.");
            default:
                if (state == TransactionState.Uncleared || draft.IsStartingBalance || existing?.MayBeUncategorised == true) return null;
                return Conflict(ShapeRule.ClearedNeedsCategory, "Choose a category before clearing this transaction.");
        }
    }

    /// <summary>The more settled of a leg's state and its other leg's: Reconciled, then Cleared, then Uncleared.</summary>
    private static TransactionState Stricter(TransactionState state, TransactionState? other) =>
        other is TransactionState o && o > state ? o : state;

    private static ShapeRefusal Bad(ShapeRule rule, string detail) => new(rule, StatusCodes.Status400BadRequest, detail);

    private static ShapeRefusal Conflict(ShapeRule rule, string detail) => new(rule, StatusCodes.Status409Conflict, detail);
}
