using Budgeting.Api.Accounts;
using Budgeting.Api.Categories;
using Budgeting.Api.Data;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Payees;

public sealed record PayeeOtherName(Guid Id, string Name);

/// <summary>A payee as Budget settings shows it: <see cref="TransactionCount"/> counts a split once and its lines not at all.</summary>
public sealed record PayeeDetail(Guid Id, string Name, Guid? LastCategoryId, int TransactionCount, IReadOnlyList<PayeeOtherName> OtherNames);

public sealed record PatchPayeeInput(string? Name, Guid? LastCategoryId);

public sealed record MergePayeeInput(Guid? IntoId);

/// <summary>
/// Managing payees (docs/SPEC.md 4.12): rename, merge, delete, the suggested category and other names. Every write ends in
/// one SaveChanges. A rename, a merge (both payees) and a delete increase <see cref="Payee.Revision"/>, so they clash with
/// each other and with any write that carries the payee's token; nothing else moves it.
/// </summary>
public sealed class PayeeService(AppDbContext db, TransactionWriter writer)
{
    public async Task<List<PayeeDetail>> AllAsync()
    {
        var payees = await db.Set<Payee>().AsNoTracking().ToListAsync();
        var names = (await db.Set<PayeeName>().AsNoTracking().ToListAsync()).ToLookup(n => n.PayeeId);
        var counts = await CountsAsync(null);
        return payees
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.Name, StringComparer.Ordinal)
            .ThenBy(p => p.Id)
            .Select(p => Detail(p, names[p.Id], counts.GetValueOrDefault(p.Id)))
            .ToList();
    }

    public async Task<PayeeDetail> UpdateAsync(Guid id, PatchBody<PatchPayeeInput> patch)
    {
        var payee = await FindAsync(id);
        var input = patch.Value;
        if (patch.Has("name")) await RenameAsync(payee, input.Name);
        if (patch.Has("lastCategoryId"))
            payee.LastCategoryId = input.LastCategoryId is Guid categoryId ? (await CategoryRules.RequireLeafAsync(db, categoryId)).Id : null;
        await db.SaveChangesAsync();
        return await DetailAsync(payee);
    }

    /// <summary>
    /// Moves every transaction and split line, and every name, of one payee to another and deletes the first, in one save.
    /// The second keeps its own name, and its suggested category unless it has none. Never runs bill and pay matching.
    /// </summary>
    public async Task<PayeeDetail> MergeAsync(Guid id, MergePayeeInput input)
    {
        var first = await FindAsync(id);
        var intoId = input.IntoId ?? throw ApiProblem.BadInput("intoId is required: the payee to merge this one into.");
        if (intoId == id) throw ApiProblem.BadInput("A payee cannot be merged into itself. Choose another payee.");
        var into = await FindAsync(intoId);

        await writer.MovePayeeAsync(first.Id, into.Id);
        foreach (var name in await db.Set<PayeeName>().Where(n => n.PayeeId == first.Id).ToListAsync()) name.PayeeId = into.Id;
        into.LastCategoryId ??= first.LastCategoryId;
        first.Revision++;
        into.Revision++;
        // The moved rows and names must point at the second payee before the first is removed, or its cascade takes them.
        db.ChangeTracker.DetectChanges();
        db.Remove(first);
        await db.SaveChangesAsync();
        return await DetailAsync(into);
    }

    /// <summary>Deletes a payee nothing uses, with its names.</summary>
    public async Task DeleteAsync(Guid id)
    {
        var payee = await FindAsync(id);
        if (await db.Set<Transaction>().AnyAsync(t => t.PayeeId == id))
            throw ApiProblem.Conflict($"{payee.Name} is used by transactions, so it cannot be deleted. Merge it into another payee instead.");
        db.RemoveRange(await db.Set<PayeeName>().Where(n => n.PayeeId == id).ToListAsync());
        payee.Revision++;
        db.Remove(payee);
        await db.SaveChangesAsync();
    }

    /// <summary>Removes one of a payee's other names, so a later row arriving with it makes a new payee. Its own name stays.</summary>
    public async Task<PayeeDetail> RemoveNameAsync(Guid id, Guid nameId)
    {
        var payee = await FindAsync(id);
        var name = await db.Set<PayeeName>().FirstOrDefaultAsync(n => n.Id == nameId && n.PayeeId == id)
            ?? throw ApiProblem.NotFound($"There is no name with id {nameId} on this payee.");
        if (name.NormalisedName == Payee.Normalise(payee.Name))
            throw ApiProblem.Conflict($"{name.Name} is the payee's own name, so it cannot be removed. Rename the payee first.");
        db.Remove(name);
        // Carries the payee's token unchanged: a merge, rename or delete of the payee meanwhile makes this save fail.
        db.Entry(payee).Property(p => p.Revision).IsModified = true;
        await db.SaveChangesAsync();
        return await DetailAsync(payee);
    }

    /// <summary>
    /// SPEC 4.12, "Rename": a change of case or spacing changes only the shown name and its row; a name this payee already
    /// answers to becomes the shown one; another payee's name is refused; otherwise the new name is added. The old name stays
    /// as an other name and no transaction changes.
    /// </summary>
    private async Task RenameAsync(Payee payee, string? name)
    {
        var shown = name?.Trim();
        if (string.IsNullOrEmpty(shown)) throw ApiProblem.BadInput("name cannot be empty.");
        FieldLimits.Check(shown, FieldLimits.Name, "name");
        if (shown == payee.Name) return;

        var key = Payee.Normalise(shown);
        var names = await db.Set<PayeeName>().Where(n => n.PayeeId == payee.Id).ToListAsync();
        var row = names.FirstOrDefault(n => n.NormalisedName == key);
        if (row is not null) row.Name = shown;
        else if (await db.Set<PayeeName>().AnyAsync(n => n.NormalisedName == key))
            throw ApiProblem.Conflict($"Another payee already answers to {shown}. Merge this payee into it instead.");
        else db.Add(new PayeeName { PayeeId = payee.Id, Name = shown, NormalisedName = key });

        payee.Name = shown;
        payee.Revision++;
    }

    private async Task<Payee> FindAsync(Guid id) =>
        await db.Set<Payee>().FindAsync(id) ?? throw ApiProblem.NotFound($"There is no payee with id {id}.");

    private async Task<PayeeDetail> DetailAsync(Payee payee)
    {
        var names = db.Set<PayeeName>().Local.Where(n => n.PayeeId == payee.Id && db.Entry(n).State != EntityState.Deleted).ToList();
        var stored = await db.Set<PayeeName>().AsNoTracking().Where(n => n.PayeeId == payee.Id).ToListAsync();
        var all = names.Concat(stored.Where(s => names.All(n => n.Id != s.Id))).ToList();
        return Detail(payee, all, (await CountsAsync(payee.Id)).GetValueOrDefault(payee.Id));
    }

    /// <summary>Transactions per payee, counting rows that are not split lines: a split counts once.</summary>
    private async Task<Dictionary<Guid, int>> CountsAsync(Guid? payeeId) =>
        await db.Set<Transaction>()
            .Where(t => t.SplitParentId == null && t.PayeeId != null && (payeeId == null || t.PayeeId == payeeId))
            .GroupBy(t => t.PayeeId!.Value)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Key, g => g.Count);

    private static PayeeDetail Detail(Payee payee, IEnumerable<PayeeName> names, int count)
    {
        var own = Payee.Normalise(payee.Name);
        var others = names
            .Where(n => n.NormalisedName != own)
            .OrderBy(n => n.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(n => n.Id)
            .Select(n => new PayeeOtherName(n.Id, n.Name))
            .ToList();
        return new PayeeDetail(payee.Id, payee.Name, payee.LastCategoryId, count, others);
    }
}
