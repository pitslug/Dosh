using Budgeting.Api.Data;
using Budgeting.Api.Payees;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace Budgeting.Api.Transactions;

/// <summary>
/// The rows an import's apply has tracked, indexed once so that finding a row by import id, a transfer's legs, a split's
/// lines, a tombstone or a payee name added in the unit of work never walks every tracked entity (SPEC 4.11, "Cost"):
/// with change detection manual, a walk over <c>DbSet.Local</c> per written row was what kept the apply quadratic.
/// <para>
/// Built from one walk over the tracker when the apply's rows begin, then kept by the tracker's own <c>Tracked</c> event (a
/// row added or loaded by a query) and by <see cref="Paired"/> (the one place an apply gives rows a transfer pair id after
/// adding them). An entry is a candidate only: every lookup filters on the row's current values and leaves out rows being
/// removed, so a row whose pair id or account changed, or that was removed, is never answered for its old values. The
/// import id, split parent, tombstone key and normalised name are set when a row is made and never change.
/// </para>
/// <para>
/// It also remembers which transfer pairs and split parents are wholly loaded: every stored leg or line of them is tracked.
/// Those are found here without asking the database again; any other is loaded once by the caller and then marked.
/// </para>
/// </summary>
internal sealed class TrackedRows : IDisposable
{
    private readonly AppDbContext _db;
    private readonly Dictionary<string, List<Transaction>> _byImportId = new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, List<Transaction>> _byPair = [];
    private readonly Dictionary<Guid, List<Transaction>> _byParent = [];
    private readonly Dictionary<(Guid AccountId, string ImportId), List<ImportTombstone>> _tombstones = [];
    private readonly Dictionary<string, List<PayeeName>> _names = new(StringComparer.Ordinal);
    private readonly HashSet<Guid> _pairsLoaded = [];
    private readonly HashSet<Guid> _parentsLoaded = [];

    private TrackedRows(AppDbContext db, List<Transaction> rows)
    {
        _db = db;
        foreach (var entry in db.ChangeTracker.Entries())
        {
            Note(entry.Entity);
            if (entry.Entity is Transaction t) rows.Add(t);
        }
        db.ChangeTracker.Tracked += OnTracked;
    }

    /// <summary>
    /// Indexes what the context tracks now and keeps the index as rows are tracked. On an empty budget (a first import, proved
    /// by the target check) every stored row was saved from this unit of work and is tracked, so every pair and split is
    /// wholly loaded; otherwise every leg of a tracked row's transfer and every line of a tracked split is loaded here, in
    /// two queries, so the rows the plan holds are never asked about again.
    /// </summary>
    public static async Task<TrackedRows> StartAsync(AppDbContext db, bool emptyBudget, CancellationToken ct)
    {
        var rows = new List<Transaction>();
        var tracked = new TrackedRows(db, rows);
        try
        {
            var pairIds = rows.Where(r => r.TransferPairId is not null).Select(r => r.TransferPairId!.Value).Distinct().ToList();
            var parentIds = rows.Where(r => r.SplitParentId is null).Select(r => r.Id).ToList();
            if (!emptyBudget)
            {
                if (pairIds.Count > 0)
                    await db.Set<Transaction>().Where(t => t.TransferPairId != null && pairIds.Contains(t.TransferPairId.Value)).LoadAsync(ct);
                if (parentIds.Count > 0)
                    await db.Set<Transaction>().Where(t => t.SplitParentId != null && parentIds.Contains(t.SplitParentId.Value)).LoadAsync(ct);
            }
            tracked._pairsLoaded.UnionWith(pairIds);
            tracked._parentsLoaded.UnionWith(parentIds);
            return tracked;
        }
        catch
        {
            tracked.Dispose();
            throw;
        }
    }

    public void Dispose() => _db.ChangeTracker.Tracked -= OnTracked;

    private void OnTracked(object? sender, EntityTrackedEventArgs e)
    {
        Note(e.Entry.Entity);
        // A row this unit of work adds has no stored lines, and its pair id (if any) is not yet set.
        if (!e.FromQuery && e.Entry.State == EntityState.Added && e.Entry.Entity is Transaction added) _parentsLoaded.Add(added.Id);
    }

    private void Note(object entity)
    {
        switch (entity)
        {
            case Transaction t:
                if (t.ImportId is string importId) Add(_byImportId, importId, t);
                if (t.TransferPairId is Guid pair) Add(_byPair, pair, t);
                if (t.SplitParentId is Guid parent) Add(_byParent, parent, t);
                break;
            case ImportTombstone tombstone:
                Add(_tombstones, (tombstone.AccountId, tombstone.ImportId), tombstone);
                break;
            case PayeeName name:
                Add(_names, name.NormalisedName, name);
                break;
        }
    }

    private static void Add<TKey, TValue>(Dictionary<TKey, List<TValue>> index, TKey key, TValue value) where TKey : notnull where TValue : class
    {
        if (!index.TryGetValue(key, out var list)) index[key] = list = [];
        if (!list.Any(v => ReferenceEquals(v, value))) list.Add(value);
    }

    /// <summary>
    /// Tracked and not being removed, as <c>DbSet.Local</c> counts it: a stored row being removed is Deleted, and a row added
    /// in this unit of work and then removed is no longer tracked at all (Detached).
    /// </summary>
    private bool Current(object entity) => _db.Entry(entity).State is not (EntityState.Deleted or EntityState.Detached);

    /// <summary>
    /// Records that <paramref name="row"/> and <paramref name="leg"/> now carry the row's pair id. <paramref name="fresh"/>: the
    /// id was just made, so no stored row carries it.
    /// </summary>
    public void Paired(Transaction row, Transaction leg, bool fresh)
    {
        var pair = row.TransferPairId ?? throw new InvalidOperationException("A pair is recorded after its id is set.");
        Add(_byPair, pair, row);
        Add(_byPair, pair, leg);
        if (fresh) _pairsLoaded.Add(pair);
    }

    /// <summary>The tracked row on this account with this import id that is not being removed, or null.</summary>
    public Transaction? Imported(Guid accountId, string importId) =>
        _byImportId.TryGetValue(importId, out var rows)
            ? rows.FirstOrDefault(t => t.AccountId == accountId && t.ImportId == importId && Current(t))
            : null;

    /// <summary>
    /// The tracked rows that now carry this pair id and are not being removed, as a list made now: the index grows while a
    /// caller works through the answer (a row it adds or loads is tracked), so a lazy answer could fail mid-walk.
    /// </summary>
    public List<Transaction> Legs(Guid pairId) =>
        _byPair.TryGetValue(pairId, out var rows) ? rows.Where(t => t.TransferPairId == pairId && Current(t)).ToList() : [];

    /// <summary>The tracked lines of this split that are not being removed, as a list made now (see <see cref="Legs"/>).</summary>
    public List<Transaction> Lines(Guid parentId) =>
        _byParent.TryGetValue(parentId, out var rows) ? rows.Where(t => t.SplitParentId == parentId && Current(t)).ToList() : [];

    /// <summary>Whether this unit of work adds a tombstone for this import id on this account.</summary>
    public bool TombstoneAdded(Guid accountId, string importId) =>
        _tombstones.TryGetValue((accountId, importId), out var found) && found.Any(t => _db.Entry(t).State == EntityState.Added);

    /// <summary>A payee name with this normalised form that this unit of work adds, or null.</summary>
    public PayeeName? NameAdded(string normalisedName) =>
        _names.TryGetValue(normalisedName, out var found) ? found.FirstOrDefault(n => _db.Entry(n).State == EntityState.Added) : null;

    /// <summary>Whether every stored leg of this pair is tracked.</summary>
    public bool PairLoaded(Guid pairId) => _pairsLoaded.Contains(pairId);

    /// <summary>Whether every stored line of this split is tracked.</summary>
    public bool LinesLoaded(Guid parentId) => _parentsLoaded.Contains(parentId);

    public void MarkPairLoaded(Guid pairId) => _pairsLoaded.Add(pairId);

    public void MarkLinesLoaded(Guid parentId) => _parentsLoaded.Add(parentId);
}
