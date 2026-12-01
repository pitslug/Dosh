using Budgeting.Api.Accounts;
using Budgeting.Api.Categories;
using Budgeting.Api.Transactions;
using Budgeting.Engine.Needs;

namespace Budgeting.Api.Import;

/// <summary>
/// An account the plan writes to: one already here (<see cref="Id"/>) or one the plan creates (<see cref="SourceId"/>).
/// <see cref="Key"/> is what the plan hash sees: an app id only for something that already exists.
/// </summary>
public sealed record AccountRef(Guid? Id, string? SourceId)
{
    public static AccountRef Existing(Guid id) => new(id, null);
    public static AccountRef New(string sourceId) => new(null, sourceId);
    public string Key => Id is Guid id ? "id:" + id.ToString("N") : "src:" + SourceId;
}

/// <summary>A group already here or one the plan creates.</summary>
public sealed record GroupRef(Guid? Id, string? SourceId)
{
    public string Key => Id is Guid id ? "id:" + id.ToString("N") : "src:" + SourceId;
}

/// <summary>
/// A category already here (<see cref="Id"/>), one the plan creates (<see cref="SourceId"/>), or the payment category of
/// an account the plan creates (<see cref="PaymentOfAccount"/>, the account's source id).
/// </summary>
public sealed record CategoryRef(Guid? Id, string? SourceId, string? PaymentOfAccount)
{
    public static CategoryRef Existing(Guid id) => new(id, null, null);
    public static CategoryRef New(string sourceId) => new(null, sourceId, null);
    public static CategoryRef PaymentOf(string accountSourceId) => new(null, null, accountSourceId);

    public string Key => Id is Guid id ? "id:" + id.ToString("N") : SourceId is not null ? "src:" + SourceId : "pay:" + PaymentOfAccount;
}

/// <summary>
/// A row's payee (SPEC 4.12): one already here (<see cref="Id"/>, found through any of its names in the snapshot) or a new
/// one with <see cref="NewName"/>. The writer uses the id it is given without looking the name up again and creates a payee
/// only for a new one, so a name removed or a payee merged after the snapshot changes the plan hash or refuses the write.
/// </summary>
public sealed record PayeeRef(Guid? Id, string? NewName)
{
    public static PayeeRef Existing(Guid id) => new(id, null);
    public static PayeeRef New(string name) => new(null, name);

    /// <summary>What the plan hash sees: the app id of an existing payee, or the normalised name of a new one.</summary>
    public string Key => Id is Guid id ? "id:" + id.ToString("N") : "new:" + Budgeting.Api.Payees.Payee.Normalise(NewName ?? "");
}

public sealed record PlannedReconciliation(DateTimeOffset At, long BalanceCents);

/// <summary>
/// An account to create. A tracking account gets one valuation of <see cref="ValuationCents"/> dated the day of the import;
/// <see cref="CloseAfter"/> closes it once its rows are written. <see cref="PaymentCategorySourceId"/>: the source category
/// the owner chose as its payment category, which becomes that category's <c>ExternalId</c>; null when none was chosen.
/// </summary>
public sealed record PlannedAccount(
    string SourceId, string Name, AccountGroup Group, TrackingKind? TrackingKind, bool CloseAfter, long? ValuationCents,
    PlannedReconciliation? Reconciliation, string? PaymentCategorySourceId = null);

/// <summary>A card or loan this run creates that no category matched by name: the owner may choose its payment category.</summary>
public sealed record PaymentChoiceLine(string AccountId, string AccountName, string Kind, string? CategoryId);

/// <summary>A source category this run would otherwise create as an ordinary one, offered as a payment category.</summary>
public sealed record PaymentCandidate(string CategoryId, string Name, string GroupName, bool Hidden);

public sealed record PlannedGroup(string SourceId, string Name, int SortOrder);

public sealed record PlannedNeed(NeedKind Kind, long AmountCents, NeedMode Mode);

public sealed record PlannedCategory(string SourceId, GroupRef Group, string Name, int SortOrder, bool Hidden, PlannedNeed? Need);

public sealed record PlannedLine(CategoryRef? Category, long AmountCents, string Memo);

public sealed record PlannedSide(AccountRef Account, string ImportId, TransactionState State, bool NeedsApproval, string Memo);

/// <summary>A row (or a transfer as one pair) as the import writes it. The plan's equivalent of <see cref="ImportedRow"/>.</summary>
public sealed record PlannedRow(
    string SourceId,
    AccountRef Account,
    string ImportId,
    DateOnly Date,
    long AmountCents,
    PayeeRef? Payee,
    CategoryRef? Category,
    bool IsIncome,
    string Memo,
    TransactionState State,
    bool NeedsApproval,
    IReadOnlyList<PlannedLine>? Splits,
    PlannedSide? Transfer,
    bool IsStartingBalance);

/// <summary>A row the plan changes or deletes, with the revision the snapshot saw. The writer holds every one.</summary>
public sealed record HeldRow(Guid Id, int Revision);

public sealed record RowCreate(PlannedRow Row);

/// <summary>
/// An existing row rewritten as <see cref="Row"/>. <see cref="FormerOtherSide"/>: what becomes of the row's former
/// other leg when the transfer goes (null: the source no longer has it, so it is removed). <see cref="Held"/> lists the
/// row, its split lines, its other leg and any row the new transfer takes as its other leg.
/// <see cref="HashedReleaseOfFormerLeg"/> feeds the plan hash only: the writer needs no flag, because a row written without
/// its former other leg releases that leg by itself.
/// </summary>
public sealed record RowUpdate(Guid RowId, PlannedRow Row, PlannedRow? FormerOtherSide, bool HashedReleaseOfFormerLeg, IReadOnlyList<HeldRow> Held);

/// <summary>An existing row the source no longer has, removed without a tombstone (with its other leg and lines).</summary>
public sealed record RowDelete(Guid RowId, string ImportId, IReadOnlyList<HeldRow> Held);

public sealed record PlannedAllocation(int Month, CategoryRef Category, long AmountCents);

public sealed record AllocationRemoval(Guid AllocationId, int Month, Guid CategoryId);

/// <summary>One listed item of the report: a stable code, the words, and the source row or item it is about.</summary>
public sealed record ReportItem(string Code, string Text, string? SourceId = null);

public sealed record BalanceLine(string Account, long HereCents, long SourceCents, IReadOnlyList<string> Causes);

public sealed record AvailableLine(string Category, long HereCents, long SourceCents);

/// <summary>
/// An account whose transactions in the source do not add up to the source's balance (SPEC 4.11, "Checking the export"): a
/// warning, never a stop. <see cref="TransactionsCents"/> is what its transactions add up to, <see cref="SourceCents"/> the
/// source's balance, <see cref="DifferenceCents"/> the second less the first. <see cref="Unapproved"/> counts its
/// transactions not yet approved there; <see cref="MatchesPart"/> is <c>cleared</c> or <c>uncleared</c> when the
/// transactions add up to that part of the balance instead, else null. <see cref="HereCents"/>: its balance here after the
/// plan for an account the plan creates, and as it stands for one already here (for a tracking account, its valuation).
/// <see cref="Text"/> is worded for a preview; <see cref="AppliedText"/>, for the report of an import that was applied, is
/// what <see cref="ImportReport.From"/> sends then as <c>text</c>. Shown to the owner and never logged.
/// </summary>
public sealed record UnbalancedLine(
    string AccountId, string Account, long TransactionsCents, long SourceCents, long DifferenceCents, int Unapproved, string? MatchesPart,
    long HereCents, string Text, [property: System.Text.Json.Serialization.JsonIgnore] string AppliedText);

public sealed record KindCounts(int Created, int Updated, int Deleted, int LeftAlone);

/// <summary>
/// Everything an import will do, worked out from the export and a snapshot alone (SPEC 4.11). The writer applies it as it
/// is; the report is made from it; <see cref="PlanHash"/> covers every write.
/// </summary>
public sealed class ImportPlan
{
    public required Guid BudgetId { get; init; }
    public required string SourcePlanId { get; init; }
    public required bool ReplaceAllocations { get; init; }
    public required bool FirstImport { get; init; }

    public List<PlannedAccount> Accounts { get; } = [];
    public List<PlannedGroup> Groups { get; } = [];
    public List<PlannedCategory> Categories { get; } = [];
    public List<RowCreate> Creates { get; } = [];
    public List<RowUpdate> Updates { get; } = [];
    public List<RowDelete> Deletes { get; } = [];
    public List<PlannedAllocation> AllocationSets { get; } = [];
    public List<AllocationRemoval> AllocationRemovals { get; } = [];

    public List<ReportItem> Items { get; } = [];
    public List<BalanceLine> Balances { get; } = [];
    public List<AvailableLine> Available { get; } = [];

    /// <summary>
    /// Accounts whose source transactions do not add up to the source's balance, listed on every preview where the gap still
    /// matters here: they describe the source, not this run's writes, so they are not among <see cref="Items"/>. Hashed.
    /// </summary>
    public List<UnbalancedLine> Unbalanced { get; } = [];

    /// <summary>What the owner may choose (SPEC 4.11, "Choosing a payment category"); not written, so not hashed itself.</summary>
    public List<PaymentChoiceLine> PaymentChoices { get; } = [];
    public List<PaymentCandidate> PaymentCandidates { get; } = [];

    public int AccountsLeftAlone { get; set; }
    public int RowsLeftAlone { get; set; }

    public string PlanHash { get; set; } = "";

    public bool HasWrites =>
        Accounts.Count + Groups.Count + Categories.Count + Creates.Count + Updates.Count + Deletes.Count
        + AllocationSets.Count + AllocationRemovals.Count > 0;
}

/// <summary>The export cannot be imported as it is: the plan stops with a plain message and nothing is written.</summary>
public sealed class ImportStoppedException(string message) : Exception(message);

/// <summary>The engine refused the plan's projection: the planner is at fault. Carries only the engine's exception type.</summary>
public sealed class ImportCannotBePlannedException(string innerType) : Exception("The import cannot be planned.")
{
    public string InnerType { get; } = innerType;
}
