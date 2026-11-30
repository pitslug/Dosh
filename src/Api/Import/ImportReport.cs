namespace Budgeting.Api.Import;

public sealed record ReportCounts(
    KindCounts Accounts, KindCounts CategoryGroups, KindCounts Categories, KindCounts Transactions, KindCounts Allocations);

/// <summary>
/// What an import will do, or did, in the app's own words (SPEC 4.11, "The report"): counts for each kind, every listed
/// item with its reason, each account's balance here against the source's, and each category's Available that differs.
/// </summary>
public sealed record ImportReport(
    string PlanHash,
    bool FirstImport,
    bool Applied,
    ReportCounts Counts,
    IReadOnlyList<ReportItem> Items,
    IReadOnlyList<BalanceLine> Balances,
    IReadOnlyList<AvailableLine> Available)
{
    public static ImportReport From(ImportPlan plan, bool applied) => new(
        plan.PlanHash,
        plan.FirstImport,
        applied,
        new ReportCounts(
            new KindCounts(plan.Accounts.Count, 0, 0, plan.AccountsLeftAlone),
            new KindCounts(plan.Groups.Count, 0, 0, 0),
            new KindCounts(plan.Categories.Count, 0, 0, 0),
            new KindCounts(plan.Creates.Count, plan.Updates.Count, plan.Deletes.Count, plan.RowsLeftAlone),
            // An allocation set is a create or an overwrite of one month's figure; both count as written.
            new KindCounts(plan.AllocationSets.Count, 0, plan.AllocationRemovals.Count, 0)),
        plan.Items,
        plan.Balances,
        plan.Available);
}
