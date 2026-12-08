using Budgeting.Api.Accounts;
using Budgeting.Api.Categories;
using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Payees;

public sealed record PayeeOtherName(Guid Id, string Name);

/// <summary>
/// A payee as Budget settings shows it: <see cref="TransactionCount"/> counts a split once and its lines not at all.
/// <see cref="Unused"/> is the rule delete goes by (<see cref="PayeeService"/>): no row of any kind names the payee.
/// </summary>
public sealed record PayeeDetail(Guid Id, string Name, Guid? LastCategoryId, int TransactionCount, bool Unused, IReadOnlyList<PayeeOtherName> OtherNames);

/// <summary>What Delete unused removed: how many payees.</summary>
public sealed record DeleteUnusedResult(int DeletedCount);

/// <summary>Delete unused (docs/SPEC.md 4.12): <c>expectedCount</c> is the number of unused payees the list showed.</summary>
public sealed record DeleteUnusedInput(int? ExpectedCount);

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
        // A provisional payee (SPEC 4.12) is not listed: the Payees window never offers it.
        var payees = await db.Set<Payee>().AsNoTracking().Where(p => !p.IsProvisional).ToListAsync();
        var names = (await db.Set<PayeeName>().AsNoTracking().ToListAsync()).ToLookup(n => n.PayeeId);
        var counts = await CountsAsync(null);
        var unused = (await Unused().Select(p => p.Id).ToListAsync()).ToHashSet();
        return payees
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.Name, StringComparer.Ordinal)
            .ThenBy(p => p.Id)
            .Select(p => Detail(p, names[p.Id], counts.GetValueOrDefault(p.Id), unused.Contains(p.Id)))
            .ToList();
    }

    public async Task<PayeeDetail> UpdateAsync(Guid id, PatchBody<PatchPayeeInput> patch)
    {
        var payee = await FindAsync(id);
        var input = patch.Value;
        // A Payees-window operation on a payee is a person naming it (SPEC 4.12).
        ProvisionalPayees.Confirm(payee);
        if (patch.Has("name")) await RenameAsync(payee, input.Name);
        if (patch.Has("lastCategoryId"))
            payee.LastCategoryId = input.LastCategoryId is Guid categoryId ? (await CategoryRules.RequireLeafAsync(db, categoryId)).Id : null;
        await db.SaveChangesAsync();
        return await DetailAsync(payee);
    }

    /// <summary>
    /// Moves every transaction and split line, and every name, of one payee to another and deletes the first, in one save.
    /// The second keeps its own name, and its suggested category unless it has none. There is no matching to run (docs/SPEC.md 4.15).
    /// </summary>
    public async Task<PayeeDetail> MergeAsync(Guid id, MergePayeeInput input)
    {
        var first = await FindAsync(id);
        var intoId = input.IntoId ?? throw ApiProblem.BadInput("intoId is required: the payee to merge this one into.");
        if (intoId == id) throw ApiProblem.BadInput("A payee cannot be merged into itself. Choose another payee.");
        var into = await FindAsync(intoId);

        await MergeIntoAsync(first, into);
        await db.SaveChangesAsync();
        return await DetailAsync(into);
    }

    /// <summary>
    /// The merge's work, for <see cref="MergeAsync"/> and for a rename onto a provisional payee's name: every row and name of
    /// <paramref name="first"/> moves to <paramref name="into"/>, which keeps its suggested category unless it has none, and
    /// <paramref name="first"/> is removed. Both tokens rise. Changes the unit of work only; the caller saves once.
    /// </summary>
    private async Task MergeIntoAsync(Payee first, Payee into)
    {
        await writer.MovePayeeAsync(first.Id, into.Id);
        foreach (var name in await db.Set<PayeeName>().Where(n => n.PayeeId == first.Id).ToListAsync()) name.PayeeId = into.Id;
        into.LastCategoryId ??= first.LastCategoryId;
        // The payee merged into is named by a person (SPEC 4.12).
        ProvisionalPayees.Confirm(into);
        first.Revision++;
        into.Revision++;
        // The moved rows and names must point at the second payee before the first is removed, or its cascade takes them.
        db.ChangeTracker.DetectChanges();
        db.Remove(first);
    }

    /// <summary>Deletes a payee nothing uses, with its names.</summary>
    public async Task DeleteAsync(Guid id)
    {
        var payee = await FindAsync(id);
        if (!await Unused().AnyAsync(p => p.Id == id))
            throw ApiProblem.Conflict($"{payee.Name} is used by transactions, so it cannot be deleted. Merge it into another payee instead.");
        await RemoveAsync([payee]);
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Deletes every payee nothing uses, with their names, in one save, by the rule the single delete uses, leaving out provisional
    /// payees (SPEC 4.12), which are never listed and never deleted automatically, so undo can always point a row back at one. A row that
    /// names one of them meanwhile makes the save fail on the Restrict foreign key, and a rename or merge of one on its
    /// <see cref="Payee.Revision"/>: either way a 409 and nothing is deleted. The person was asked about the list's count, so a
    /// different number unused now (a row deleted on another device meanwhile) is refused before anything is deleted.
    /// </summary>
    public async Task<DeleteUnusedResult> DeleteUnusedAsync(DeleteUnusedInput? input)
    {
        var expected = input?.ExpectedCount ?? throw ApiProblem.BadInput("Send the number of unused payees the list showed (expectedCount).");
        var payees = await Unused().Where(p => !p.IsProvisional).ToListAsync();
        if (payees.Count != expected)
            throw ApiProblem.Conflict(
                $"The unused payees changed since the list was read: {payees.Count} are unused now, not {expected}. Nothing was deleted; check the list and try again.",
                UnusedCountChangedCode);
        if (payees.Count > 0)
        {
            await RemoveAsync(payees);
            await db.SaveChangesAsync();
        }
        return new DeleteUnusedResult(payees.Count);
    }

    public const string UnusedCountChangedCode = "unused_count_changed";

    /// <summary>Marks payees and their names deleted, raising each payee's token; the caller saves once.</summary>
    private async Task RemoveAsync(List<Payee> payees)
    {
        var ids = payees.Select(p => p.Id).ToList();
        db.RemoveRange(await db.Set<PayeeName>().Where(n => ids.Contains(n.PayeeId)).ToListAsync());
        foreach (var payee in payees)
        {
            payee.Revision++;
            db.Remove(payee);
        }
    }

    /// <summary>The one rule for "nothing uses this payee": no transaction row names it (top-level, split line, any state or account).</summary>
    private IQueryable<Payee> Unused() => db.Set<Payee>().Where(p => !db.Set<Transaction>().Any(t => t.PayeeId == p.Id));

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
    /// answers to becomes the shown one; another payee's name is refused, unless that payee is provisional, which is then merged
    /// into this one first (its rows and names move, it is removed), in the same save; otherwise the new name is added. The old
    /// name stays as an other name and no transaction changes but a merged payee's.
    /// </summary>
    private async Task RenameAsync(Payee payee, string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) throw ApiProblem.BadInput("name cannot be empty.");
        var shown = PayeeDirectory.Clean(name, "name");
        if (shown == payee.Name) return;

        var key = Payee.Normalise(shown);
        // The unique index means at most one payee answers to the name: this one, another, or none.
        var row = await db.Set<PayeeName>().FirstOrDefaultAsync(n => n.NormalisedName == key);
        var merged = row is not null && row.PayeeId != payee.Id;
        if (merged)
        {
            var holder = await db.Set<Payee>().FindAsync(row!.PayeeId);
            if (holder is not { IsProvisional: true })
                throw ApiProblem.Conflict($"Another payee already answers to {shown}. Merge this payee into it instead.");
            await MergeIntoAsync(holder, payee);
        }
        if (row is not null) row.Name = shown;
        else db.Add(new PayeeName { PayeeId = payee.Id, Name = shown, NormalisedName = key });

        payee.Name = shown;
        // A merge just above has raised it already: once per write.
        if (!merged) payee.Revision++;
    }

    private async Task<Payee> FindAsync(Guid id) =>
        await db.Set<Payee>().FindAsync(id) ?? throw ApiProblem.NotFound($"There is no payee with id {id}.");

    private async Task<PayeeDetail> DetailAsync(Payee payee)
    {
        var names = db.Set<PayeeName>().Local.Where(n => n.PayeeId == payee.Id && db.Entry(n).State != EntityState.Deleted).ToList();
        var stored = await db.Set<PayeeName>().AsNoTracking().Where(n => n.PayeeId == payee.Id).ToListAsync();
        var all = names.Concat(stored.Where(s => names.All(n => n.Id != s.Id))).ToList();
        return Detail(payee, all, (await CountsAsync(payee.Id)).GetValueOrDefault(payee.Id), await Unused().AnyAsync(p => p.Id == payee.Id));
    }

    /// <summary>Transactions per payee, counting rows that are not split lines: a split counts once.</summary>
    private async Task<Dictionary<Guid, int>> CountsAsync(Guid? payeeId) =>
        await db.Set<Transaction>()
            .Where(t => t.SplitParentId == null && t.PayeeId != null && (payeeId == null || t.PayeeId == payeeId))
            .GroupBy(t => t.PayeeId!.Value)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Key, g => g.Count);

    private static PayeeDetail Detail(Payee payee, IEnumerable<PayeeName> names, int count, bool unused)
    {
        var own = Payee.Normalise(payee.Name);
        var others = names
            .Where(n => n.NormalisedName != own)
            .OrderBy(n => n.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(n => n.Id)
            .Select(n => new PayeeOtherName(n.Id, n.Name))
            .ToList();
        return new PayeeDetail(payee.Id, payee.Name, payee.LastCategoryId, count, unused, others);
    }
}
