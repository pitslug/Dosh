using Budgeting.Api.Categories;
using Budgeting.Api.Data;
using Budgeting.Api.Payees;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Transactions;

/// <summary>
/// What an import's apply can know about the database before it writes a row, read once inside its transaction instead of
/// once per row (SPEC 4.11, "Cost"): the import ids and tombstones stored on the accounts the plan names, which
/// categories hold line items, and the payees the plan names by id (loaded into the unit of work, so finding one by id
/// asks the database nothing). On a first import the target check has just proved the budget empty, so nothing is read.
/// Rows added or removed in the unit of work are found through <see cref="Tracked"/>, the tracked rows indexed once; the
/// unique indexes on (account, import id) remain the last line of defence, turning a racing request into the usual 409.
/// Disposing it stops the index following the tracker.
/// </summary>
internal sealed class ImportLookups : IDisposable
{
    private readonly HashSet<Guid>? _accounts;
    private readonly HashSet<(Guid AccountId, string ImportId)> _stored;
    private readonly HashSet<(Guid AccountId, string ImportId)> _tombstones;

    private ImportLookups(HashSet<Guid>? accounts, HashSet<(Guid, string)> stored, HashSet<(Guid, string)> tombstones, HashSet<Guid> categoriesWithItems,
        TrackedRows tracked)
    {
        Tracked = tracked;
        _accounts = accounts;
        _stored = stored;
        _tombstones = tombstones;
        CategoriesWithItems = categoriesWithItems;
    }

    /// <summary>Categories that hold line items, as stored when the apply began; an import adds none.</summary>
    public IReadOnlySet<Guid> CategoriesWithItems { get; }

    /// <summary>The rows the unit of work tracks, indexed by import id, transfer pair and split parent.</summary>
    public TrackedRows Tracked { get; }

    public void Dispose() => Tracked.Dispose();

    /// <param name="accountIds">The stored accounts the plan's rows name; other accounts are not covered and are asked about as before.</param>
    /// <param name="payeeIds">The stored payees the plan's rows name by id.</param>
    /// <param name="emptyBudget">The target check proved the budget empty (a first import): no stored row, tombstone or category.</param>
    public static async Task<ImportLookups> LoadAsync(AppDbContext db, IReadOnlyCollection<Guid> accountIds, IReadOnlyCollection<Guid> payeeIds, bool emptyBudget,
        CancellationToken ct)
    {
        var tracked = await TrackedRows.StartAsync(db, emptyBudget, ct);
        try
        {
            if (!emptyBudget && payeeIds.Count > 0)
            {
                var payees = payeeIds.ToList();
                await db.Set<Payee>().Where(p => payees.Contains(p.Id)).LoadAsync(ct);
            }
            return await LoadAsync(db, accountIds, emptyBudget, tracked, ct);
        }
        catch
        {
            tracked.Dispose();
            throw;
        }
    }

    private static async Task<ImportLookups> LoadAsync(AppDbContext db, IReadOnlyCollection<Guid> accountIds, bool emptyBudget, TrackedRows tracked, CancellationToken ct)
    {
        if (emptyBudget) return new ImportLookups(null, [], [], [], tracked);
        var ids = accountIds.ToList();
        var stored = await db.Set<Transaction>()
            .Where(t => t.ImportId != null && ids.Contains(t.AccountId))
            .Select(t => new { t.AccountId, t.ImportId })
            .ToListAsync(ct);
        var tombstones = await db.Set<ImportTombstone>()
            .Where(t => ids.Contains(t.AccountId))
            .Select(t => new { t.AccountId, t.ImportId })
            .ToListAsync(ct);
        var parents = await db.Set<Category>().Where(c => c.ParentId != null).Select(c => c.ParentId!.Value).Distinct().ToListAsync(ct);
        return new ImportLookups(
            ids.ToHashSet(),
            stored.Select(r => (r.AccountId, r.ImportId!)).ToHashSet(),
            tombstones.Select(r => (r.AccountId, r.ImportId)).ToHashSet(),
            parents.ToHashSet(),
            tracked);
    }

    private bool Covers(Guid accountId) => _accounts is null || _accounts.Contains(accountId);

    /// <summary>False only when the database certainly holds no row with this import id on this account.</summary>
    public bool MayBeStored(Guid accountId, string importId) => !Covers(accountId) || _stored.Contains((accountId, importId));

    /// <summary>Whether a stored tombstone covers this import id on this account, or null when the account is not covered.</summary>
    public bool? StoredTombstone(Guid accountId, string importId) => Covers(accountId) ? _tombstones.Contains((accountId, importId)) : null;
}
