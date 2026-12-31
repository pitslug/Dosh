using System.Data.Common;
using Budgeting.Api.Accounts;
using Budgeting.Api.Categories;
using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
using Budgeting.Api.Scheduled;
using Budgeting.Api.Undo;
using Budgeting.Engine;
using Budgeting.Engine.Needs;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Budget;

/// <summary>The budget endpoints of SPEC 4.6: read a month, allocate, fund underfunded, fund until next pay, runway.</summary>
public sealed class BudgetService(AppDbContext db, BudgetSnapshotLoader loader, CurrentBudget current, UndoJournal journal, AllocationLog log, TimeProvider clock)
{
    /// <summary>The month as a client gets it, from a read or a write's answer: the one place Days of cash, Getting started and the whole budget are worked out.</summary>
    public async Task<BudgetMonthView> MonthAsync(YearMonth viewed, BudgetMode mode)
    {
        var snapshot = await loader.LoadAsync();
        var computation = BudgetComputation.Run(snapshot, viewed);
        var month = BudgetMonthShaper.Shape(computation, mode);
        var lines = Reports.ReportLedger.EveryLine(snapshot);
        return month with
        {
            BudgetId = current.Required,
            DaysOfCash = DaysOfCash.For(snapshot, lines),
            GettingStarted = GettingStarted.For(snapshot, computation),
            WholeBudget = WholeBudget.For(snapshot, month, lines),
        };
    }

    public async Task<RunwayView> RunwayAsync(YearMonth month, Scale scale) =>
        RunwayShaper.Shape(BudgetComputation.Run(await loader.LoadAsync(), month), scale);

    /// <summary>
    /// Sets what is allocated to a leaf category in the month (replacing, not adding). Payment categories may be
    /// allocated to. A zero allocation removes the row, so an empty month never counts as a month with data. Records its
    /// undo step (docs/SPEC.md 4.14) with the save, and prunes old steps once the transaction has committed.
    /// </summary>
    public async Task SetAllocationAsync(YearMonth month, Guid categoryId, AllocationInput input)
    {
        // Bounded as a move is, so one absurd figure cannot make the engine's checked arithmetic throw on every read.
        if (input.AllocatedCents is long cents && (cents > MaxMoveCents || cents < -MaxMoveCents))
            throw ApiProblem.BadInput(BeyondLargest);
        await SerialisableAsync(async () =>
        {
            await SetAllocationInTransactionAsync(month, categoryId, input);
            return true;
        });
        await journal.PruneAsync();
    }

    /// <summary>
    /// Snoozes a category's need for the month, or ends the snooze (owner, 1 January 2027; SPEC 4.47). It moves no money, so it is
    /// no undo step and no row of the moves list; already as asked, it changes nothing. Any leaf may be snoozed, whatever its need,
    /// so nothing has to follow a need that changes afterwards.
    /// </summary>
    public Task SnoozeAsync(YearMonth month, Guid categoryId, SnoozeInput input)
    {
        var snooze = input.Snoozed ?? throw ApiProblem.BadInput("snoozed is required.");
        return SerialisableAsync(async () =>
        {
            var category = await db.Set<Category>().FindAsync(categoryId) ?? throw ApiProblem.NotFound($"There is no category with id {categoryId}.");
            if (await db.Set<Category>().AnyAsync(c => c.ParentId == categoryId))
                throw ApiProblem.Conflict($"{category.Name} holds line items. Snooze its line items instead.");
            var row = await db.Set<NeedSnooze>().FirstOrDefaultAsync(s => s.CategoryId == categoryId && s.Month == month.Key);
            if (snooze == row is not null) return true;
            if (row is null) db.Add(new NeedSnooze { CategoryId = categoryId, Month = month.Key });
            else db.Remove(row);
            await db.SaveChangesAsync();
            return true;
        });
    }

    /// <summary>
    /// Moves money between two categories, or between one and Unallocated (a null side), in the month named, any month
    /// (SPEC 4.6). It is two ordinary allocation changes in one save and one undo step, inside the serialisable
    /// transaction, so a move is never half done. Never refused for want of money; an allocation may go below zero as a
    /// hand allocation may. Hidden and payment categories are allowed on either side, as on the allocation PUT, except that
    /// nothing is moved into a hidden payment category (<see cref="RequireInSightToReceive"/>).
    /// </summary>
    public async Task MoveAsync(YearMonth month, MoveInput input)
    {
        var amount = input.AmountCents is > 0 ? input.AmountCents.Value : throw ApiProblem.BadInput("amountCents must be more than zero.");
        if (amount > MaxMoveCents) throw ApiProblem.BadInput(BeyondLargest);
        if (input.FromCategoryId is null && input.ToCategoryId is null) throw ApiProblem.BadInput("Choose a category to move money from or to.");
        if (input.FromCategoryId == input.ToCategoryId) throw ApiProblem.BadInput("Money cannot be moved from a category to itself.");

        await SerialisableAsync(async () =>
        {
            var sides = new List<(Guid Id, long Change)>();
            if (input.FromCategoryId is Guid from) sides.Add((from, -amount));
            if (input.ToCategoryId is Guid to) sides.Add((to, amount));
            foreach (var (id, change) in sides)
            {
                var category = await LeafForAllocationAsync(id);
                if (change > 0) RequireInSightToReceive(category);
            }
            foreach (var (id, change) in sides)
            {
                var row = await db.Set<Allocation>().FirstOrDefaultAsync(a => a.Month == month.Key && a.CategoryId == id);
                var result = checked((row?.AmountCents ?? 0) + change);
                // Each side's allocation is bounded as the other allocation writes bound theirs.
                if (result > MaxMoveCents || result < -MaxMoveCents) throw ApiProblem.BadInput(BeyondLargestAllocation);
                Put(row, month, id, result);
            }
            await log.WriteForMoveAsync(input.FromCategoryId, input.ToCategoryId);
            await journal.RecordAsync(UndoKind.Allocation);
            await db.SaveChangesAsync();
            return true;
        });
        await journal.PruneAsync();
    }

    /// <summary>
    /// Fund a period (SPEC 4.6): adds to the category's allocation in each month the period touches what the read at the
    /// scale shows, worked out again from its own read inside the serialisable transaction, so a figure from the client is
    /// never trusted and two presses at once fund the period once. One save and one undo step for both months. Nothing to
    /// add saves and records nothing. Never refused for want of money; an allocation it would raise beyond
    /// <see cref="MaxMoveCents"/> is refused before anything is saved.
    /// </summary>
    public async Task<(long Total, List<PeriodPartView> Parts)> FundPeriodAsync(YearMonth month, FundPeriodInput input)
    {
        var categoryId = input.CategoryId ?? throw ApiProblem.BadInput("categoryId is required.");
        var scale = BudgetQuery.PeriodScale(input.Scale);

        var parts = await SerialisableAsync(async () =>
        {
            var category = await LeafForAllocationAsync(categoryId);
            var computation = BudgetComputation.Run(await loader.LoadAsync(), month);
            var added = computation.PeriodParts(categoryId, scale, input.To ?? FundTarget.Needed);
            if (added.Count == 0) return added;
            // Refused only when it would add money (every part adds more than zero): with nothing to add it answers as any
            // period with nothing to add does.
            RequireInSightToReceive(category);
            foreach (var part in added)
            {
                var row = await db.Set<Allocation>().FirstOrDefaultAsync(a => a.Month == part.Month.Key && a.CategoryId == categoryId);
                var amount = checked((row?.AmountCents ?? 0) + part.Add.Cents);
                if (amount > MaxMoveCents) throw ApiProblem.BadInput(BeyondLargestAllocation);
                Put(row, part.Month, categoryId, amount);
            }
            await log.WriteForSaveAsync(AllocationChangeKind.FundedPeriod);
            await journal.RecordAsync(UndoKind.Allocation);
            await db.SaveChangesAsync();
            return added;
        });
        await journal.PruneAsync();
        return (parts.Sum(p => p.Add.Cents), parts.Select(p => new PeriodPartView(p.Month.ToString(), p.Add.Cents)).ToList());
    }

    /// <summary>
    /// Hide (owner, 4 December 2026; SPEC 4.6 "Hide", 4.9 "Hiding a category"): clears the category out from the viewed month
    /// on and hides it, in one serialisable transaction and one save. The viewed month's Available, when above zero, goes back
    /// to Unallocated (that month's allocation is lowered by it) and every later month's allocation is set to zero; a later
    /// month that then goes short or overspent is accepted. The figures are whatever is stored when it runs. The allocation
    /// changes are one undo step and are listed in the moves list (<see cref="AllocationChangeKind.ReturnedOnHide"/>); the hide
    /// itself is not an undo step. Refused, with nothing saved: a category overspent in the viewed month; a category holding
    /// line items while any of them holds money (Available not zero in the viewed month, or anything allocated later), which
    /// clears nothing; the monthly buffer; and a payment category by its own guard, which clears nothing either. A category
    /// already hidden changes nothing.
    /// </summary>
    public async Task<(long Returned, long Later)> HideAsync(YearMonth month, HideInput input)
    {
        var categoryId = input.CategoryId ?? throw ApiProblem.BadInput("categoryId is required.");
        var result = await SerialisableAsync(async () =>
        {
            var category = await db.Set<Category>().FindAsync(categoryId) ?? throw ApiProblem.NotFound($"There is no category with id {categoryId}.");
            if (category.IsHidden) return (0L, 0L);
            if (category.IsMonthlyBuffer)
                throw ApiProblem.Conflict($"{category.Name} is the monthly buffer. Choose another category as the buffer, or none, before hiding it.", MonthlyBufferRule.StaysShownCode);
            if (category.Kind != CategoryKind.Normal)
            {
                await PaymentCategories.RequireCanHideAsync(db, category, loader);
                category.IsHidden = true;
                await db.SaveChangesAsync();
                return (0L, 0L);
            }

            var computation = BudgetComputation.Run(await loader.LoadAsync(), month);
            var items = BudgetOrder.Items(computation.Snapshot, categoryId).ToList();
            if (items.Count > 0)
            {
                // Judged per line item, never by their sum, and a later allocation counts per row (owner, 4 December 2026).
                var held = items.Where(i => computation.Row(i.Id).Available.Cents != 0 || computation.HasLaterAllocations(i.Id)).ToList();
                if (held.Count > 0) throw ItemsHoldMoney(category, held, computation);
                category.IsHidden = true;
                await db.SaveChangesAsync();
                return (0L, 0L);
            }

            var available = computation.Row(categoryId).Available.Cents;
            if (available < 0)
                throw ApiProblem.Conflict($"{category.Name} is overspent by {CentsText.Format(-available)}. Cover it first.", HideOverspent);
            var rows = await db.Set<Allocation>().Where(a => a.CategoryId == categoryId && a.Month >= month.Key).ToListAsync();
            var later = rows.Where(a => a.Month > month.Key).Sum(a => a.AmountCents);
            if (available > 0)
            {
                var row = rows.FirstOrDefault(a => a.Month == month.Key);
                Put(row, month, categoryId, checked((row?.AmountCents ?? 0) - available));
            }
            foreach (var row in rows.Where(a => a.Month > month.Key)) db.Remove(row);
            category.IsHidden = true;
            await log.WriteForSaveAsync(AllocationChangeKind.ReturnedOnHide);
            await journal.RecordAsync(UndoKind.Allocation);
            await db.SaveChangesAsync();
            return (available, later);
        });
        await journal.PruneAsync();
        return result;
    }

    /// <summary>
    /// Hide a group (owner, 4 December 2026; SPEC 4.6 "Hide a group"): hides every shown category of the group, clearing out
    /// each leaf <see cref="GroupHide.Cleared"/> names as a single hide would (the viewed month's Available above zero back to
    /// Unallocated, every later month's allocation to zero), in one serialisable transaction and one save; the allocation
    /// changes are one undo step and are listed as <see cref="AllocationChangeKind.ReturnedOnHide"/>, the hides are not undone.
    /// Refused, with nothing saved, when any category in it could not be hidden on its own: the monthly buffer (shown in it), a
    /// payment category its own guard refuses, a hidden line item of a shown category still holding money; and when any cleared
    /// leaf is overspent in the viewed month (all of them named). Categories already hidden are left as they are.
    /// </summary>
    public async Task<(long Returned, long Later, int Hidden)> HideGroupAsync(YearMonth month, HideGroupInput input)
    {
        var groupId = input.GroupId ?? throw ApiProblem.BadInput("groupId is required.");
        var result = await SerialisableAsync(async () =>
        {
            var group = await db.Set<CategoryGroup>().FindAsync(groupId) ?? throw ApiProblem.NotFound($"There is no category group with id {groupId}.");
            var computation = BudgetComputation.Run(await loader.LoadAsync(), month);
            var s = computation.Snapshot;
            var shownIds = GroupHide.Shown(s, groupId).Select(c => c.Id).ToList();
            if (shownIds.Count == 0) return (0L, 0L, 0);
            var tracked = (await db.Set<Category>().Where(c => c.GroupId == groupId).ToListAsync()).ToDictionary(c => c.Id);
            var shown = shownIds.Select(id => tracked[id]).ToList();

            // The buffer stays shown: in the group, or a shown line item of a shown category in it.
            var shownItems = shown.SelectMany(c => BudgetOrder.Items(s, c.Id).Where(i => !i.IsHidden)).Select(i => tracked[i.Id]).ToList();
            if (shown.Concat(shownItems).FirstOrDefault(c => c.IsMonthlyBuffer) is { } buffer)
                throw ApiProblem.Conflict($"{group.Name} holds {buffer.Name}, the monthly buffer. Choose another category as the buffer, or none, before hiding the group.",
                    MonthlyBufferRule.StaysShownCode);
            foreach (var payment in shown.Where(c => c.Kind != CategoryKind.Normal)) await PaymentCategories.RequireCanHideAsync(db, payment, loader);
            foreach (var parent in shown.Where(c => !s.IsLeaf(c.Id)))
            {
                var held = BudgetOrder.Items(s, parent.Id).Where(i => i.IsHidden && (computation.Row(i.Id).Available.Cents != 0 || computation.HasLaterAllocations(i.Id))).ToList();
                if (held.Count > 0) throw ItemsHoldMoney(parent, held, computation);
            }
            var cleared = GroupHide.Cleared(s, groupId);
            var overspent = cleared.Where(l => computation.Row(l.Id).Available.Cents < 0).ToList();
            if (overspent.Count == 1)
                throw ApiProblem.Conflict($"{overspent[0].Name} is overspent by {CentsText.Format(-computation.Row(overspent[0].Id).Available.Cents)}. Cover it first.", HideOverspent);
            if (overspent.Count > 1)
                throw ApiProblem.Conflict($"{string.Join(", ", overspent.SkipLast(1).Select(l => l.Name))} and {overspent[^1].Name} are overspent. Cover them first.", HideOverspent);

            var ids = cleared.Select(l => l.Id).ToList();
            var rows = await db.Set<Allocation>().Where(a => ids.Contains(a.CategoryId) && a.Month >= month.Key).ToListAsync();
            long returned = 0, later = 0;
            foreach (var leaf in cleared)
            {
                var available = computation.Row(leaf.Id).Available.Cents;
                if (available > 0)
                {
                    var row = rows.FirstOrDefault(a => a.CategoryId == leaf.Id && a.Month == month.Key);
                    Put(row, month, leaf.Id, checked((row?.AmountCents ?? 0) - available));
                    returned += available;
                }
                foreach (var row in rows.Where(a => a.CategoryId == leaf.Id && a.Month > month.Key))
                {
                    later += row.AmountCents;
                    db.Remove(row);
                }
            }
            foreach (var category in shown) category.IsHidden = true;
            if (journal.PendingAllocations().Count > 0)
            {
                await log.WriteForSaveAsync(AllocationChangeKind.ReturnedOnHide);
                await journal.RecordAsync(UndoKind.Allocation);
            }
            await db.SaveChangesAsync();
            return (returned, later, shown.Count);
        });
        await journal.PruneAsync();
        return result;
    }

    /// <summary>
    /// The refusal of a hide of a category whose line items hold money: when one holding money is already hidden, the first such
    /// in display order is named, since hiding it again means nothing (the web client's `hideAsk` words for the same case);
    /// otherwise the general words.
    /// </summary>
    private static ApiProblem ItemsHoldMoney(Category category, List<Category> held, BudgetComputation computation)
    {
        if (held.FirstOrDefault(i => i.IsHidden) is { } hidden)
        {
            var cents = computation.Row(hidden.Id).Available.Cents;
            var words = cents > 0 ? $"{hidden.Name}, a hidden line item of {category.Name}, still holds {CentsText.Format(cents)}. Show it and return its money first."
                : cents < 0 ? $"{hidden.Name}, a hidden line item of {category.Name}, is overspent by {CentsText.Format(-cents)}. Show it and cover it first."
                : $"{hidden.Name}, a hidden line item of {category.Name}, has allocations in later months. Show it and hide it again to clear them.";
            return ApiProblem.Conflict(words, HideItemsHoldMoney);
        }
        return ApiProblem.Conflict($"{category.Name} has line items holding money. Hide each line item first.", HideItemsHoldMoney);
    }

    /// <summary>
    /// The largest single move, and the largest allocation either way, as the importer bounds an amount from outside
    /// (10,000,000,000.00). Undo and redo restore stored figures and are not checked against it.
    /// </summary>
    public const long MaxMoveCents = Import.ImportPlanner.MaxCents;

    /// <summary>The refusal code of a hide of a category overspent in the viewed month (SPEC 4.6).</summary>
    public const string HideOverspent = "category_overspent";

    /// <summary>The refusal code of a hide of a category one of whose line items holds money (SPEC 4.6).</summary>
    public const string HideItemsHoldMoney = "line_items_hold_money";

    private const string BeyondLargest = "That amount is beyond the largest amount the app can hold.";

    /// <summary>The refusal of a write that would take an allocation beyond <see cref="MaxMoveCents"/> either way.</summary>
    private const string BeyondLargestAllocation = "This would take an allocation beyond the largest amount the app can hold.";

    /// <summary>A category in this budget that may be allocated to: it exists and holds no line items.</summary>
    private async Task<Category> LeafForAllocationAsync(Guid categoryId)
    {
        var category = await db.Set<Category>().FindAsync(categoryId) ?? throw ApiProblem.NotFound($"There is no category with id {categoryId}.");
        if (await CategoryRules.HasItemsAsync(db, categoryId))
            throw ApiProblem.Conflict($"{category.Name} holds line items. Allocate to its line items instead.");
        return category;
    }

    /// <summary>
    /// Refuses a write that puts money into a hidden payment category (a card's or loan's, hidden only while its account is
    /// closed and it holds nothing): its money would be out of sight. Taking money out, and undo or redo, which restore what
    /// was there, are not refused. Fund underfunded already skips hidden categories.
    /// </summary>
    private static void RequireInSightToReceive(Category category)
    {
        if (category.IsHidden && category.Kind != CategoryKind.Normal)
            throw ApiProblem.Conflict($"{category.Name} is hidden. Show it before putting money into it.");
    }

    /// <summary>Fund underfunded, read and saved in one serialisable database transaction, with its undo step; prunes after.</summary>
    public async Task<(long Total, List<FundedCategory> Funded, List<FundedCategory> LeftShort, long? SourceUnderfunded)> FundUnderfundedAsync(YearMonth month, FundUnderfundedInput? input)
    {
        if (input is { FromCategoryId: not null, BelowZero: true })
            throw ApiProblem.BadInput("Choose a category to fund from or below zero, not both.");
        var result = await SerialisableAsync(() => FundUnderfundedInTransactionAsync(month, input));
        await journal.PruneAsync();
        return result;
    }

    /// <summary>The refusal code of fund until next pay in any month but today's (SPEC 4.6).</summary>
    public const string FundUntilPayNotThisMonth = "fund_until_pay_not_this_month";

    /// <summary>The refusal code of fund until next pay with no pay within <see cref="BudgetComputation.UntilPayMaxMonths"/> (SPEC 4.6).</summary>
    public const string FundUntilPayNoPay = "fund_until_pay_no_pay";

    /// <summary>
    /// Fund until next pay (owner, 6 December 2026; SPEC 2.3, 4.6): from today through the day before the soonest pay strictly
    /// after today, adds to every visible leaf in every month the period reaches what Fund this week would add through that
    /// date, in fund underfunded's order (priority, then display order; within a leaf its months earliest first), from a purse:
    /// by default the lowest Unallocated from the viewed month through the last day's month, read before the write;
    /// <c>belowZero</c> unlimited; <c>fromCategoryId</c> the category's spare, lowered in the viewed month only. Worked out
    /// again from its own read inside the serialisable transaction, holding the allocation rows of every month it touches; one
    /// save and one undo step. Only in today's month (409 with <see cref="FundUntilPayNotThisMonth"/>), and only with a next pay
    /// whose period ends within <see cref="BudgetComputation.UntilPayMaxMonths"/> (409 with <see cref="FundUntilPayNoPay"/>).
    /// With nothing to add it answers with nothing saved and no step. Refusals otherwise as fund underfunded's.
    /// </summary>
    /// <returns>The last day funded and the plan.</returns>
    public async Task<(DateOnly Through, UnderfundedFunding.FundingPlan Plan)> FundUntilPayAsync(YearMonth month, FundUntilPayInput? input)
    {
        if (input is { FromCategoryId: not null, BelowZero: true })
            throw ApiProblem.BadInput("Choose a category to fund from or below zero, not both.");
        var result = await SerialisableAsync(() => FundUntilPayInTransactionAsync(month, input));
        await journal.PruneAsync();
        return result;
    }

    private async Task<(DateOnly Through, UnderfundedFunding.FundingPlan Plan)> FundUntilPayInTransactionAsync(YearMonth month, FundUntilPayInput? input)
    {
        var source = input?.FromCategoryId;
        // The source is checked as a move's side first, so another budget's category answers as an unknown one in any month.
        if (source is Guid checkedSource) await LeafForAllocationAsync(checkedSource);
        if (month != YearMonth.From(clock.Today()))
            throw ApiProblem.Conflict("Fund until next pay works only in this month. Go to this month to use it.", FundUntilPayNotThisMonth);
        var computation = BudgetComputation.Run(await loader.LoadAsync(), month);
        // No pay set up, or none whose period ends within UntilPayMaxMonths (SPEC 2.3): nothing to fund until.
        if (computation.UntilPay is not { } period)
            throw ApiProblem.Conflict($"There is no pay in the next {BudgetComputation.UntilPayMaxMonths} months to fund until. Set one up in Income first.", FundUntilPayNoPay);

        var targets = UnderfundedFunding.UntilPayTargets(computation, source);
        long? purse = source is Guid from ? UnderfundedFunding.FromCategory(computation, from)
            : input?.BelowZero == true ? null
            : UnderfundedFunding.FromUnallocatedUntilPay(computation);
        var plan = UnderfundedFunding.Plan(targets, purse);
        if (plan.FundedParts.Count == 0) return (period.Through, plan);

        var changes = plan.FundedParts.Select(f => (f.CategoryId, f.Month, Change: f.AmountCents)).ToList();
        // The source is lowered in the viewed month only (SPEC 4.6), by the whole total.
        if (source is Guid taken) changes.Add((taken, month, -plan.TotalCents));
        var ids = changes.Select(c => c.CategoryId).Distinct().ToList();
        var months = changes.Select(c => c.Month.Key).Distinct().ToList();
        // Every month the plan touches is loaded and held in the one transaction, not the viewed month's alone.
        var rows = await db.Set<Allocation>().Where(a => months.Contains(a.Month) && ids.Contains(a.CategoryId)).ToListAsync();
        foreach (var (id, changeMonth, change) in changes)
        {
            var row = rows.FirstOrDefault(a => a.CategoryId == id && a.Month == changeMonth.Key);
            var amount = checked((row?.AmountCents ?? 0) + change);
            if (amount > MaxMoveCents || amount < -MaxMoveCents) throw ApiProblem.BadInput(BeyondLargestAllocation);
            Put(row, changeMonth, id, amount);
        }
        if (source is Guid named) await log.WriteForFundFromAsync(named, AllocationChangeKind.FundedUntilPay);
        else await log.WriteForSaveAsync(AllocationChangeKind.FundedUntilPay);
        await journal.RecordAsync(UndoKind.Allocation);
        await db.SaveChangesAsync();
        return (period.Through, plan);
    }

    /// <summary>
    /// The allocations a category change moves with its spending (owner, 5 December 2026; SPEC 4.4 "Moving the allocations too"),
    /// added to a register write's unit of work. The writer runs its whole write through <see cref="InAllocationTransactionAsync"/>
    /// and saves these with its rows in its one save and one undo step; nothing here saves. Each category is held as a leaf for
    /// that save and must hold no line items; every allocation it changes is bounded as a move's is (<see cref="CheckCategoryChangeMovesAsync"/>).
    /// The shifts are only those the engine proved change no figure in any month (<c>CategoryChangeMoves.Plan</c>), so a hidden
    /// category taking one, a payment category included, holds exactly what it held: no money goes out of sight. Writes the moves
    /// list. Never refused for want of money.
    /// </summary>
    internal async Task MoveWithCategoryChangeAsync(IReadOnlyList<Engine.BudgetMaths.AllocationShift> shifts)
    {
        if (shifts.Count == 0) return;
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Allocations move with a category change only inside the serialisable transaction.");
        foreach (var (shift, row, amount) in await CheckCategoryChangeMovesAsync(shifts))
            Put(row, shift.Month, shift.CategoryId, amount);
        await log.WriteForCategoryChangeAsync();
    }

    /// <summary>
    /// The refusals of moving allocations with a category change, asked by the write and by its previews alike, before anything is
    /// changed: each category must exist and hold no line items (held as a leaf, for a save that follows), and no allocation may go
    /// beyond the largest amount either way. Answers each shift with its stored row and the amount it would become; puts nothing.
    /// With <paramref name="hold"/> false (the planner choosing which months it excludes) no category is held.
    /// </summary>
    internal async Task<List<(Engine.BudgetMaths.AllocationShift Shift, Allocation? Row, long Amount)>> CheckCategoryChangeMovesAsync(IReadOnlyList<Engine.BudgetMaths.AllocationShift> shifts, bool hold = true)
    {
        var ids = shifts.Select(s => s.CategoryId).Distinct().ToList();
        foreach (var id in ids)
        {
            var category = await db.Set<Category>().FindAsync(id) ?? throw ApiProblem.NotFound($"There is no category with id {id}.");
            if (hold) CategoryRules.HoldAsLeaf(db, category);
            if (await CategoryRules.HasItemsAsync(db, id))
                throw ApiProblem.Conflict($"{category.Name} holds line items, so no allocation can be moved to or from it.");
        }
        var months = shifts.Select(s => s.Month.Key).Distinct().ToList();
        var rows = await db.Set<Allocation>().Where(a => months.Contains(a.Month) && ids.Contains(a.CategoryId)).ToListAsync();
        var checkedShifts = new List<(Engine.BudgetMaths.AllocationShift, Allocation?, long)>();
        foreach (var shift in shifts)
        {
            var row = rows.FirstOrDefault(a => a.Month == shift.Month.Key && a.CategoryId == shift.CategoryId);
            var amount = checked((row?.AmountCents ?? 0) + shift.Change.Cents);
            if (amount > MaxMoveCents || amount < -MaxMoveCents) throw ApiProblem.BadInput(BeyondLargestAllocation);
            checkedShifts.Add((shift, row, amount));
        }
        return checkedShifts;
    }

    /// <summary>
    /// Runs undo or redo of a step holding allocations (docs/SPEC.md 4.14), and a register write that moves allocations with a
    /// category change, in the same serialisable transaction that serialises every allocation write, from reading the present
    /// amounts to the one save.
    /// </summary>
    internal Task<T> InAllocationTransactionAsync<T>(Func<Task<T>> work) => SerialisableAsync(work);

    /// <summary>
    /// Runs a check-then-save in one serialisable database transaction, so two requests at once cannot both pass a
    /// check that only one of them should (two fund underfunded runs handing out the same Unallocated, or an undo
    /// writing over an allocation changed since its staleness check). A clash the
    /// database detects is a 409 asking to try again; nothing was saved.
    /// </summary>
    private Task<T> SerialisableAsync<T>(Func<Task<T>> work) => Infrastructure.Serialisable.RunAsync(db, work);

    /// <summary>
    /// True when the database refused the transaction because it could not be serialised (SQLSTATE 40001). The failure
    /// may come from the commit, bare, or from a save, where it arrives wrapped by EF Core and by the provider (seen on
    /// Postgres), so the whole chain of inner exceptions is searched. On sqlite a lock wait that ran out is a clash too
    /// (<see cref="IsDatabaseBusy"/>).
    /// </summary>
    internal static bool IsSerialisationClash(Exception? e)
    {
        for (var inner = e; inner is not null; inner = inner.InnerException)
            if (inner is DbException { SqlState: "40001" }) return true;
        return IsDatabaseBusy(e);
    }

    /// <summary>
    /// True when a sqlite lock wait ran out (busy, code 5, or locked, code 6) anywhere in the exception chain: bare, or
    /// wrapped by a save (docs/SPEC.md 4.33, "Several connections at once"). A clash like 40001; where nothing catches it,
    /// the API answers 409 <c>database_busy</c>.
    /// </summary>
    internal static bool IsDatabaseBusy(Exception? e)
    {
        for (; e is not null; e = e.InnerException)
            if (e is Microsoft.Data.Sqlite.SqliteException { SqliteErrorCode: 5 or 6 }) return true;
        return false;
    }

    private async Task SetAllocationInTransactionAsync(YearMonth month, Guid categoryId, AllocationInput input)
    {
        var amount = input.AllocatedCents ?? throw ApiProblem.BadInput("allocatedCents is required.");
        var category = await LeafForAllocationAsync(categoryId);

        // SPEC 4.6 (owner, 1 December 2026): never refused for want of money. Unallocated may go below zero; that
        // figure is the warning.
        var row = await db.Set<Allocation>().FirstOrDefaultAsync(a => a.Month == month.Key && a.CategoryId == categoryId);
        if (amount > (row?.AmountCents ?? 0)) RequireInSightToReceive(category);
        Put(row, month, categoryId, amount);
        await log.WriteForSaveAsync(AllocationChangeKind.Set);
        await journal.RecordAsync(UndoKind.Allocation);
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Tops up each underfunded leaf category in <see cref="UnderfundedFunding"/>'s order (critical first, then critical savings, important,
    /// then flexible, within a priority in display order). By default the purse is Unallocated: it stops when that
    /// reaches zero, the last one may be partly funded and Unallocated never goes below zero. With <c>belowZero</c> the
    /// purse is unlimited, by the person's choice: every target is funded in full and Unallocated may go below zero.
    /// Hidden categories are skipped. With <c>categoryIds</c>, only those leaves (or the line items of those categories)
    /// are funded. Every candidate not funded in full is reported as left short. With <c>fromCategoryId</c> the purse is
    /// that category's spare money (SPEC 2.2, "Spare"), checked as a move's side before anything is read; it is never a
    /// target, and its allocation goes down by the total in the same save, so Unallocated does not move.
    /// </summary>
    /// <returns>Also, with a source, the source's own Underfunded as read here (zero when not short); null without one.</returns>
    private async Task<(long Total, List<FundedCategory> Funded, List<FundedCategory> LeftShort, long? SourceUnderfunded)> FundUnderfundedInTransactionAsync(YearMonth month, FundUnderfundedInput? input)
    {
        var source = input?.FromCategoryId;
        if (source is Guid checkedSource) await LeafForAllocationAsync(checkedSource);
        var snapshot = await loader.LoadAsync();
        var computation = BudgetComputation.Run(snapshot, month);
        var view = BudgetMonthShaper.Shape(computation, BudgetMode.Now);
        var underfunded = view.Groups.SelectMany(g => g.Categories).SelectMany(c => c.Items.Count == 0 ? [c] : c.Items)
            .ToDictionary(c => c.Id, c => c.Figures.UnderfundedCents);

        var targets = UnderfundedFunding.Targets(snapshot, month, underfunded, input?.CategoryIds?.ToHashSet(), source);
        long? purse = source is Guid from ? UnderfundedFunding.FromCategory(computation, from)
            : input?.BelowZero == true ? null
            : UnderfundedFunding.FromUnallocated(computation);
        var plan = UnderfundedFunding.Plan(targets, purse);
        var funded = plan.Funded.ToList();

        if (funded.Count > 0)
        {
            var changes = funded.Select(f => (f.CategoryId, Change: f.AmountCents)).ToList();
            if (source is Guid taken) changes.Add((taken, -plan.TotalCents));
            var ids = changes.Select(c => c.CategoryId).ToList();
            var rows = await db.Set<Allocation>().Where(a => a.Month == month.Key && ids.Contains(a.CategoryId)).ToDictionaryAsync(a => a.CategoryId);
            foreach (var (id, change) in changes)
            {
                var row = rows.GetValueOrDefault(id);
                var amount = checked((row?.AmountCents ?? 0) + change);
                // Every allocation it writes is bounded as a move's is (SPEC 4.6): a target raised by below zero, and the
                // source's lowered one.
                if (amount > MaxMoveCents || amount < -MaxMoveCents) throw ApiProblem.BadInput(BeyondLargestAllocation);
                Put(row, month, id, amount);
            }
            if (source is Guid named) await log.WriteForFundFromAsync(named);
            else await log.WriteForSaveAsync(AllocationChangeKind.FundedUnderfunded);
            await journal.RecordAsync(UndoKind.Allocation);
            await db.SaveChangesAsync();
        }
        long? sourceShort = source is Guid s ? Math.Max(0, underfunded.GetValueOrDefault(s)) : null;
        return (plan.TotalCents, funded, plan.LeftShort.ToList(), sourceShort);
    }

    /// <summary>Sets one allocation; zero removes the row, so an empty month never counts as a month with data.</summary>
    internal void Put(Allocation? row, YearMonth month, Guid categoryId, long amount)
    {
        if (amount == 0)
        {
            if (row is not null) db.Remove(row);
            return;
        }
        if (row is null) db.Add(new Allocation { Month = month.Key, CategoryId = categoryId, AmountCents = amount });
        else row.AmountCents = amount;
    }
}
