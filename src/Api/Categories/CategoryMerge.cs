using Budgeting.Api.Accounts;
using Budgeting.Api.Budget;
using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
using Budgeting.Api.Payees;
using Budgeting.Api.Scheduled;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Categories;

/// <summary>
/// <see cref="Into"/> is the category to merge into. <see cref="ExpectedTransactions"/> and <see cref="ExpectedReconciled"/>
/// are the counts the person was asked about (the preview's); when sent and no longer true, the merge is refused with
/// <see cref="CategoryMerge.ChangedCode"/>.
/// </summary>
public sealed record MergeCategoryInput(Guid? IntoId, int? ExpectedTransactions = null, int? ExpectedReconciled = null);

/// <summary>
/// What happens to the merged category's need: it has none; it moves to the target; or it is removed, because the target keeps
/// its own, because the target takes no need (a card's payment category, the flagged monthly buffer), because it is a
/// need by a date that does not repeat and the target is a loan's repayment, which takes a need but never a one-off, or because
/// the target is savings and it is not one savings takes (<see cref="SavingsRule"/>).
/// </summary>
public enum MergeNeed { None, Moves, TargetKeepsOwn, TargetTakesNone, TargetTakesNoOneOff, TargetIsSavings }

/// <summary>
/// What a merge moves (or moved): <see cref="TransactionCount"/> transactions (a split counts once, however many of its lines
/// name the category), <see cref="ReconciledCount"/> of them reconciled, the allocations of <see cref="AllocationMonths"/>
/// months, and what becomes of the need.
/// </summary>
public sealed record MergeView(Guid SourceId, Guid IntoId, int TransactionCount, int ReconciledCount, int AllocationMonths, MergeNeed Need);

/// <summary>
/// Merging one category into another (owner, 4 December 2026; docs/SPEC.md 4.9, "Merging a category"). Every transaction,
/// split line and allocation that names the source moves to the target (allocations of one month add together), payees that
/// remember the source remember the target, the source's need moves to a target that has none and may hold one or is removed,
/// the source's import id (and every alias it had) becomes the target's alias so an import re-run lands there, and the source
/// is deleted: in one serialisable transaction (the need writers' own, <see cref="OneNeed.SerialisableAsync"/>) and one save.
/// A row that was untouched by the import's measure before the move has its import hash written again, so a merge is not an
/// edit. Reconciled rows move and stay reconciled: a category is what the lock leaves open (<see cref="ReconciledLock"/>). It
/// writes no moves-list row (the target's list shows the change as made outside it) and records no undo step.
/// </summary>
public sealed class CategoryMerge(AppDbContext db, TimeProvider clock)
{
    /// <summary>The counts the person was asked about are no longer true.</summary>
    public const string ChangedCode = "merge_changed";

    public Task<MergeView> PreviewAsync(Guid sourceId, MergeCategoryInput? input) =>
        OneNeed.SerialisableAsync(db, async () =>
        {
            var plan = await PlanAsync(sourceId, input);
            // Runs the write's own rules; nothing is changed, so nothing is saved.
            return plan.View;
        });

    public Task<MergeView> MergeAsync(Guid sourceId, MergeCategoryInput? input) =>
        OneNeed.SerialisableAsync(db, async () =>
        {
            var plan = await PlanAsync(sourceId, input);
            if (input?.ExpectedTransactions is int rows && rows != plan.View.TransactionCount
                || input?.ExpectedReconciled is int reconciled && reconciled != plan.View.ReconciledCount)
                throw ApiProblem.Conflict(
                    $"{plan.Source.Name} changed since you were asked: {Count(plan.View.TransactionCount)} now, "
                    + $"{(plan.View.ReconciledCount == 0 ? "none" : plan.View.ReconciledCount.ToString(System.Globalization.CultureInfo.InvariantCulture))} of them reconciled. "
                    + "Nothing was merged; ask again.", ChangedCode);
            // A need moved onto a loan's payment category takes the next repayment from its terms (OneNeed.KeepOneLoanDate).
            var loanDate = await OneNeed.HoldLoanDateAsync(db, plan.Target.Id);
            await ApplyAsync(plan);
            await loanDate.SettleAsync(db, Scheduled.Clock.Today(clock));
            await db.SaveChangesAsync();
            return plan.View;
        });

    private sealed record Plan(Category Source, Category Target, MergeView View, List<Transaction> Rows, ILookup<Guid, Transaction> Lines,
        HashSet<Guid> Untouched, List<Allocation> SourceAllocations);

    private static string Count(int n) => n == 1 ? "1 transaction" : $"{n} transactions";

    /// <summary>
    /// Every rule, in order, and everything the merge would change, read and judged but not yet changed. Refusals come before
    /// anything is changed, so the preview and the merge refuse alike.
    /// </summary>
    private async Task<Plan> PlanAsync(Guid sourceId, MergeCategoryInput? input)
    {
        var intoId = input?.IntoId ?? throw ApiProblem.BadInput("intoId is required: the category to merge this one into.");
        if (intoId == sourceId) throw ApiProblem.BadInput("A category cannot be merged into itself. Choose another category.");
        var source = await db.Set<Category>().FindAsync(sourceId) ?? throw ApiProblem.NotFound($"There is no category with id {sourceId}.");
        var target = await db.Set<Category>().FindAsync(intoId) ?? throw ApiProblem.NotFound($"There is no category with id {intoId}.");

        if (await CategoryRules.HasItemsAsync(db, source.Id)) throw ApiProblem.Conflict($"{source.Name} holds line items. Merge each of its line items on its own.");
        if (await CategoryRules.HasItemsAsync(db, target.Id)) throw ApiProblem.Conflict($"{target.Name} holds line items. Choose one of its line items instead.");
        if (source.Kind != CategoryKind.Normal && await db.Set<Account>().FirstOrDefaultAsync(a => a.PaymentCategoryId == source.Id) is { } account)
            throw ApiProblem.Conflict($"{source.Name} is the payment category of {account.Name}, so it cannot be merged away while the account exists.");
        if (target.IsHidden || (target.ParentId is Guid parentId && await db.Set<Category>().AnyAsync(c => c.Id == parentId && c.IsHidden)))
            throw ApiProblem.Conflict($"{target.Name} is hidden. Show it before merging into it.");

        // Every row that names the source: plain rows, transfer legs and split lines, and the split parents of those lines.
        var named = await db.Set<Transaction>().Where(t => t.CategoryId == source.Id).ToListAsync();
        var parentIds = named.Where(t => t.SplitParentId is not null).Select(t => t.SplitParentId!.Value).Distinct().ToList();
        var parents = await db.Set<Transaction>().Where(t => parentIds.Contains(t.Id)).ToListAsync();
        var lines = (await db.Set<Transaction>().Where(t => t.SplitParentId != null && parentIds.Contains(t.SplitParentId.Value)).ToListAsync())
            .ToLookup(t => t.SplitParentId!.Value);
        var pairIds = named.Where(t => t.TransferPairId is not null).Select(t => t.TransferPairId!.Value).Distinct().ToList();
        // Every top-level row sharing a named leg's pair id: its other leg, and whether it is lone (TransferLegs.IsLone).
        var sharing = (await db.Set<Transaction>().AsNoTracking().Where(t => t.SplitParentId == null && t.TransferPairId != null && pairIds.Contains(t.TransferPairId.Value)).ToListAsync())
            .ToLookup(t => t.TransferPairId!.Value);
        var tops = named.Where(t => t.SplitParentId is null).Concat(parents).ToList();

        // Untouched by the import's measure before anything moves (a split's hash covers its lines).
        var untouched = tops.Where(t => t.ImportHash is not null && ImportHashing.Compute(t, lines[t.Id]) == t.ImportHash).Select(t => t.Id).ToHashSet();

        // Each row as it would be, through the one set of shape rules, judged as a hand edit of its category.
        var accountIds = tops.Select(t => t.AccountId).Concat(tops.Where(t => t.TransferAccountId is not null).Select(t => t.TransferAccountId!.Value)).Distinct().ToList();
        var accounts = (await db.Set<Account>().AsNoTracking().Where(a => accountIds.Contains(a.Id)).ToListAsync()).ToDictionary(a => a.Id, ShapeAccount.From);
        var lineCategoryIds = lines.SelectMany(g => g).Select(l => l.CategoryId).OfType<Guid>().Append(target.Id).Distinct().ToList();
        var withItems = (await db.Set<Category>().AsNoTracking().Where(c => c.ParentId != null && lineCategoryIds.Contains(c.ParentId.Value)).Select(c => c.ParentId!.Value).ToListAsync()).ToHashSet();
        var categories = (await db.Set<Category>().AsNoTracking().Where(c => lineCategoryIds.Contains(c.Id)).ToListAsync())
            .ToDictionary(c => c.Id, c => ShapeCategory.From(c, withItems.Contains(c.Id)));
        string? firstRefusal = null;
        var refused = 0;
        foreach (var top in tops)
        {
            var legs = top.TransferPairId is Guid pair ? sharing[pair] : [];
            var other = TransferLegs.PartnerOf(top, legs);
            // A lone leg is judged as the plain row it is in the budget.
            var transferAccountId = TransferLegs.IsLone(top, legs) ? null : top.TransferAccountId;
            var splits = lines[top.Id].Select(l => new SplitInput(l.CategoryId == source.Id ? target.Id : l.CategoryId, l.AmountCents, l.Memo)).ToList();
            var draft = new ShapeDraft(top.AccountId, transferAccountId, top.AmountCents, top.CategoryId == source.Id ? target.Id : top.CategoryId,
                top.IsIncome, top.State, splits.Count == 0 ? null : splits, top.IsStartingBalance)
            {
                IsBalancing = top.IsBalancing,
                OtherLeg = transferAccountId is null ? OtherLeg.None : other is null ? OtherLeg.StartsUncleared : OtherLeg.Kept(other.State),
            };
            if (TransactionShape.Check(draft, ShapeMode.HandEdit, accounts, categories, ShapeExisting.From(top, other)) is not { } refusal) continue;
            refused++;
            firstRefusal ??= refusal.Detail;
        }
        if (refused > 0) throw ApiProblem.Conflict($"{Count(refused)} in {source.Name} cannot move to {target.Name}: {firstRefusal}");

        var allocations = await db.Set<Allocation>().Where(a => a.CategoryId == source.Id).ToListAsync();
        var months = allocations.Select(a => a.Month).ToList();
        foreach (var into in await db.Set<Allocation>().Where(a => a.CategoryId == target.Id && months.Contains(a.Month)).ToListAsync())
        {
            var sum = checked(into.AmountCents + allocations.Single(a => a.Month == into.Month).AmountCents);
            if (sum > BudgetService.MaxMoveCents || sum < -BudgetService.MaxMoveCents)
                throw ApiProblem.BadInput("This would take an allocation beyond the largest amount the app can hold.");
        }

        // Judged as every read shows it (OneNeed.ShownByCategory): a Need row the app cannot read is as if absent.
        var sourceHasNeed = await OneNeed.HasReadableNeedRowAsync(db, source.Id) || await ScheduledRules.HasBillAsync(db, source.Id);
        var targetHasNeed = await OneNeed.HasReadableNeedRowAsync(db, target.Id) || await ScheduledRules.HasBillAsync(db, target.Id);
        var need = !sourceHasNeed ? MergeNeed.None
            : targetHasNeed ? MergeNeed.TargetKeepsOwn
            : await OneNeed.WhyCannotTakeAsync(db, target) is not null ? MergeNeed.TargetTakesNone
            : await OneOffIntoLoanAsync(source, target) ? MergeNeed.TargetTakesNoOneOff
            : await SavingsRule.RefusalForStoredAsync(db, target.Priority, target.Kind, source.Id) is not null ? MergeNeed.TargetIsSavings
            : MergeNeed.Moves;

        var view = new MergeView(source.Id, target.Id, tops.Count, tops.Count(t => t.State == TransactionState.Reconciled), allocations.Count, need);
        return new Plan(source, target, view, named, lines, untouched, allocations);
    }

    /// <summary>
    /// True when the need that would move is a one-off and the target is a loan's repayment, which never holds one
    /// (<see cref="ScheduledRules.OneOffRefusalAsync"/>): the one-off is then removed (<see cref="MergeNeed.TargetTakesNoOneOff"/>).
    /// </summary>
    private async Task<bool> OneOffIntoLoanAsync(Category source, Category target) =>
        target.Kind == CategoryKind.LoanPayment && !await OneNeed.HasReadableNeedRowAsync(db, source.Id)
        && OneNeed.Keep(await db.Set<ScheduledItem>().Where(s => s.Kind == ScheduledKind.Bill && s.CategoryId == source.Id).ToListAsync())?.Pattern == SchedulePatternKind.Once;

    /// <summary>Changes the unit of work only; the caller saves once.</summary>
    private async Task ApplyAsync(Plan p)
    {
        var (source, target) = (p.Source, p.Target);

        // The target was judged a leaf: held at the version read, so a line item gained before the save fails it.
        CategoryRules.HoldAsLeaf(db, target);
        // A line item merged away leaves its category: the category's version rises (Category.ItemsVersion).
        if (source.ParentId is Guid parentId && await db.Set<Category>().FindAsync(parentId) is { } parent) CategoryRules.RaiseItemsVersion(parent);

        var reconciled = p.Rows.Where(r => r.State == TransactionState.Reconciled).ToDictionary(r => r.Id, r => ReconciledFields.Of(r));
        foreach (var row in p.Rows) row.CategoryId = target.Id;
        // A reconciled row keeps every locked field: only its category moved.
        foreach (var row in p.Rows.Where(r => reconciled.ContainsKey(r.Id))) ReconciledLock.Require(reconciled[row.Id], ReconciledFields.Of(row));
        var tops = p.Rows.Where(r => r.SplitParentId is null).Select(r => r.Id)
            .Concat(p.Rows.Where(r => r.SplitParentId is not null).Select(r => r.SplitParentId!.Value)).ToHashSet();
        foreach (var top in db.Set<Transaction>().Local.Where(t => tops.Contains(t.Id) && p.Untouched.Contains(t.Id)).ToList())
            top.ImportHash = ImportHashing.Compute(top, p.Lines[top.Id]);

        var months = p.SourceAllocations.Select(a => a.Month).ToList();
        var into = await db.Set<Allocation>().Where(a => a.CategoryId == target.Id && months.Contains(a.Month)).ToDictionaryAsync(a => a.Month);
        foreach (var from in p.SourceAllocations)
        {
            db.Remove(from);
            var row = into.GetValueOrDefault(from.Month);
            var sum = (row?.AmountCents ?? 0) + from.AmountCents;
            if (sum == 0) { if (row is not null) db.Remove(row); }
            else if (row is null) db.Add(new Allocation { Month = from.Month, CategoryId = target.Id, AmountCents = sum });
            else row.AmountCents = sum;
        }

        // The need: moved to a target with none that may hold one, else removed; judged as every read shows it (a readable
        // Need row wins, OneNeed.ShownByCategory). A Need row the app cannot read is shown by no read: it goes with the source,
        // and one on the target goes when a need moves in, so the target holds only what it now shows.
        var needRow = await db.Set<Need>().FirstOrDefaultAsync(n => n.CategoryId == source.Id);
        var rowShown = needRow is not null && StoredShapes.IsReadable(needRow);
        var bills = await db.Set<ScheduledItem>().Where(s => s.Kind == ScheduledKind.Bill && s.CategoryId == source.Id).ToListAsync();
        if (p.View.Need == MergeNeed.Moves)
            db.RemoveRange(await db.Set<Need>().Where(n => n.CategoryId == target.Id).ToListAsync());
        if (p.View.Need == MergeNeed.Moves && rowShown)
        {
            needRow!.CategoryId = target.Id;
            db.RemoveRange(bills);
        }
        else if (p.View.Need == MergeNeed.Moves)
        {
            if (needRow is not null) db.Remove(needRow);
            var kept = OneNeed.Keep(bills)!;
            kept.CategoryId = target.Id;
            db.RemoveRange(bills.Where(b => !ReferenceEquals(b, kept)));
        }
        else
        {
            if (needRow is not null) db.Remove(needRow);
            db.RemoveRange(bills);
        }

        // An import re-run finds the target for the source's id, and for every id the source answered to.
        foreach (var alias in await db.Set<CategoryAlias>().Where(a => a.CategoryId == source.Id).ToListAsync()) alias.CategoryId = target.Id;
        if (source.ExternalId is { } externalId) db.Add(new CategoryAlias { CategoryId = target.Id, ExternalId = externalId });

        // Everything that pointed at the source points at the target before it is removed, or a cascade would take it.
        db.ChangeTracker.DetectChanges();
        db.Remove(source);
    }
}
