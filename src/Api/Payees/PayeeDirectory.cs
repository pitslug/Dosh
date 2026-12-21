using Budgeting.Api.Accounts;
using Budgeting.Api.Categories;
using Budgeting.Api.Data;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Payees;

/// <summary>A category used with a payee and how many of its rows and split lines use it; a null id is income (Unallocated).</summary>
public sealed record UsedCategory(Guid? CategoryId, int Count);

/// <summary>
/// A payee as the register's search returns it. <see cref="UsedCategories"/> is the register's Suggested list
/// (docs/SPEC.md 4.12): every category used with it in this budget, in the order of its <see cref="CategoryChoice"/>.
/// </summary>
public sealed record PayeeView(Guid Id, string Name, CategoryChoice CategoryChoice, IReadOnlyList<UsedCategory> UsedCategories);

/// <summary>
/// The one place that turns a name into a payee (docs/SPEC.md 4.12): hand entry, HTTP ingest, the importer and reading a
/// payee's suggested category by name all come here. A name is looked up once, in <see cref="PayeeName"/>, checking rows
/// added earlier in the same unit of work before the database, so one batch carrying the same new name twice makes one
/// payee. Two requests adding the same new name at once are settled by the unique index: the second save fails.
/// </summary>
public sealed class PayeeDirectory(AppDbContext db)
{
    /// <summary>
    /// Set for an import's apply only (by <see cref="TransactionWriter.Lookups"/>): the tracked rows indexed once, so a name
    /// added earlier in the apply is found without walking every tracked entity (SPEC 4.11, "Cost").
    /// </summary>
    internal TrackedRows? Tracked { get; set; }

    /// <summary>The payee that answers to this name, ignoring case and spacing, or null. Creates nothing.</summary>
    public async Task<Payee?> FindAsync(string name)
    {
        var keys = Payee.LookupKeys(name);
        if (keys[0].Length == 0) return null;
        foreach (var k in keys)
            if (LocalName(k) is { } local) return await PayeeOfAsync(local.PayeeId);
        // One query that tracks both the name row and its payee, so the next lookup of this name in the unit of work is
        // answered from memory: a batch of rows for one payee costs one query, not one per row. A stored key from before
        // cleaning (Payee.LegacyKey) answers only when the cleaned one does not.
        var found = await db.Set<PayeeName>()
            .Where(n => keys.Contains(n.NormalisedName))
            .Join(db.Set<Payee>(), n => n.PayeeId, p => p.Id, (n, p) => new { Name = n, Payee = p })
            .ToListAsync();
        return (found.FirstOrDefault(f => f.Name.NormalisedName == keys[0]) ?? found.FirstOrDefault())?.Payee;
    }

    /// <summary>
    /// Loads, in one query, the payees answering to any of <paramref name="names"/>, tracking each name row and its payee
    /// as <see cref="FindAsync"/> does, so a later <see cref="FindAsync"/> of one of them is answered from memory (the bank
    /// feed's pull, SPEC 4.18). Answers the payees found by normalised name; creates nothing.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, Payee>> PreloadAsync(IEnumerable<string> names, CancellationToken ct = default)
    {
        var lookups = names.Select(Payee.LookupKeys).Where(k => k[0].Length > 0).DistinctBy(k => string.Join('\n', k)).ToList();
        if (lookups.Count == 0) return new Dictionary<string, Payee>();
        var keys = lookups.SelectMany(k => k).Distinct().ToList();
        var found = await db.Set<PayeeName>()
            .Where(n => keys.Contains(n.NormalisedName))
            .Join(db.Set<Payee>(), n => n.PayeeId, p => p.Id, (n, p) => new { Name = n, Payee = p })
            .ToListAsync(ct);
        var byStored = new Dictionary<string, Payee>(StringComparer.Ordinal);
        foreach (var f in found) byStored[f.Name.NormalisedName] = f.Payee;
        // Answered by the name's key (Payee.Normalise), found under it or under the key it had before cleaning.
        var byName = new Dictionary<string, Payee>(StringComparer.Ordinal);
        foreach (var k in lookups)
            if (k.Select(byStored.GetValueOrDefault).FirstOrDefault(p => p is not null) is { } payee) byName.TryAdd(k[0], payee);
        return byName;
    }

    /// <summary>The payee that answers to this name, or a new one with it as its only name.</summary>
    public async Task<Payee> FindOrCreateAsync(string name)
    {
        var shown = Clean(name);
        return await FindAsync(shown) ?? Add(shown);
    }

    /// <summary>
    /// A new payee with this name, for the importer's "new" (SPEC 4.12): the plan saw no payee answering to it, so the
    /// database is not asked again. A payee added for the same name earlier in this unit of work is reused; if someone
    /// added the name meanwhile, the unique index refuses the save and nothing lands on a payee the owner did not see.
    /// </summary>
    /// <remarks>
    /// <paramref name="provisional"/> is set only by the bank feed (<c>IngestService.AddFedAsync</c>): a payee this call creates
    /// is then provisional (docs/SPEC.md 4.12, "Provisional payees"); one reused from earlier in the unit of work is left as it is.
    /// </remarks>
    public Payee CreateNew(string name, bool provisional = false)
    {
        var shown = Clean(name);
        var key = Payee.Normalise(shown);
        var added = Tracked is { } tracked
            ? tracked.NameAdded(key)
            : db.Set<PayeeName>().Local.FirstOrDefault(n => n.NormalisedName == key && db.Entry(n).State == EntityState.Added);
        if (added is not null)
            return db.Set<Payee>().Local.FindEntry(added.PayeeId)?.Entity
                ?? throw new InvalidOperationException("A payee name added in this unit of work has its payee tracked.");
        var created = Add(shown);
        created.IsProvisional = provisional;
        return created;
    }

    /// <summary>
    /// Payees any of whose names contain the query: those with a name that starts with it first, then the rest, each by name.
    /// A provisional payee is left out (SPEC 4.12), so the Payee box never suggests it. Each carries the categories used with it (<see cref="UsedCategoriesAsync"/>), read in one query for all of them.
    /// </summary>
    public async Task<List<PayeeView>> SearchAsync(string? query)
    {
        var key = Payee.Normalise(query ?? "");
        var names = await db.Set<PayeeName>().Where(n => n.NormalisedName.Contains(key)).ToListAsync();
        var ids = names.Select(n => n.PayeeId).Distinct().ToList();
        var payees = await db.Set<Payee>().Where(p => ids.Contains(p.Id) && !p.IsProvisional).ToListAsync();
        ids = payees.Select(p => p.Id).ToList();
        var used = await UsedCategoriesAsync(db, payees);
        var rank = names.GroupBy(n => n.PayeeId)
            .ToDictionary(g => g.Key, g => g.Any(n => n.NormalisedName.StartsWith(key, StringComparison.Ordinal)) ? 0 : 1);
        return payees
            .OrderBy(p => rank[p.Id])
            .ThenBy(p => Payee.Normalise(p.Name), StringComparer.Ordinal)
            .ThenBy(p => p.Id)
            .Select(p => new PayeeView(p.Id, p.Name, CategoryChoices.Effective(p.CategoryChoice), used.GetValueOrDefault(p.Id) ?? []))
            .ToList();
    }

    /// <summary>
    /// The Suggested list for each payee (docs/SPEC.md 4.12): every category its rows and split lines use, counted per
    /// category, income as a null id. A split's parent has no category of its own, so it is not counted; transfers carry no
    /// payee; starting balances are left out, as are hidden categories and a row whose assistant's mark shows and says it gave the category (docs/SPEC.md 4.42). Ordered by the payee's <see cref="CategoryChoice"/>:
    /// most used, the count first, then the most recently used, then by id; last used, by its latest row (its date, then the
    /// row made last, then the row's id), then by id. Sorted in memory, so every database orders alike. One grouped query for all
    /// the payees (none for none), and one more only when a last used payee has two categories last used on one day. The payee's
    /// category (<see cref="PayeeCategory"/>) reads the same list, so the register's fill and the rows a payee gives agree.
    /// </summary>
    internal static async Task<Dictionary<Guid, List<UsedCategory>>> UsedCategoriesAsync(AppDbContext db, IReadOnlyCollection<Payee> payees, CancellationToken ct = default)
    {
        if (payees.Count == 0) return [];
        var payeeIds = payees.Select(p => p.Id).Distinct().ToList();
        var hidden = db.Set<Category>().Where(c => c.IsHidden).Select(c => (Guid?)c.Id);
        // A category the AI assistant chose that nobody has checked teaches nothing (docs/SPEC.md 4.42): the rule is the mark's own.
        var notChecked = Assistant.AssistantMark.Showing(db).Where(m => m.GaveCategory).Select(m => m.TransactionId);
        var used = db.Set<Transaction>()
            .Where(t => t.PayeeId != null && payeeIds.Contains(t.PayeeId.Value) && !t.IsStartingBalance
                && (t.CategoryId != null || t.IsIncome) && !hidden.Contains(t.CategoryId) && !notChecked.Contains(t.Id));
        var rows = await used
            .GroupBy(t => new { PayeeId = t.PayeeId!.Value, t.CategoryId })
            .Select(g => new { g.Key.PayeeId, g.Key.CategoryId, Count = g.Count(), Last = g.Max(t => t.Date) })
            .ToListAsync(ct);
        var lastUsed = payees.Where(p => CategoryChoices.Effective(p.CategoryChoice) == CategoryChoice.LastUsed).Select(p => p.Id).ToHashSet();

        // A last used payee with two categories last used on one day: the row made last that day decides (then the row's id),
        // read for those payees and days only.
        var tied = rows.Where(r => lastUsed.Contains(r.PayeeId)).GroupBy(r => (r.PayeeId, r.Last)).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        var latestRow = new Dictionary<(Guid, Guid?), (DateTimeOffset CreatedAt, Guid Id)>();
        // Each category is judged by its rows on its own last day only (a payee may have several tied days).
        var lastDay = rows.ToDictionary(r => (r.PayeeId, r.CategoryId), r => r.Last);
        if (tied.Count > 0)
        {
            var tiedPayees = tied.Select(k => k.PayeeId).Distinct().ToList();
            var tiedDays = tied.Select(k => k.Last).Distinct().ToList();
            var candidates = await used.Where(t => tiedPayees.Contains(t.PayeeId!.Value) && tiedDays.Contains(t.Date))
                .Select(t => new { PayeeId = t.PayeeId!.Value, t.CategoryId, t.Date, t.CreatedAt, t.Id }).ToListAsync(ct);
            foreach (var c in candidates.Where(c => tied.Contains((c.PayeeId, c.Date)) && lastDay.GetValueOrDefault((c.PayeeId, c.CategoryId)) == c.Date))
            {
                var key = (c.PayeeId, c.CategoryId);
                // DateTimeOffset is compared in memory (sqlite cannot sort it in SQL).
                if (!latestRow.TryGetValue(key, out var best) || (c.CreatedAt, c.Id).CompareTo(best) > 0) latestRow[key] = (c.CreatedAt, c.Id);
            }
        }
        (DateTimeOffset, Guid) LatestOf(Guid payee, Guid? category) => latestRow.TryGetValue((payee, category), out var v) ? v : (DateTimeOffset.MinValue, Guid.Empty);

        return rows
            .GroupBy(r => r.PayeeId)
            .ToDictionary(g => g.Key, g => (lastUsed.Contains(g.Key)
                    ? g.OrderByDescending(r => r.Last).ThenByDescending(r => LatestOf(r.PayeeId, r.CategoryId)).ThenBy(r => r.CategoryId)
                    : g.OrderByDescending(r => r.Count).ThenByDescending(r => r.Last).ThenBy(r => r.CategoryId))
                .Select(r => new UsedCategory(r.CategoryId, r.Count))
                .ToList());
    }

    /// <summary>A name row tracked in this unit of work (added, or loaded and not being removed) with this normalised form.</summary>
    private PayeeName? LocalName(string key) =>
        db.Set<PayeeName>().Local.FirstOrDefault(n => n.NormalisedName == key && db.Entry(n).State != EntityState.Deleted);

    private async Task<Payee?> PayeeOfAsync(Guid id) =>
        db.Set<Payee>().Local.FirstOrDefault(p => p.Id == id) ?? await db.Set<Payee>().FindAsync(id);

    private Payee Add(string shown)
    {
        var payee = new Payee { Name = shown };
        db.Add(payee);
        db.Add(new PayeeName { PayeeId = payee.Id, Name = shown, NormalisedName = Payee.Normalise(shown) });
        return payee;
    }

    /// <summary>
    /// A name as it is stored, by entry, ingest, import and rename alike: trimmed, repeated spaces kept to one, within the
    /// name limit (checked against <paramref name="field"/>), control characters made spaces (<see cref="FieldLimits.Clean"/>).
    /// A name with nothing left is refused.
    /// </summary>
    internal static string Clean(string name, string field = "payeeName")
    {
        var cleaned = FieldLimits.Check(name.Trim(), FieldLimits.Name, field)!;
        var shown = string.Join(' ', cleaned.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return shown.Length == 0 ? throw Infrastructure.ApiProblem.BadInput($"{field} cannot be empty.") : shown;
    }
}
