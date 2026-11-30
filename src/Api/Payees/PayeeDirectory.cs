using Budgeting.Api.Accounts;
using Budgeting.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Payees;

public sealed record PayeeView(Guid Id, string Name, Guid? LastCategoryId);

/// <summary>
/// The one place that turns a name into a payee (docs/SPEC.md 4.12): hand entry, HTTP ingest, the importer and reading a
/// payee's suggested category by name all come here. A name is looked up once, in <see cref="PayeeName"/>, checking rows
/// added earlier in the same unit of work before the database, so one batch carrying the same new name twice makes one
/// payee. Two requests adding the same new name at once are settled by the unique index: the second save fails.
/// </summary>
public sealed class PayeeDirectory(AppDbContext db)
{
    /// <summary>The payee that answers to this name, ignoring case and spacing, or null. Creates nothing.</summary>
    public async Task<Payee?> FindAsync(string name)
    {
        var key = Payee.Normalise(name);
        if (key.Length == 0) return null;
        if (LocalName(key) is { } local) return await PayeeOfAsync(local.PayeeId);
        // One query that tracks both the name row and its payee, so the next lookup of this name in the unit of work is
        // answered from memory: a batch of rows for one payee costs one query, not one per row.
        var found = await db.Set<PayeeName>()
            .Where(n => n.NormalisedName == key)
            .Join(db.Set<Payee>(), n => n.PayeeId, p => p.Id, (n, p) => new { Name = n, Payee = p })
            .FirstOrDefaultAsync();
        return found?.Payee;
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
    public Payee CreateNew(string name)
    {
        var shown = Clean(name);
        var key = Payee.Normalise(shown);
        var added = db.Set<PayeeName>().Local.FirstOrDefault(n => n.NormalisedName == key && db.Entry(n).State == EntityState.Added);
        if (added is not null)
            return db.Set<Payee>().Local.First(p => p.Id == added.PayeeId);
        return Add(shown);
    }

    /// <summary>Payees any of whose names contain the query: those with a name that starts with it first, then the rest, each by name.</summary>
    public async Task<List<PayeeView>> SearchAsync(string? query)
    {
        var key = Payee.Normalise(query ?? "");
        var names = await db.Set<PayeeName>().Where(n => n.NormalisedName.Contains(key)).ToListAsync();
        var ids = names.Select(n => n.PayeeId).Distinct().ToList();
        var payees = await db.Set<Payee>().Where(p => ids.Contains(p.Id)).ToListAsync();
        var rank = names.GroupBy(n => n.PayeeId)
            .ToDictionary(g => g.Key, g => g.Any(n => n.NormalisedName.StartsWith(key, StringComparison.Ordinal)) ? 0 : 1);
        return payees
            .OrderBy(p => rank[p.Id])
            .ThenBy(p => Payee.Normalise(p.Name), StringComparer.Ordinal)
            .ThenBy(p => p.Id)
            .Select(p => new PayeeView(p.Id, p.Name, p.LastCategoryId))
            .ToList();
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
    /// name limit (checked against <paramref name="field"/>).
    /// </summary>
    internal static string Clean(string name, string field = "payeeName")
    {
        FieldLimits.Check(name.Trim(), FieldLimits.Name, field);
        return string.Join(' ', name.Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }
}
