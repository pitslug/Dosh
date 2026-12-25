using Budgeting.Api.Accounts;
using Budgeting.Api.BankFeed;
using Budgeting.Api.Categories;
using Budgeting.Api.FileImport;
using Budgeting.Api.Payees;
using Budgeting.Api.Transactions;

namespace Budgeting.Api.Assistant;

/// <summary>What one of the assistant's changing tools does to a row (docs/SPEC.md 4.42).</summary>
public enum AssistantChange
{
    Categorise,
    Approve,
}

/// <summary>A category the assistant sends: a category's id, or <c>income</c> (Unallocated).</summary>
public readonly record struct WantedCategory(Guid? Id, bool Income);

/// <summary>
/// What <see cref="AssistantChanges.Refusal"/> reads, read once for a whole call (<see cref="AssistantChangeWriter"/>): every account
/// and category of the budget, and of the rows sent their split lines, bank matches, payees and marks, and the rows near them in
/// amount and date that could be a double or the other side of a payment, with the legs of those that are transfers.
/// </summary>
public sealed record AssistantChangeFacts(
    IReadOnlyDictionary<Guid, Account> Accounts,
    IReadOnlyDictionary<Guid, Category> Categories,
    IReadOnlySet<Guid> WithItems,
    IReadOnlySet<Guid> Split,
    IReadOnlySet<Guid> Matched,
    IReadOnlyDictionary<Guid, Payee> Payees,
    IReadOnlyDictionary<Guid, AssistantMark> Marks,
    IReadOnlyList<Transaction> Nearby,
    ILookup<Guid, Transaction> Legs)
{
    public IReadOnlyDictionary<Guid, ShapeAccount> ShapeAccounts { get; } = Accounts.ToDictionary(a => a.Key, a => ShapeAccount.From(a.Value));

    public IReadOnlyDictionary<Guid, ShapeCategory> ShapeCategories { get; } =
        Categories.ToDictionary(c => c.Key, c => ShapeCategory.From(c.Value, WithItems.Contains(c.Key)));
}

/// <summary>
/// Which transactions the AI assistant may categorise or approve (docs/SPEC.md 4.42, "Which transactions"), and the plain words
/// of each refusal. The words name no id and no field: an assistant reads them, and so may the person it is talking to.
/// </summary>
public static class AssistantChanges
{
    public const string NoSuchTransaction = "There is no transaction with that id here. Ids come from search_transactions with waiting.";
    public const string Changed = "This has changed since you read it. Read it again.";
    public const string Clash = "Something changed while this was being saved. Nothing was changed. Read them again.";
    public const string SentTwice = "A transaction was sent twice. Send each once.";

    public const string NotFromTheBank = "Only a transaction the bank sent can be changed here. This one was typed in or imported, so it is left for the person.";
    public const string ClosedAccount = "Its account is closed, so it is left for the person.";
    public const string Transfer = "It is a transfer between accounts, so it is left for the person.";
    public const string Split = "It is split between categories, so it is left for the person.";
    public const string StartingBalance = "It is an account's starting balance, so it is left for the person.";
    public const string NotWaiting = "Only a transaction waiting for approval can be changed here. This one has been approved.";
    public const string Matched = "It was matched with one the person typed in, so it is left for them.";
    public const string PaymentPayee = "Its payee is set to be a payment to another account, so it is left for the person.";
    public const string SentBack = "The person put this back to waiting after it was approved here, so it is left for them.";

    public const string HasCategory = "It already has a category that the person or the payee's history gave it. Say why it looks wrong and leave the person to change it.";
    public const string TakesNoCategory = "A transaction on a loan takes no category.";
    public const string NeedsCategory = "It needs a category before it can be approved.";
    public const string CannotBeApproved = "It can't be approved as it stands, so it is left for the person.";
    public const string UnconfirmedPayee =
        "Its payee is new here: the bank named it and the person has not confirmed it yet. It is left for the person to approve.";
    public const string PossibleDouble =
        "Another transaction on the account has the same amount and a date close to it. Only the person can tell whether they are the same one, so it is left for them.";
    public const string PossiblePayment =
        "Another account has a bank transaction of the opposite amount and a date close to it, so this may be a payment between the person's own accounts. It is left for them.";

    public const string NoSuchCategory = "There is no category with that id here. Category ids come from get_budget.";
    public const string HoldsLineItems = "That category holds line items. Choose one of its line items.";
    public const string HiddenCategory = "That category is hidden. Choose one that is shown.";
    public const string PaymentCategory = "That is a card's or a loan's payment category, which only payments take.";
    public const string IncomeRefused = "This transaction can't be income.";
    public const string CategoryNotTaken = "That category can't be given to this transaction.";

    /// <summary>
    /// Why the assistant may not do <paramref name="change"/> to <paramref name="row"/>, as read for the write, in plain words; null when
    /// it may. Exactly docs/SPEC.md 4.42 "Which transactions": for both tools a top-level bank row waiting for approval on an open account,
    /// not a transfer (a lone leg included), a split or a starting balance, with no bank match, whose payee is not set to be a payment and
    /// which was not sent back (a mark that says approved on a row that waits). To give a category it has none and is not income, or has
    /// what the assistant gave it while that mark shows, and is not on a loan. To approve, its payee is not provisional (a person has
    /// confirmed it), it may be cleared, and it is neither a possible double nor a possible other side of a payment. The category sent is judged apart (<see cref="CategoryRefusal"/>).
    /// </summary>
    public static string? Refusal(Transaction row, AssistantChange change, AssistantChangeFacts facts)
    {
        if (!BankRows.IsBankImportId(row.ImportId)) return NotFromTheBank;
        if (row.TransferAccountId is not null || row.TransferPairId is not null) return Transfer;
        if (facts.Split.Contains(row.Id)) return Split;
        if (row.IsStartingBalance) return StartingBalance;
        if (!row.NeedsApproval) return NotWaiting;
        if (!facts.Accounts.TryGetValue(row.AccountId, out var account) || account.IsClosed) return ClosedAccount;
        if (facts.Matched.Contains(row.Id)) return Matched;
        if (row.PayeeId is Guid payeeId && facts.Payees.TryGetValue(payeeId, out var payee) && payee.PaymentAccountId is not null) return PaymentPayee;
        var mark = facts.Marks.GetValueOrDefault(row.Id);
        if (mark is { Approved: true }) return SentBack;

        if (change == AssistantChange.Categorise)
        {
            if ((row.CategoryId is not null || row.IsIncome) && !GaveIt(row, facts)) return HasCategory;
            if (TransactionRules.PlainRowTakesNoCategory(account.Group)) return TakesNoCategory;
            return null;
        }

        // Text a stranger can write: a person looks at a payee the first time it turns up. Approving is what confirms one, so it
        // is asked first, before a missing category sends the assistant off to give one.
        if (row.PayeeId is Guid named && facts.Payees.TryGetValue(named, out var stranger) && stranger.IsProvisional) return UnconfirmedPayee;
        var cleared = new ShapeDraft(row.AccountId, null, row.AmountCents, row.CategoryId, row.IsIncome, TransactionState.Cleared, null) { OtherLeg = OtherLeg.None };
        if (TransactionShape.Check(cleared, ShapeMode.HandEdit, facts.ShapeAccounts, facts.ShapeCategories, ShapeExisting.From(row)) is { } refused)
            return refused.Rule is ShapeRule.CategoryRequired or ShapeRule.ClearedNeedsCategory ? NeedsCategory : CannotBeApproved;
        if (IsPossibleDouble(row, facts)) return PossibleDouble;
        if (IsPossiblePayment(row, facts)) return PossiblePayment;
        return null;
    }

    /// <summary>
    /// Why the category sent may not be given to <paramref name="row"/>, or null: a category of this budget, a leaf, shown (its parent
    /// too), no payment category, and the row's shape with it allowed; income only where <see cref="TransactionShape.AcceptsIncome"/> takes it.
    /// </summary>
    public static string? CategoryRefusal(Transaction row, WantedCategory wanted, AssistantChangeFacts facts)
    {
        if (wanted.Income) return TransactionShape.AcceptsIncome(row, facts.ShapeAccounts) ? null : IncomeRefused;
        if (wanted.Id is not Guid id || !facts.Categories.TryGetValue(id, out var category)) return NoSuchCategory;
        if (facts.WithItems.Contains(id)) return HoldsLineItems;
        if (category.IsHidden || (category.ParentId is Guid parentId && facts.Categories.TryGetValue(parentId, out var parent) && parent.IsHidden)) return HiddenCategory;
        if (category.Kind != CategoryKind.Normal) return PaymentCategory;
        var draft = new ShapeDraft(row.AccountId, null, row.AmountCents, id, false, row.State, null) { OtherLeg = OtherLeg.None };
        return TransactionShape.Check(draft, ShapeMode.HandEdit, facts.ShapeAccounts, facts.ShapeCategories, ShapeExisting.From(row)) is null ? null : CategoryNotTaken;
    }

    /// <summary>Whether the row's category is the one the assistant gave it, and its mark still shows (docs/SPEC.md 4.42, "The mark").</summary>
    public static bool GaveIt(Transaction row, AssistantChangeFacts facts) =>
        facts.Marks.GetValueOrDefault(row.Id) is { GaveCategory: true } mark && mark.Shows(row, facts.Split.Contains(row.Id));

    /// <summary>
    /// A possible double (docs/SPEC.md 4.42): on its account, another top-level row of the same amount that is typed
    /// (<see cref="BankMatching.IsTyped"/>, within <see cref="BankMatching.InWindow"/>, or <see cref="BankMatching.PaymentDays"/> either way
    /// when it is a transfer leg whose other leg is a bank row), or whose import id is of another source within the window either way (judged both ways round, so it never depends on which of the
    /// two is approved). Two alike
    /// from one source are two transactions.
    /// </summary>
    private static bool IsPossibleDouble(Transaction row, AssistantChangeFacts facts) =>
        facts.Nearby.Any(other => other.Id != row.Id && other.SplitParentId is null && other.AccountId == row.AccountId && other.AmountCents == row.AmountCents
            && ((BankMatching.IsTyped(other) && BankMatching.InWindow(other.Date, row.Date, payment: OtherLegIsBankRow(other, facts)))
                || (other.ImportId is { } importId && Source(importId) != Source(row.ImportId!)
                    && (BankMatching.InWindow(other.Date, row.Date) || BankMatching.InWindow(row.Date, other.Date)))));

    /// <summary>
    /// A possible other side of a payment (docs/SPEC.md 4.24, 4.42): a bank row of the opposite amount, not yet a transfer, on another
    /// open account, within <see cref="BankMatching.PaymentDays"/> either way.
    /// </summary>
    private static bool IsPossiblePayment(Transaction row, AssistantChangeFacts facts) =>
        facts.Nearby.Any(other => other.AccountId != row.AccountId && BankMatching.IsBankRow(other)
            && other.TransferAccountId is null && other.TransferPairId is null && other.AmountCents == -row.AmountCents
            && Math.Abs(other.Date.DayNumber - row.Date.DayNumber) <= BankMatching.PaymentDays
            && facts.Accounts.TryGetValue(other.AccountId, out var account) && !account.IsClosed);

    private static bool OtherLegIsBankRow(Transaction typed, AssistantChangeFacts facts) =>
        typed.TransferPairId is Guid pairId && TransferLegs.PartnerOf(typed, facts.Legs[pairId]) is { } leg && BankMatching.IsBankRow(leg);

    /// <summary>Where an import id came from: the bank feed, a bank file, or anything else.</summary>
    private static int Source(string importId) =>
        importId.StartsWith(FeedRows.ImportIdPrefix, StringComparison.Ordinal) ? 1
        : importId.StartsWith(FileRows.ImportIdPrefix, StringComparison.Ordinal) ? 2
        : 3;
}
