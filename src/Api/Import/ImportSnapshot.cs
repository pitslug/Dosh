using Budgeting.Api.Accounts;
using Budgeting.Api.Budget;
using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
using Budgeting.Api.Payees;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;
using BudgetRow = Budgeting.Api.Budgets.Budget;

namespace Budgeting.Api.Import;

/// <summary>What the planner reads of the budget: its rows as they stand, its payees' names and tombstones, and where it was imported from.</summary>
public sealed class ImportSnapshot
{
    public required Guid BudgetId { get; init; }
    public string? ImportSource { get; init; }
    public string? ImportSourceId { get; init; }
    public required BudgetSnapshot Budget { get; init; }

    /// <summary>Every name every payee answers to (SPEC 4.12): a source name is resolved to a payee through these.</summary>
    public required IReadOnlyList<PayeeName> PayeeNames { get; init; }
    public required IReadOnlyList<ImportTombstone> Tombstones { get; init; }

    /// <summary>Tracking accounts' valuations, to tell the owner when the source's balance has drifted from the latest one.</summary>
    public IReadOnlyList<Valuation> Valuations { get; init; } = [];

    /// <summary>
    /// The other source ids categories answer to, kept by a merge (docs/SPEC.md 4.9, "Merging a category"): a source category
    /// is found here by its <c>ExternalId</c> or by one of these.
    /// </summary>
    public IReadOnlyList<Categories.CategoryAlias> CategoryAliases { get; init; } = [];

    /// <summary>No accounts, categories or transactions (SPEC 4.11, "Target").</summary>
    public bool IsEmpty => Budget.Accounts.Count == 0 && Budget.Categories.Count == 0 && Budget.Transactions.Count == 0;
}

/// <summary>
/// The owner's choice of a source category as a new card's or loan's payment category (SPEC 4.11, "Choosing a payment
/// category"). Both ids are the source's.
/// </summary>
public sealed record PaymentCategoryChoice(string? AccountId, string? CategoryId);

public sealed record ImportOptions(bool ReplaceAllocations, IReadOnlyList<PaymentCategoryChoice>? PaymentCategories = null);

/// <summary>
/// Which budget an import may write to (SPEC 4.11, "Target"): an empty one, or one this source's plan was imported into
/// before. Checked at the plan stage and again inside the apply transaction.
/// </summary>
public static class ImportTarget
{
    public const string Source = "ynab";

    public const string NotEmpty =
        "This budget already has accounts, categories or transactions and was not imported from this source. Import into a new, empty budget.";

    public const string OtherPlan = "This budget was imported from a different budget in YNAB. Import that one into a new, empty budget instead.";

    /// <summary>True for a first import, false for a re-run; refuses any other budget with 409.</summary>
    public static bool Check(string? importSource, string? importSourceId, bool isEmpty, string planId)
    {
        if (importSource is null)
        {
            if (!isEmpty) throw ApiProblem.Conflict(NotEmpty);
            return true;
        }
        if (importSource != Source) throw ApiProblem.Conflict(NotEmpty);
        if (importSourceId != planId) throw ApiProblem.Conflict(OtherPlan);
        return false;
    }
}

public sealed class ImportSnapshotLoader(AppDbContext db, BudgetSnapshotLoader budget, CurrentBudget current)
{
    public async Task<ImportSnapshot> LoadAsync(CancellationToken ct)
    {
        var budgetId = current.Required;
        var row = await db.Set<BudgetRow>().AsNoTracking().SingleOrDefaultAsync(b => b.Id == budgetId, ct) ?? throw ApiProblem.BudgetNotFound();
        return new ImportSnapshot
        {
            BudgetId = budgetId,
            ImportSource = row.ImportSource,
            ImportSourceId = row.ImportSourceId,
            Budget = await budget.LoadAsync(),
            PayeeNames = await db.Set<PayeeName>().AsNoTracking().ToListAsync(ct),
            Tombstones = await db.Set<ImportTombstone>().AsNoTracking().ToListAsync(ct),
            Valuations = await db.Set<Valuation>().AsNoTracking().ToListAsync(ct),
            CategoryAliases = await db.Set<Categories.CategoryAlias>().AsNoTracking().ToListAsync(ct),
        };
    }
}
