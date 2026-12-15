using Budgeting.Api.Accounts;
using Budgeting.Api.Budget;
using Budgeting.Api.Categories;
using Budgeting.Api.Transactions;
using Budgeting.Engine.Reports;
using E = Budgeting.Engine.BudgetMaths;

namespace Budgeting.Api.Reports;

/// <summary>
/// The engine's report inputs from stored rows (docs/SPEC.md 4.28), built one way for the reports and for Days of cash (4.30).
/// </summary>
public static class ReportLedger
{
    /// <summary>
    /// Every entry the budget calculation gets (split lines and unsplit rows, both legs of a transfer); a split line carries its
    /// parent's payee. Built once, never reordered or filtered: a line names its entry by index into this list, and
    /// <c>EntryRows</c> holds the stored row behind each entry, index for index. Without <paramref name="withPayees"/> no entry
    /// carries a payee, for a reader of totals only (Days of cash): which line an entry gives never reads its payee.
    /// </summary>
    public static (ReportInputs Inputs, IReadOnlyList<Transaction> EntryRows) Inputs(
        IEnumerable<Account> accounts, IReadOnlyList<Category> categories, IReadOnlyList<Transaction> rows, bool withPayees = true)
    {
        var payeeOf = withPayees ? rows.Where(t => t.SplitParentId is null).ToDictionary(t => t.Id, t => t.PayeeId) : [];
        var splitParents = rows.Where(t => t.SplitParentId is not null).Select(t => t.SplitParentId!.Value).ToHashSet();
        var children = categories.Where(c => c.ParentId is not null).ToLookup(c => c.ParentId!.Value);
        var entryRows = rows.Where(t => !splitParents.Contains(t.Id)).ToList();
        var inputs = new ReportInputs(
            accounts.Select(BudgetSnapshot.EngineAccount).ToList(),
            categories.Select(c => new E.Category(c.Id, BudgetSnapshot.KindOf(c.Kind), !children[c.Id].Any())).ToList(),
            entryRows
                .Select(t => new ReportEntry(TransferLegs.EntryOf(t),
                    !withPayees ? null : t.SplitParentId is Guid parent ? payeeOf.GetValueOrDefault(parent) : t.PayeeId, t.IsBalancing))
                .ToList());
        return (inputs, entryRows);
    }

    /// <summary>Profit and loss's total spending of these lines: every spending line added up, so a refund takes it down.</summary>
    public static long SpendingCents(IEnumerable<ReportLine> lines) =>
        lines.Where(l => l.Kind == ReportLineKind.Spending).Aggregate(0L, (sum, l) => checked(sum + l.Amount.Cents));
}
