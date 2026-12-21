using Budgeting.Api.Accounts;
using Budgeting.Api.BankFeed;
using Budgeting.Api.Budget;
using Budgeting.Api.Categories;
using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
using Budgeting.Api.Payees;
using Budgeting.Api.Transactions;
using Budgeting.Engine;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Undo;

/// <summary>
/// The logic of <c>POST /undo-steps/{id}/undo</c> and <c>/redo</c> (docs/SPEC.md 4.14). For undo the target is the step's
/// before images and the expected present its after images; redo is the reverse. Nothing that differs from what the step
/// expects is ever overwritten: staleness is judged on content, never on revisions. A register step is one save (inside
/// the serialisable transaction when it holds allocations its write moved with a category change); an allocation step runs inside
/// <see cref="BudgetService"/>'s serialisable transaction. An undo or redo records no new step.
/// </summary>
public sealed class UndoService(AppDbContext db, UndoJournal journal, BudgetService budget, AllocationLog log)
{
    public const string GoneCode = "undo_step_gone";
    public const string StaleCode = "undo_stale";
    public const string RefusedCode = "undo_refused";

    public Task<UndoAnswer> UndoAsync(string id) => RunAsync(id, undo: true);

    public Task<UndoAnswer> RedoAsync(string id) => RunAsync(id, undo: false);

    /// <summary>One body for every step that cannot be reached: unknown, another person's, pruned, too old, another format.</summary>
    private static ApiProblem Gone() => ApiProblem.NotFound("This can no longer be undone.", GoneCode);

    private static string Verb(bool undo) => undo ? "undone" : "redone";

    private static ApiProblem Stale(bool undo) => ApiProblem.Conflict($"This was changed afterwards, so it cannot be {Verb(undo)}.", StaleCode);

    private static ApiProblem Refused(bool undo, string reason) =>
        ApiProblem.Conflict($"This cannot be {Verb(undo)}: {reason}", RefusedCode);

    private const string SomethingDeleted = "something it used has since been deleted.";

    /// <summary>
    /// The words an undo or redo gives for a shape refusal: the rule's own words, except that a missing account or category,
    /// whose words name an id, is the fixed "something it used has since been deleted.", so no id reaches the detail.
    /// </summary>
    public static string ReasonFor(ShapeRefusal refusal) => refusal.Rule switch
    {
        ShapeRule.AccountNotFound or ShapeRule.TransferAccountNotFound or ShapeRule.CategoryNotFound => SomethingDeleted,
        _ => refusal.Detail,
    };

    private async Task<UndoAnswer> RunAsync(string idText, bool undo)
    {
        if (!Guid.TryParse(idText, out var id)) throw Gone();
        var step = await journal.FindAsync(id) ?? throw Gone();
        if (step.Kind == UndoKind.Allocation) return await budget.InAllocationTransactionAsync(() => AllocationAsync(step, undo));
        // A register step holding the allocations its write moved with a category change runs, as that write did, in the
        // serialisable transaction of every allocation write; any other register step is one plain save.
        return journal.Read(step).Allocations.Count > 0
            ? await budget.InAllocationTransactionAsync(() => RegisterAsync(step, undo))
            : await RegisterAsync(step, undo);
    }

    // ---- Register steps ----

    private async Task<UndoAnswer> RegisterAsync(UndoStep step, bool undo)
    {
        var rows = journal.Read(step);
        TransactionImage? Target(TransactionEntry e) => undo ? e.Before : e.After;
        TransactionImage? Expected(TransactionEntry e) => undo ? e.After : e.Before;
        if (step.IsUndone == undo) return Answer(step, rows, undo);

        // 2. The present: every row the step names, and every row that now belongs to one of its whole transactions.
        var ids = rows.Transactions.Select(e => e.Id).ToList();
        var images = rows.Transactions.SelectMany(e => new[] { e.Before, e.After }).OfType<TransactionImage>().ToList();
        var tops = images.Where(i => i.SplitParentId is null).Select(i => i.Id).Distinct().ToList();
        var pairs = images.Select(i => i.TransferPairId).OfType<Guid>().Distinct().ToList();
        var present = (await db.Set<Transaction>()
            .Where(t => ids.Contains(t.Id)
                || (t.SplitParentId != null && tops.Contains(t.SplitParentId.Value))
                || (t.TransferPairId != null && pairs.Contains(t.TransferPairId.Value)))
            .ToListAsync()).ToDictionary(t => t.Id);
        var tombstoneIds = rows.Tombstones.Select(t => t.Id).ToList();
        var tombstones = (await db.Set<ImportTombstone>().Where(t => tombstoneIds.Contains(t.Id)).ToListAsync()).ToDictionary(t => t.Id);
        var reconciliationIds = rows.Reconciliations.Select(r => r.Id).ToList();
        var reconciliations = (await db.Set<Reconciliation>().Where(r => reconciliationIds.Contains(r.Id)).ToListAsync()).ToDictionary(r => r.Id);
        var ruleIds = rows.PayeeRules.Select(r => r.Id).ToList();
        var payeeRules = (await db.Set<PayeeRule>().Where(r => ruleIds.Contains(r.Id)).ToListAsync()).ToDictionary(r => r.Id);
        var payeeIds = rows.PayeePayments.Select(p => p.PayeeId).ToList();
        var payingPayees = (await db.Set<Payee>().Where(p => payeeIds.Contains(p.Id)).ToListAsync()).ToDictionary(p => p.Id);
        var matchIds = rows.BankMatches.Select(m => m.Id).ToList();
        var bankMatches = (await db.Set<BankMatch>().Where(m => matchIds.Contains(m.Id)).ToListAsync()).ToDictionary(m => m.Id);

        // 4. A step holding a reconciliation runs only while its account has no later one, and raises the account's token.
        await HoldReconciledAccountsAsync(rows, undo);

        // The present must be exactly what the step expects.
        foreach (var e in rows.Transactions)
        {
            var expected = Expected(e);
            present.TryGetValue(e.Id, out var row);
            if (expected is null ? row is not null
                : row is null || (e.Context ? !expected.SameTies(TransactionImage.From(row)) : expected != TransactionImage.From(row)))
                throw Stale(undo);
        }
        if (present.Keys.Except(ids).Any()) throw Stale(undo);
        foreach (var e in rows.Tombstones)
        {
            var expected = undo ? e.After : e.Before;
            tombstones.TryGetValue(e.Id, out var stored);
            if (expected != (stored is null ? null : TombstoneImage.From(stored))) throw Stale(undo);
        }
        foreach (var e in rows.Reconciliations)
        {
            var expected = undo ? e.After : e.Before;
            reconciliations.TryGetValue(e.Id, out var stored);
            if (expected != (stored is null ? null : ReconciliationImage.From(stored))) throw Stale(undo);
        }

        foreach (var e in rows.PayeeRules)
        {
            var expected = undo ? e.After : e.Before;
            payeeRules.TryGetValue(e.Id, out var stored);
            if (expected != (stored is null ? null : PayeeRuleImage.From(stored))) throw Stale(undo);
        }
        foreach (var e in rows.PayeePayments)
        {
            if (!payingPayees.TryGetValue(e.PayeeId, out var stored)) throw Refused(undo, SomethingDeleted);
            if (stored.PaymentAccountId != (undo ? e.After : e.Before)) throw Stale(undo);
        }
        await RequirePayeeRulesCanBeWrittenAsync(rows, payeeRules, undo);
        foreach (var e in rows.BankMatches)
        {
            var expected = undo ? e.After : e.Before;
            bankMatches.TryGetValue(e.Id, out var stored);
            if (expected != (stored is null ? null : BankMatchImage.From(stored))) throw Stale(undo);
        }

        // The allocations the write moved with its rows, if any: each as the step expects it, in a leaf that still exists.
        var allocations = await PresentAllocationsAsync(rows, undo);

        var written = rows.Transactions.Where(e => !e.Context).ToList();
        await RequireOpenAccountsAsync(written, undo);
        var target = TargetRows(rows, present, undo);
        var linesByParent = target.Values.Where(t => t.SplitParentId is not null).ToLookup(t => t.SplitParentId!.Value);
        await RequireValidTargetAsync(written, target, linesByParent, present, undo);

        // 7. Every field. Rows the step changes, or relies on, are written with the revision just read: a context row (a
        // transfer's other leg the step left alone) is held unchanged at it, so a change to it before the save fails the save.
        foreach (var e in rows.Transactions.Where(e => e.Context)) Revisions.HoldUnchanged(db, present[e.Id], present[e.Id].Revision);
        var removedRevisions = new Dictionary<Guid, int>();
        foreach (var e in written)
        {
            var image = Target(e);
            present.TryGetValue(e.Id, out var row);
            if (image is null)
            {
                removedRevisions[e.Id] = row!.Revision;
                db.Remove(row);
                continue;
            }
            if (row is null)
            {
                row = new Transaction { Id = image.Id };
                image.WriteFieldsTo(row);
                db.Add(row);
                db.RestoredRevisions[row.Id] = (undo ? e.BeforeRevision : e.AfterRevision) ?? -1;
                continue;
            }
            image.WriteFieldsTo(row);
            db.Entry(row).Property(r => r.Revision).IsModified = true;
        }
        foreach (var e in rows.Tombstones)
        {
            var image = undo ? e.Before : e.After;
            tombstones.TryGetValue(e.Id, out var stored);
            if (image is null && stored is not null) db.Remove(stored);
            else if (image is not null && stored is null) db.Add(new ImportTombstone { Id = image.Id, AccountId = image.AccountId, ImportId = image.ImportId });
        }
        foreach (var e in rows.Reconciliations)
        {
            var image = undo ? e.Before : e.After;
            reconciliations.TryGetValue(e.Id, out var stored);
            if (image is null && stored is not null) db.Remove(stored);
            else if (image is not null && stored is null)
                db.Add(new Reconciliation { Id = image.Id, AccountId = image.AccountId, At = image.At, BalanceCents = image.BalanceCents });
        }

        foreach (var e in rows.PayeeRules)
        {
            var image = undo ? e.Before : e.After;
            payeeRules.TryGetValue(e.Id, out var stored);
            if (image is null && stored is not null) db.Remove(stored);
            else if (image is not null && stored is null) db.Add(image.ToRule());
            else if (image is not null && stored is not null) image.WriteFieldsTo(stored);
        }

        foreach (var e in rows.PayeePayments) payingPayees[e.PayeeId].PaymentAccountId = undo ? e.Before : e.After;

        // A match is put back or removed with the rows it belongs to (docs/SPEC.md 4.19); a match whose row the step removes
        // goes before it, a match whose row it adds back is added after it (the save orders them by their key).
        foreach (var e in rows.BankMatches)
        {
            var image = undo ? e.Before : e.After;
            bankMatches.TryGetValue(e.Id, out var stored);
            if (image is null && stored is not null) db.Remove(stored);
            else if (image is not null && stored is null) db.Add(image.ToMatch());
        }

        await WriteAllocationsAsync(allocations, rows, undo);
        // A row this leaves approved confirms its payee, as the write that approved it did (docs/SPEC.md 4.12), so nothing
        // relies on a provisional flag never being set again. One query, in this save.
        await ProvisionalPayees.ConfirmAsync(db, written.Select(Target)
            .Where(i => i is { NeedsApproval: false, PayeeId: not null }).Select(i => i!.PayeeId!.Value).ToHashSet());

        // 8. Flip, keep beside each removed row's image the revision it had, and save once.
        foreach (var e in written.Where(e => removedRevisions.ContainsKey(e.Id)))
        {
            if (undo) e.AfterRevision = removedRevisions[e.Id];
            else e.BeforeRevision = removedRevisions[e.Id];
        }
        Flip(step, undo);
        journal.Rewrite(step, rows);
        await db.SaveChangesAsync();
        return Answer(step, rows, undo);
    }

    /// <summary>
    /// Every reconciliation the step holds must still be its account's latest: one made since (at the same moment or later)
    /// makes the step stale. The account's <see cref="Account.ReconcileRevision"/> rises in this save, as a reconcile's does,
    /// so of this and a reconcile racing it one fails.
    /// </summary>
    private async Task HoldReconciledAccountsAsync(StepRows rows, bool undo)
    {
        var held = rows.Reconciliations.Select(r => (r.Before ?? r.After)!).ToList();
        if (held.Count == 0) return;
        var stepIds = held.Select(r => r.Id).ToList();
        foreach (var group in held.GroupBy(r => r.AccountId))
        {
            var account = await db.Set<Account>().FindAsync(group.Key) ?? throw Refused(undo, SomethingDeleted);
            var others = await db.Set<Reconciliation>().AsNoTracking().Where(r => r.AccountId == group.Key && !stepIds.Contains(r.Id)).ToListAsync();
            // On sqlite DateTimeOffset is compared in memory, never in SQL.
            var since = group.Min(r => r.At);
            if (others.Any(r => r.At >= since))
                throw ApiProblem.Conflict($"{account.Name} has been reconciled again since, so this cannot be {Verb(undo)}.", StaleCode);
            account.ReconcileRevision++;
        }
    }

    /// <summary>
    /// The payee rules the step puts back (docs/SPEC.md 4.12, "Made automatically"): each one's payee must still exist, and a rule
    /// it adds back must not clash with another rule given the same kind and text since, which is a change made afterwards.
    /// </summary>
    private async Task RequirePayeeRulesCanBeWrittenAsync(StepRows rows, Dictionary<Guid, PayeeRule> present, bool undo)
    {
        var targets = rows.PayeeRules.Select(e => undo ? e.Before : e.After).OfType<PayeeRuleImage>().ToList();
        if (targets.Count == 0) return;
        var payeeIds = targets.Select(t => t.PayeeId).Distinct().ToList();
        if (await db.Set<Payee>().CountAsync(p => payeeIds.Contains(p.Id)) != payeeIds.Count) throw Refused(undo, SomethingDeleted);
        var stepIds = rows.PayeeRules.Select(e => e.Id).ToList();
        foreach (var target in targets.Where(t => !present.ContainsKey(t.Id)))
        {
            if (await db.Set<PayeeRule>().AnyAsync(r => !stepIds.Contains(r.Id) && r.Kind == target.Kind && r.NormalisedText == target.NormalisedText))
                throw Stale(undo);
        }
    }

    /// <summary>5. No account a written row is on, before or after, may be closed or missing.</summary>
    private async Task RequireOpenAccountsAsync(List<TransactionEntry> written, bool undo)
    {
        var accountIds = written.SelectMany(e => new[] { e.Before, e.After }).OfType<TransactionImage>().Select(i => i.AccountId).Distinct().ToList();
        var accounts = await db.Set<Account>().Where(a => accountIds.Contains(a.Id)).ToListAsync();
        if (accounts.Count != accountIds.Count) throw Refused(undo, SomethingDeleted);
        if (accounts.OrderBy(a => a.Name, StringComparer.Ordinal).ThenBy(a => a.Id).FirstOrDefault(a => a.IsClosed) is { } closed)
            throw Refused(undo, $"{closed.Name} is closed. Reopen it first.");
    }

    /// <summary>Every row as the write leaves it: the target image of a written row, and a context row as it is now.</summary>
    private static Dictionary<Guid, TransactionImage> TargetRows(StepRows rows, Dictionary<Guid, Transaction> present, bool undo)
    {
        var target = new Dictionary<Guid, TransactionImage>();
        foreach (var e in rows.Transactions)
        {
            if (e.Context) target[e.Id] = TransactionImage.From(present[e.Id]);
            else if ((undo ? e.Before : e.After) is { } image) target[e.Id] = image;
        }
        return target;
    }

    /// <summary>
    /// 6. Every whole transaction the write leaves in existence is checked as the write paths check one: the date bounds, and
    /// <see cref="TransactionShape.Check"/> in <see cref="ShapeMode.Restore"/> with its lines and its transfer's effect. Every
    /// account, category and payee the target names is loaded through the budget filter first, once for the whole step.
    /// </summary>
    private async Task RequireValidTargetAsync(List<TransactionEntry> written, Dictionary<Guid, TransactionImage> target,
        ILookup<Guid, TransactionImage> linesByParent, Dictionary<Guid, Transaction> present, bool undo)
    {
        var writtenTargets = written.Select(e => target.GetValueOrDefault(e.Id)).OfType<TransactionImage>().ToList();
        var accountIds = target.Values.SelectMany(i => new[] { i.AccountId, i.TransferAccountId }).OfType<Guid>().Distinct().ToList();
        var categoryIds = target.Values.Select(i => i.CategoryId).OfType<Guid>().Distinct().ToList();
        var payeeIds = writtenTargets.Select(i => i.PayeeId).OfType<Guid>().Distinct().ToList();
        // Tracked, and each held at the kind read (Account.HoldKind): the shape is judged on it, so a kind change before the save fails it.
        var accountRows = await db.Set<Account>().Where(a => accountIds.Contains(a.Id)).ToListAsync();
        foreach (var a in accountRows) Account.HoldKind(db, a);
        var accounts = accountRows.ToDictionary(a => a.Id, ShapeAccount.From);
        // The categories first, then which hold line items: each is held for the save at the version read before that check,
        // so a line item gained after it fails the undo or redo (Category.ItemsVersion).
        var categoryRows = await db.Set<Category>().Where(c => categoryIds.Contains(c.Id)).ToListAsync();
        foreach (var c in categoryRows) CategoryRules.HoldAsLeaf(db, c);
        var withItems = (await db.Set<Category>().AsNoTracking().Where(c => c.ParentId != null && categoryIds.Contains(c.ParentId.Value))
            .Select(c => c.ParentId!.Value).Distinct().ToListAsync()).ToHashSet();
        var categories = categoryRows.ToDictionary(c => c.Id, c => ShapeCategory.From(c, withItems.Contains(c.Id)));
        if (writtenTargets.Any(i => !accounts.ContainsKey(i.AccountId) || (i.TransferAccountId is Guid other && !accounts.ContainsKey(other))
                || (i.CategoryId is Guid category && !categories.ContainsKey(category)))
            || await db.Set<Payee>().CountAsync(p => payeeIds.Contains(p.Id)) != payeeIds.Count)
            throw Refused(undo, SomethingDeleted);
        var legsByPair = target.Values.Where(t => t.SplitParentId is null && t.TransferPairId is not null).ToLookup(t => t.TransferPairId!.Value);

        foreach (var top in writtenTargets.Where(i => i.SplitParentId is null))
        {
            try
            {
                DateBounds.Check(top.Date, "date");
            }
            catch (ApiProblem problem)
            {
                throw Refused(undo, problem.Message);
            }
            // The other leg and loneness by the one rule (TransferLegs): a lone leg is judged as the plain row it is.
            var sharing = top.TransferPairId is Guid pair ? legsByPair[pair].ToList() : [];
            var leg = sharing.FirstOrDefault(t => t.Id == TransferLegs.PartnerOf(Row(top), sharing.Select(Row))?.Id);
            var transferAccountId = TransferLegs.IsLone(Row(top), sharing.Select(Row)) ? null : top.TransferAccountId;
            var lines = linesByParent[top.Id].OrderBy(t => t.CreatedAt).ThenBy(t => t.Id)
                .Select(t => new SplitInput(t.CategoryId, t.AmountCents, t.Memo)).ToList();
            var draft = new ShapeDraft(top.AccountId, transferAccountId, top.AmountCents, top.CategoryId ?? leg?.CategoryId,
                top.IsIncome || (leg?.IsIncome ?? false), top.State, lines.Count == 0 ? null : lines, top.IsStartingBalance)
            {
                IsBalancing = top.IsBalancing,
                // A transfer is judged with its other leg as the write leaves it. A step holds whole transfers, so the leg is
                // always in the target; were it not, it is judged as a new leg would be.
                OtherLeg = transferAccountId is null ? OtherLeg.None : leg is null ? OtherLeg.StartsUncleared : OtherLeg.Kept(leg.State),
            };
            var existing = present.TryGetValue(top.Id, out var now) ? ShapeExisting.From(now) : null;
            if (TransactionShape.Check(draft, ShapeMode.Restore, accounts, categories, existing) is { } refusal)
                throw Refused(undo, ReasonFor(refusal));
        }
    }

    /// <summary>An image as a row, for the one rule on lone legs (<see cref="TransferLegs"/>).</summary>
    private static Transaction Row(TransactionImage image)
    {
        var row = new Transaction { Id = image.Id };
        image.WriteFieldsTo(row);
        return row;
    }

    // ---- Allocation steps ----

    /// <summary>
    /// Inside the serialisable transaction: each present amount (a missing row is zero) must be what the step expects; each
    /// category must still exist and be a leaf. Like a hand allocation (4.6), it is never refused for want of money.
    /// </summary>
    private async Task<UndoAnswer> AllocationAsync(UndoStep step, bool undo)
    {
        var rows = journal.Read(step);
        if (step.IsUndone == undo) return Answer(step, rows, undo);

        var stored = await PresentAllocationsAsync(rows, undo);
        await WriteAllocationsAsync(stored, rows, undo);
        Flip(step, undo);
        await db.SaveChangesAsync();
        return Answer(step, rows, undo);
    }

    /// <summary>
    /// Inside the serialisable transaction: each allocation the step holds as stored now (a missing row is zero), which must be
    /// what the step expects; each category must still exist and be a leaf. Empty for a step holding none.
    /// </summary>
    private async Task<List<Allocation?>> PresentAllocationsAsync(StepRows rows, bool undo)
    {
        var stored = new List<Allocation?>();
        foreach (var e in rows.Allocations)
        {
            var row = await db.Set<Allocation>().FirstOrDefaultAsync(a => a.Month == e.Month && a.CategoryId == e.CategoryId);
            if ((row?.AmountCents ?? 0) != (undo ? e.After : e.Before)) throw Stale(undo);
            stored.Add(row);
        }
        foreach (var categoryId in rows.Allocations.Select(a => a.CategoryId).Distinct())
        {
            var category = await db.Set<Category>().FindAsync(categoryId) ?? throw Refused(undo, SomethingDeleted);
            if (await CategoryRules.HasItemsAsync(db, categoryId)) throw Refused(undo, $"{category.Name} holds line items. Allocate to its line items instead.");
        }
        return stored;
    }

    /// <summary>Sets each allocation the step holds to its target and writes the moves list, from the step's own entries.</summary>
    private async Task WriteAllocationsAsync(List<Allocation?> stored, StepRows rows, bool undo)
    {
        if (rows.Allocations.Count == 0) return;
        var targets = rows.Allocations.Select(e => (Month: YearMonth.FromKey(e.Month), e.CategoryId, AmountCents: undo ? e.Before : e.After)).ToList();
        foreach (var (row, t) in stored.Zip(targets))
            budget.Put(row, t.Month, t.CategoryId, t.AmountCents);
        // Written only when the step changes state, so a repeat adds none.
        await log.WriteForStepAsync(rows.Allocations, undo);
    }

    /// <summary>
    /// Sets the step's state and raises its <see cref="UndoStep.Version"/>, the token its save is checked with: an undo or redo
    /// of the same step that landed after this one read it makes this save fail (409, nothing saved).
    /// </summary>
    private static void Flip(UndoStep step, bool undo)
    {
        step.IsUndone = undo;
        step.Version++;
    }

    private static UndoAnswer Answer(UndoStep step, StepRows rows, bool undo)
    {
        var transactionIds = rows.Transactions
            .Where(e => (undo ? e.Before : e.After) is { SplitParentId: null })
            .OrderBy(e => e.Context)
            .Select(e => e.Id)
            .ToList();
        var months = rows.Allocations.Select(a => a.Month).Distinct().Order().Select(m => YearMonth.FromKey(m).ToString()).ToList();
        return new UndoAnswer(step.Id, step.Kind, step.IsUndone, transactionIds, months);
    }
}

/// <summary>
/// What undo and redo answer: <c>transactionIds</c> are the step's top-level rows that exist afterwards (empty for an
/// allocation step); <c>months</c> the months of its allocations as <c>yyyy-MM</c> (empty for a register step).
/// </summary>
public sealed record UndoAnswer(Guid Id, UndoKind Kind, bool IsUndone, IReadOnlyList<Guid> TransactionIds, IReadOnlyList<string> Months);
