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
/// ignored on a row that is not waiting. <c>moveAllocations: true</c> (the person answered Yes to "Move past allocations too?")
/// moves past months' allocations with the category change in the same write and undo step (docs/SPEC.md 4.4); absent or false
/// leaves them as they are.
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
    bool? ApproveIfReady = null,
    bool? MoveAllocations = null);

public enum BulkAction { Clear, Unclear, SetCategory, Delete }

/// <summary>
/// The rows are named by <c>ids</c>, or, for setCategory only, by <c>filter</c>: every row <c>GET /transactions</c> matches with
/// those filters at the moment of the write, provided their number is still <c>expectedCount</c>, the count the person was
/// shown, and their <c>fingerprint</c> is still the one that read gave (docs/SPEC.md 4.4). Exactly one of the two. setCategory
/// takes a <c>categoryId</c>, or <c>isIncome: true</c> for Unallocated (income), never both, and <c>moveAllocations: true</c> to
/// move past months' allocations with the change (docs/SPEC.md 4.4; setCategory only).
/// </summary>
public sealed record BulkInput(
    List<Guid>? Ids, BulkAction? Action, Guid? CategoryId, BulkFilter? Filter = null, int? ExpectedCount = null, bool? IsIncome = null, string? Fingerprint = null,
    bool? MoveAllocations = null);

/// <summary>
/// The All accounts filters in a bulk body: the same fields and words as the read's query (<see cref="AllAccountsQuery"/>,
/// text throughout, so <c>attention</c> is <c>"true"</c>), read by the same code. Paging has no place here.
/// </summary>
public sealed record BulkFilter(string? Category, string? PayeeId, string? AccountId, string? From, string? To, string? Search, string? Attention, string? Transfers)
{
    public AllAccountsQuery AsQuery() => new(Category, PayeeId, AccountId, From, To, Search, Attention, Offset: null, Limit: null, Transfers);
}

/// <summary>
/// What a bulk action did. <c>Unchanged</c>: rows setCategory found already in that category. setCategory leaves alone, and
/// counts, transfers (<c>SkippedTransfers</c>), split parents (<c>SkippedSplits</c>) and starting balances
/// (<c>SkippedStartingBalances</c>); to Unallocated it also leaves alone, and counts, rows that cannot take income
/// (<c>SkippedNoIncome</c>: refused by <see cref="TransactionShape.Check"/>, which is anything off a cash account). <c>UndoStepId</c>: the undo step the action recorded (docs/SPEC.md 4.14), null when it
/// changed nothing. <c>DeletedIds</c>: for delete, the ids the request named that were deleted (a transfer's other leg,
/// deleted with it, is not listed), so the client can name a single one; empty for every other action.
/// </summary>
public sealed record BulkResult(int Changed, int SkippedReconciled, int SkippedNoCategory, Guid? UndoStepId = null)
{
    public IReadOnlyList<Guid> DeletedIds { get; init; } = [];
    public int Unchanged { get; init; }
    public int SkippedTransfers { get; init; }
    public int SkippedSplits { get; init; }
    public int SkippedStartingBalances { get; init; }
    public int SkippedNoIncome { get; init; }

    /// <summary>
    /// For clear and unclear: true when they changed a past row's category (a loan payment given its payment category) in a way
    /// that would have moved allocations, which they never do, so the allocations stayed where they were (docs/SPEC.md 4.4; owner
    /// to confirm).
    /// </summary>
    public bool AllocationsStayed { get; init; }

    /// <summary>
    /// On the answer to a write that sent <c>moveAllocations</c>: what it applied of past months' allocations, from its own plan
    /// (docs/SPEC.md 4.4): the months moved (none for No) and the months left out. Null on every other answer and in lists.
    /// </summary>
    public AllocationMovesView? AllocationMoves { get; init; }
}

public sealed record SplitView(Guid Id, Guid? CategoryId, string? CategoryName, long AmountCents, string Memo);

/// <summary>
/// A transfer's budget effect, the same on both legs whichever leg stores it (SPEC 2.4, 4.4). Between cash and a loan or
/// tracking account it is the cash leg's category or income (both empty when none is set), <see cref="Fixed"/> between cash
/// and a loan (a hand write always gives a loan payment the loan's payment category, owner 4 December 2026; a stored one
/// shows what it holds); between cash and a card it is the card's payment category, <see cref="Fixed"/>, since the card
/// leg's payment activity is not a stored category. Null
/// on a transfer with no budget effect and on a row that is not a transfer. Display only: nothing is stored for it.
/// </summary>
/// <remarks>
/// <see cref="OnWriteCategoryId"/> and its name (review B2, 4 December 2026): for a loan payment, the category a hand write
/// would store, the loan's payment category, when <see cref="TransactionShape.LoanPaymentOnWrite"/> says a write gives it;
/// null when a write keeps what is stored (a reconciled cash leg, a closed loan) and on anything but a loan payment.
/// <see cref="PaymentCategoryId"/> and its name (review A2): for a loan payment, the loan's payment category, the one category
/// a person may name for it whatever the rule says (the register's single quick-pick answer and Change category on a
/// reconciled row); null on anything else. <see cref="PaymentCategoryHidden"/>: that category is hidden (a closed loan's),
/// so the register names its answer "Use {name} (hidden)" (owner, 4 December 2026); false on anything else.
/// </remarks>
public sealed record TransferCategoryView(
    Guid? CategoryId, string? CategoryName, bool IsIncome, bool Fixed, Guid? OnWriteCategoryId = null, string? OnWriteCategoryName = null,
    Guid? PaymentCategoryId = null, string? PaymentCategoryName = null, bool PaymentCategoryHidden = false);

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

    /// <summary>
    /// On the answer to a PATCH that sent <c>approveIfReady: true</c>: true when this request approved the row, false when it
    /// did not (it could not be cleared yet, or it was no longer waiting, say approved from another tab). Null on any other
    /// answer and always in lists (docs/SPEC.md 4.4).
    /// </summary>
    public bool? ApprovedNow { get; init; }

    /// <summary>
    /// On the answer to a tick (a PATCH of <c>state</c> or <c>cleared</c> alone): true when it changed a past row's category (a
    /// loan payment given its payment category) in a way that would have moved allocations, which a tick never does, so they
    /// stayed where they were (docs/SPEC.md 4.4; owner to confirm). False on every other answer and in lists.
    /// </summary>
    public bool AllocationsStayed { get; init; }

    /// <summary>
    /// On the answer to a write that sent <c>moveAllocations</c>: what it applied of past months' allocations, from its own plan
    /// (docs/SPEC.md 4.4): the months moved (none for No) and the months left out. Null on every other answer and in lists.
    /// </summary>
    public AllocationMovesView? AllocationMoves { get; init; }

    /// <summary>
    /// Whether the row is counted in what is left to categorise (<see cref="TransactionRules.CountsToCategorise"/>): its
    /// flag, except the loan leg of a transfer counted on its cash leg (docs/SPEC.md 4.4). The register's banner counts it.
    /// </summary>
    public bool CountsToCategorise { get; init; }

    /// <summary>Whether the row is counted as waiting for the person (<see cref="TransactionRules.CountsForAttention"/>); the to-do filter shows these.</summary>
    public bool CountsForAttention { get; init; }

    /// <summary>
    /// Whether a tick gives the row the category it waits for (review A2, 4 December 2026): it needs a category and is a loan
    /// payment that a hand write gives the loan's payment category (<see cref="TransferCategoryView.OnWriteCategoryId"/>).
    /// </summary>
    public bool TickGivesCategory { get; init; }

    /// <summary>
    /// A transfer leg whose other leg is missing (<see cref="TransferLegs.IsLone"/>; owner, 5 December 2026): the budget counts it
    /// as the plain row it is, so it carries no <c>transferCategory</c>, its own category or income is its effect, and choosing a
    /// category (or income) makes it an ordinary row (docs/SPEC.md 2.4, 4.4). The client reads it and works nothing out.
    /// </summary>
    public bool LoneLeg { get; init; }

    /// <summary>
    /// On the answer to a PATCH: the payee rule the edit made automatically (docs/SPEC.md 4.12, "Payee rules", "Made
    /// automatically"), null when it made none and always in lists. The client words its toast only from this.
    /// </summary>
    public RuleMadeView? RuleMade { get; init; }

    /// <summary>
    /// On the answer to a PATCH: the payment the edit taught the row's payee (docs/SPEC.md 4.24), null when it taught none and always
    /// in lists. The client words its toast only from this.
    /// </summary>
    public PaymentLearnedView? PaymentLearned { get; init; }

    /// <summary>
    /// A bank row matched with this typed row, still waiting for approval (docs/SPEC.md 4.19): the register shows the link icon and
    /// offers Unmatch. Approving it by any path accepts the match.
    /// </summary>
    public bool ProposedMatch { get; init; }

    /// <summary>The part the row may play in Merge (docs/SPEC.md 4.19): <c>bank</c>, <c>typed</c> or null. The client works nothing out.</summary>
    public string? MatchRole { get; init; }

    /// <summary>
    /// What the AI assistant did to the row, while its mark shows (<see cref="Budgeting.Api.Assistant.AssistantMark.Shows"/>,
    /// docs/SPEC.md 4.42), otherwise null.
    /// </summary>
    public AssistantMarkView? AssistantMark { get; init; }
}

/// <summary>The assistant's mark on a row (docs/SPEC.md 4.42): its id (what Checked names), <c>approved</c>, <c>categorised</c> or <c>both</c>, and the day.</summary>
public sealed record AssistantMarkView(Guid Id, string What, DateOnly On);

/// <summary>Checked (docs/SPEC.md 4.42): 1 to 5,000 mark ids.</summary>
public sealed record AssistantCheckedInput(IReadOnlyList<Guid>? MarkIds);

/// <summary>How many of the named marks Checked removed.</summary>
public sealed record AssistantCheckedView(int Checked);

/// <summary>
/// A payee rule an edit made (docs/SPEC.md 4.12): its kind and text, the name of the payee it points to, and how many other
/// rows still waiting for approval moved to that payee in the same save.
/// </summary>
public sealed record RuleMadeView(Budgeting.Api.Payees.PayeeRuleKind Kind, string Text, string PayeeName, int Moved);

/// <summary>The payee an edit set to be a payment, and the card or loan it pays (docs/SPEC.md 4.24).</summary>
public sealed record PaymentLearnedView(string PayeeName, string AccountName);

/// <summary>What a delete answers: the undo step it recorded.</summary>
public sealed record UndoStepAnswer(Guid? UndoStepId);

/// <summary>An account's register: real transactions only (a need by a date or a pay never appears in it, SPEC 4.15).</summary>
public sealed record TransactionList(IReadOnlyList<TransactionView> Transactions);

/// <summary>
/// The All accounts filters (docs/SPEC.md 4.4), each read as text by <see cref="TransactionQueries.AllAccountsAsync"/>, so
/// every refusal is a 400 with code <c>bad_query</c>. <c>category</c> is a category id or one of the words <c>none</c>, <c>income</c> and <c>assistant</c> (the rows whose assistant's mark shows, docs/SPEC.md 4.42);
/// <c>attention</c> is <c>true</c> or <c>false</c>; <c>transfers</c> is <c>show</c> or <c>hide</c>.
/// </summary>
public sealed record AllAccountsQuery(
    string? Category, string? PayeeId, string? AccountId, string? From, string? To, string? Search, string? Attention, string? Offset, string? Limit,
    string? Transfers);

/// <summary>
/// A row of All accounts: the account register's row (<see cref="TransactionView"/>) without the running total, which
/// belongs to one account, and with its account's name.
/// </summary>
public sealed record AllAccountsRow(
    Guid Id,
    Guid BudgetId,
    Guid AccountId,
    string AccountName,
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
    IReadOnlyList<SplitView> Splits)
{
    /// <summary>As on <see cref="TransactionView"/>.</summary>
    public bool CountsToCategorise { get; init; }

    /// <summary>As on <see cref="TransactionView"/>.</summary>
    public bool CountsForAttention { get; init; }

    /// <summary>As on <see cref="TransactionView"/>.</summary>
    public bool TickGivesCategory { get; init; }

    /// <summary>As on <see cref="TransactionView"/>.</summary>
    public bool LoneLeg { get; init; }

    /// <summary>As on <see cref="TransactionView"/>.</summary>
    public bool ProposedMatch { get; init; }

    /// <summary>As on <see cref="TransactionView"/>.</summary>
    public string? MatchRole { get; init; }

    /// <summary>As on <see cref="TransactionView"/>.</summary>
    public AssistantMarkView? AssistantMark { get; init; }

    public static AllAccountsRow From(TransactionView v, string accountName) => new(
        v.Id, v.BudgetId, v.AccountId, accountName, v.Date, v.AmountCents, v.PayeeId, v.PayeeName, v.CategoryId, v.CategoryName, v.Memo, v.State,
        v.NeedsApproval, v.NeedsAttention, v.NeedsCategory, v.IsIncome, v.IsStartingBalance, v.TransferAccountId, v.TransferCategory, v.Splits)
    {
        CountsToCategorise = v.CountsToCategorise, CountsForAttention = v.CountsForAttention, TickGivesCategory = v.TickGivesCategory, LoneLeg = v.LoneLeg,
        ProposedMatch = v.ProposedMatch, MatchRole = v.MatchRole, AssistantMark = v.AssistantMark,
    };
}

/// <summary>
/// One page of All accounts. <c>TotalCount</c>, <c>OutCents</c> and <c>InCents</c> cover every row the filters match, not
/// the page; <c>ToApproveCount</c> and <c>ToCategoriseCount</c> cover every open account whatever the filters.
/// <c>NextOffset</c> is the offset of the next page, or null after the last. A change of category on reconciled rows asks nothing
/// (owner, 8 December 2026), so the read counts no reconciled rows.
/// </summary>
public sealed record AllAccountsList(
    IReadOnlyList<AllAccountsRow> Transactions, int TotalCount, long OutCents, long InCents, int ToApproveCount, int ToCategoriseCount, int? NextOffset)
{

    /// <summary>
    /// The fingerprint of every row the filters match, not the page (<see cref="TransactionQueries.Fingerprint"/>): what the
    /// filter form of the bulk change sends back with <c>expectedCount</c>, so a row leaving and another joining between this
    /// read and the press, or a matched row changed meanwhile, refuses (docs/SPEC.md 4.4).
    /// </summary>
    public string Fingerprint { get; init; } = "";

    /// <summary>How many rows of every open account carry the assistant's mark (docs/SPEC.md 4.42), whatever the filters.</summary>
    public int AssistantCount { get; init; }
}
