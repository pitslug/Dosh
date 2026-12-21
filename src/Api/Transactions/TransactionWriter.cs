using Budgeting.Api.Accounts;
using Budgeting.Api.BankFeed;
using Budgeting.Api.Budget;
using Budgeting.Api.Categories;
using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
using Budgeting.Api.Payees;
using Budgeting.Api.Scheduled;
using Budgeting.Api.Undo;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Transactions;

/// <summary>
/// Creates, edits and deletes transactions typed in through the UI. Every public write ends in exactly one
/// SaveChanges, which EF Core runs as one database transaction: both legs of a transfer, the lines of a
/// split and any import tombstone (and the allocations a category change moves with it) are saved together or not at all.
/// The two previews run a write's code and save nothing. A rule broken part-way throws before
/// anything is saved. The internal methods for imports (<see cref="ApplyImportedAsync"/>,
/// <see cref="RemoveImportedAsync"/>) do not save: the importer composes them into its own transaction. Nor does
/// <see cref="MovePayeeAsync"/>, which a payee merge saves with the rest of the merge.
/// </summary>
public sealed class TransactionWriter(AppDbContext db, PayeeDirectory payees, UndoJournal journal, TransactionQueries queries,
    BudgetService budget, CategoryChangeAllocations follow, TimeProvider time)
{
    /// <summary>What a transaction should look like once the request is applied, before it is checked.</summary>
    private sealed class Draft
    {
        public Guid AccountId { get; set; }
        public DateOnly Date { get; set; }
        public long AmountCents { get; set; }
        public string? PayeeName { get; set; }

        /// <summary>An existing payee by id (an import's plan); <see cref="PayeeName"/> is then null.</summary>
        public Guid? PayeeId { get; set; }

        /// <summary><see cref="PayeeName"/> names a new payee, created without looking the name up (an import's plan).</summary>
        public bool CreatesPayee { get; set; }

        /// <summary>
        /// The request named the payee (a hand write's <c>payeeName</c>): a provisional payee it resolves to is confirmed
        /// (docs/SPEC.md 4.12). A payee carried over from the stored row is not named.
        /// </summary>
        public bool NamesPayee { get; set; }

        /// <summary>The budget effect of the whole transaction; for a transfer it lands on whichever leg carries it.</summary>
        public Guid? CategoryId { get; set; }

        public bool IsIncome { get; set; }
        public string Memo { get; set; } = "";
        public TransactionState State { get; set; }
        public Guid? TransferAccountId { get; set; }
        public List<SplitInput>? Splits { get; set; }
        public bool IsStartingBalance { get; set; }

        /// <summary>A copy without the transfer: how a lone leg that stays lone is judged (the plain row it is in the budget).</summary>
        public Draft AsPlainRow()
        {
            var copy = (Draft)MemberwiseClone();
            copy.TransferAccountId = null;
            return copy;
        }
    }

    private sealed record CheckedDraft(Account Account, Account? TransferAccount, bool MainLegCarriesEffect);

    /// <summary>
    /// Set by the importer for its apply only: lookups read once instead of once per row, and the tracked rows indexed once
    /// instead of walked per row (SPEC 4.11, "Cost"). The payee directory finds payees the apply adds through the same index.
    /// </summary>
    internal ImportLookups? Lookups
    {
        get => _lookups;
        set
        {
            _lookups = value;
            payees.Tracked = value?.Tracked;
        }
    }

    private ImportLookups? _lookups;

    /// <summary>The fields of a transfer leg that its partner decides.</summary>
    private readonly record struct LegShape(Guid AccountId, Guid? TransferAccountId, DateOnly Date, long AmountCents, Guid? CategoryId, bool IsIncome);

    public async Task<Guid> CreateAsync(CreateTransactionInput input)
    {
        var draft = new Draft
        {
            AccountId = input.AccountId ?? throw ApiProblem.BadInput("accountId is required."),
            Date = input.Date ?? throw ApiProblem.BadInput("date is required."),
            AmountCents = input.AmountCents ?? throw ApiProblem.BadInput("amountCents is required."),
            PayeeName = CleanName(input.PayeeName),
            NamesPayee = true,
            CategoryId = input.CategoryId,
            IsIncome = input.IsIncome ?? false,
            Memo = CleanMemo(input.Memo),
            State = input.Cleared == true ? TransactionState.Cleared : TransactionState.Uncleared,
            TransferAccountId = input.TransferAccountId,
            Splits = HandSplits(input.Splits),
        };
        // A loan payment takes the loan's payment category unless the request names one (which the check then judges).
        if (input.CategoryId is null && input.IsIncome != true) await GiveLoanPaymentCategoryAsync(draft, existing: null, pair: null);
        var checkedDraft = await CheckAsync(draft, existing: null, ShapeMode.HandNew);

        var row = new Transaction { CreatedAt = Timestamps.ToMicroseconds(DateTimeOffset.UtcNow) };
        db.Add(row);
        await ApplyAsync(row, pair: null, children: [], draft, checkedDraft, replaceSplits: true);
        await SaveRecordedAsync();
        return row.Id;
    }

    /// <summary>
    /// Applies a PATCH; returns whether it approved the row when it sent <c>approveIfReady: true</c>, otherwise null. With
    /// <c>moveAllocations: true</c> the past months' allocations follow the category change (<see cref="SaveMovingAllocationsAsync"/>).
    /// </summary>
    public async Task<bool?> UpdateAsync(Guid id, PatchBody<PatchTransactionInput> patch)
    {
        if (patch.Has("moveAllocations") && patch.Value.MoveAllocations == true)
            return await SaveMovingAllocationsAsync(() => ApplyUpdateAsync(id, patch));
        var approvedNow = await ApplyUpdateAsync(id, patch);
        // A tick (state or cleared alone) never moves allocations (owner to confirm); it says when it left some where they were.
        if (patch.Fields.All(f => f is "state" or "cleared")) AllocationsStayed = await follow.WouldMoveAsync();
        // No to the question: nothing moves; the answer still names the months the plan leaves out, from this write's own plan.
        if (patch.Has("moveAllocations")) AllocationMoves = await AppliedNothingAsync();
        await SaveRecordedAsync();
        return approvedNow;
    }

    /// <summary>
    /// What a write that sent <c>moveAllocations</c> applied of past months' allocations (docs/SPEC.md 4.4), from the plan the write
    /// itself used: the months moved (none for No) and the months left out. Null when the write sent no choice. The client words
    /// its toast only from this, never from a preview.
    /// </summary>
    public AllocationMovesView? AllocationMoves { get; private set; }

    /// <summary>
    /// The payee rule the last edit made automatically (docs/SPEC.md 4.12, "Payee rules", "Made automatically"), or null.
    /// </summary>
    public RuleMadeView? RuleMade { get; private set; }

    /// <summary>The payment the last edit taught its row's payee (docs/SPEC.md 4.24, "Learning it"), or null.</summary>
    public PaymentLearnedView? PaymentLearned { get; private set; }

    /// <summary>
    /// The answer for No: the plan's left-out months, and no month moved. A month the Yes write would have refused is not named:
    /// No moves nothing anyway, and its words offer No.
    /// </summary>
    private async Task<AllocationMovesView> AppliedNothingAsync() =>
        await follow.DescribeAsync((await follow.PendingAsync()).Plan with { Shifts = [] }, [], RefusedForm.Answer);

    /// <summary>
    /// Whether the last tick or bulk clear or unclear changed a past row's category (a loan payment given its payment category) in a
    /// way that would have moved allocations, which those writes never do (docs/SPEC.md 4.4; owner to confirm): the client says the
    /// allocations stayed where they were.
    /// </summary>
    public bool AllocationsStayed { get; private set; }

    /// <summary>
    /// The preview of a PATCH's allocations (<c>POST /transactions/{id}/allocation-moves</c>, docs/SPEC.md 4.4): runs the write's
    /// own code into the unit of work, reads what <see cref="CategoryChangeAllocations"/> would move, and throws the unit of work
    /// away; nothing is saved and no step recorded. It refuses whatever the write would refuse.
    /// </summary>
    public async Task<AllocationMovesView> PreviewUpdateAsync(Guid id, PatchBody<PatchTransactionInput> patch)
    {
        try
        {
            await ApplyUpdateAsync(id, patch);
            return await PreviewMovesAsync();
        }
        finally
        {
            db.ChangeTracker.Clear();
        }
    }

    private async Task<bool?> ApplyUpdateAsync(Guid id, PatchBody<PatchTransactionInput> patch)
    {
        var row = await FindTopLevelAsync(id);
        var input = patch.Value;
        var children = await SplitLinesOfAsync(row.Id);

        if (patch.Has("unlock"))
        {
            if (input.Unlock != true) throw ApiProblem.BadInput("unlock can only be true.");
            if (row.State == TransactionState.Reconciled) SetState(row, children, TransactionState.Cleared);
            if (patch.Fields.Count == 1) return null;
            // Unlock and save (docs/SPEC.md 4.4, owner 8 December 2026): the row, unlocked above, takes the edit in the same save
            // and the same undo step; a refusal throws the whole unit of work away, so it stays reconciled.
        }
        return await EditAsync(row, children, patch);
    }

    /// <summary>
    /// The one save of a hand write: the undo step it records lands with it or not at all (docs/SPEC.md 4.14), and old steps
    /// are pruned only after it has committed.
    /// </summary>
    private async Task SaveRecordedAsync(BulkAction? bulk = null)
    {
        await journal.RecordAsync(UndoKind.Register, whenTooLarge: TooLargeToUndo(bulk));
        await db.SaveChangesAsync();
        await journal.PruneAsync();
    }

    /// <summary>
    /// A category change that moves past months' allocations with it (owner, 5 December 2026; docs/SPEC.md 4.4 "Moving the
    /// allocations too"): the whole write, from its first read to its one save, runs in <see cref="BudgetService"/>'s serialisable
    /// transaction, as every allocation write does. <paramref name="apply"/> builds the change; the allocations it moves (judged
    /// from the unit of work by <see cref="CategoryChangeAllocations"/>, never from figures the client sent) are added by
    /// <see cref="BudgetService.MoveWithCategoryChangeAsync"/>, and the rows, the allocations and the moves list land in one save
    /// with one register step holding both. A change that moves nothing saves exactly as without. Prunes after the commit.
    /// </summary>
    private async Task<T> SaveMovingAllocationsAsync<T>(Func<Task<T>> apply, Func<Task>? save = null, BulkAction? bulk = null)
    {
        var result = await budget.InAllocationTransactionAsync(async () =>
        {
            var applied = await apply();
            // The months the write would refuse were excluded while planning, as for the preview: nothing refuses for them.
            var pending = await follow.PendingAsync();
            await budget.MoveWithCategoryChangeAsync(pending.Plan.Shifts);
            // What this write applied, from the plan it used: the answer says it, never the preview or the choice.
            AllocationMoves = await follow.DescribeAsync(pending.Plan, pending.Refused, RefusedForm.Answer);
            await journal.RecordAsync(UndoKind.Register, withAllocations: true, whenTooLarge: TooLargeToUndo(bulk));
            if (save is null) await db.SaveChangesAsync();
            else await save();
            return applied;
        });
        await journal.PruneAsync();
        return result;
    }

    /// <summary>Edits the row in the unit of work; returns whether it approved it when the patch asked (<c>approveIfReady</c>), otherwise null.</summary>
    private async Task<bool?> EditAsync(Transaction row, List<Transaction> children, PatchBody<PatchTransactionInput> patch)
    {
        var input = patch.Value;
        var approveIfReady = patch.Has("approveIfReady") && input.ApproveIfReady == true;
        if (approveIfReady && (patch.Has("cleared") || patch.Has("state")))
            throw ApiProblem.BadInput("Send approveIfReady without cleared or state: it decides the state itself.");
        var reconciled = row.State == TransactionState.Reconciled;
        if (row.IsStartingBalance && StartingBalanceChange(input, patch) is string field)
            throw ApiProblem.Conflict($"A starting balance has only a date, an amount and a memo, so its {field} cannot be set.");
        var (pair, lone) = await HandLegsAsync(row);
        // The edit is judged with the other leg as read here (its category, its state: approving or ticking a loan leg rests
        // on the cash leg's category), so the save holds that leg at the revision read: a change to it since fails the save.
        // A leg the edit leaves alone keeps its revision.
        if (pair is not null) Revisions.HoldUnchanged(db, pair, pair.Revision);
        var draft = await DraftFromRowAsync(row, pair, children);
        var locked = reconciled ? ReconciledFields.Of(row, children) : null;
        // The stored row's payee, which the lock's words name (read before the edit can change it).
        var lockedPayee = locked is not null && row.PayeeId is Guid lockedPayeeId ? (await db.Set<Payee>().FindAsync(lockedPayeeId))?.Name : null;

        if (patch.Has("accountId")) draft.AccountId = input.AccountId ?? throw ApiProblem.BadInput("accountId cannot be empty.");
        if (patch.Has("date")) draft.Date = input.Date ?? throw ApiProblem.BadInput("date cannot be empty.");
        if (patch.Has("amountCents")) draft.AmountCents = input.AmountCents ?? throw ApiProblem.BadInput("amountCents cannot be empty.");
        if (patch.Has("payeeName"))
        {
            draft.PayeeName = CleanName(input.PayeeName);
            draft.NamesPayee = true;
        }
        if (patch.Has("memo")) draft.Memo = CleanMemo(input.Memo);
        if (patch.Has("transferAccountId")) draft.TransferAccountId = input.TransferAccountId;
        if (patch.Has("splits")) draft.Splits = HandSplits(input.Splits);
        if (patch.Has("categoryId"))
        {
            draft.CategoryId = input.CategoryId;
            // Choosing a category means "not income" unless the request says otherwise.
            if (input.CategoryId is not null && !patch.Has("isIncome")) draft.IsIncome = false;
        }
        if (patch.Has("isIncome"))
        {
            draft.IsIncome = input.IsIncome ?? false;
            if (draft.IsIncome && !patch.Has("categoryId")) draft.CategoryId = null;
        }
        if (patch.Has("cleared")) draft.State = input.Cleared == true ? TransactionState.Cleared : TransactionState.Uncleared;
        if (patch.Has("state"))
        {
            draft.State = input.State switch
            {
                null => throw ApiProblem.BadInput("state cannot be empty."),
                TransactionState.Reconciled => throw ApiProblem.BadInput("Reconcile the account to lock transactions."),
                var state => state.Value,
            };
        }
        // A lone leg (owner, 5 December 2026; TransferLegs.IsLone) is the plain row it is in the budget. Unless the request names
        // the transfer itself, any edit keeps it a lone leg, judged and saved as that plain row: a category, income or splits are
        // simply its own (so a reconciled one takes a category and stays reconciled), no other leg is created, its stored transfer
        // and pair id are kept, and no row sharing its pair id is touched. Naming an account makes it a whole transfer, judged as a
        // new one (a closed account takes no new leg); null makes it a plain row, as for any transfer.
        var keepsLone = lone && !patch.Has("transferAccountId");
        var madeWhole = lone && !keepsLone && draft.TransferAccountId is not null;
        if (keepsLone && draft.AccountId != row.AccountId) throw ApiProblem.Conflict(LoneLegMoveRefusal);
        var judged = keepsLone ? draft.AsPlainRow() : draft;
        var existingShape = madeWhole ? ShapeExisting.From(row) with { TransferAccountId = null } : ShapeExisting.From(row, pair);
        // A hand write to a loan payment gives it the loan's payment category, a stored row with another category or income
        // included (owner, 4 December 2026), unless its cash leg is reconciled or the loan closed, where it keeps what is
        // stored (LoanPaymentOnWrite), or the request names a category or income itself: the check then takes only the
        // payment category, or the stored effect where the write would not give it.
        if (!patch.Has("categoryId") && !(patch.Has("isIncome") && input.IsIncome == true)) await GiveLoanPaymentCategoryAsync(judged, row, pair);
        // A reconciled row takes only a change to its budget effect: its category, income, or its existing lines' categories.
        if (locked is not null) ReconciledLock.RequireForEdit(locked, await LockedFieldsOfAsync(draft, row, children), lockedPayee);
        if (row.ImportId is not null && draft.AccountId != row.AccountId)
            throw ApiProblem.Conflict("An imported transaction stays on the account it was imported into.");

        // A hand edit of a waiting bank feed row's payee may make a payee rule (SPEC 4.12, "Made automatically"): judged on the
        // row as stored, before the edit approves it.
        var waitingFeedPayee = patch.Has("payeeName") && row.NeedsApproval && IsBankFeedRow(row) ? row.PayeeId : null;
        // Making a waiting bank row a payment may teach its payee (SPEC 4.24), judged on the row as stored likewise.
        var payeeBeforePayment = row.NeedsApproval && IsBankFeedRow(row) && row.TransferAccountId is null ? row.PayeeId : null;

        // Save on a row waiting for approval approves it when the edited row may be cleared, exactly as the tick would; a
        // row that still may not stays waiting and is saved as an ordinary edit. Only this leg changes, as with the tick.
        // The facts are loaded once for both questions: they depend on the accounts and categories named, not on the state.
        ShapeFacts? facts = null;
        var approvedNow = false;
        if (approveIfReady && row.NeedsApproval && draft.State == TransactionState.Uncleared)
        {
            facts = await ShapeFacts.LoadAsync(db, ToShape(judged, ShapeMode.HandEdit, pair), Lookups?.CategoriesWithItems, holdLeaves: true);
            if (MayClear(judged, existingShape, pair, facts))
            {
                draft.State = judged.State = TransactionState.Cleared;
                approvedNow = true;
            }
        }
        var checkedDraft = await CheckAsync(judged, row, ShapeMode.HandEdit, pair, facts, existingShape);
        var replaceSplits = patch.Has("splits");
        if (locked is not null && replaceSplits && SameLineShapes(children, draft.Splits))
        {
            // Every line keeps its amount and memo, so the lines stay the same rows and only their categories change.
            RecategoriseLines(row, children, draft.Splits!);
            replaceSplits = false;
        }
        // A lone leg made a whole transfer again gets a pair id of its own, so a row still sharing its old one stays lone.
        if (madeWhole) row.TransferPairId = null;
        await ApplyAsync(row, pair, children, draft, checkedDraft, replaceSplits);
        // The lock's decision: what the save would store, compared before it runs. The check on the draft above only answers
        // the lock's words before any other rule and before a payee is created. A refusal here throws the whole unit of
        // work away: nothing has been saved and no undo step recorded.
        if (locked is not null) ReconciledLock.RequireForEdit(locked, ReconciledFields.Of(row, await SplitLinesOfAsync(row.Id)), lockedPayee);
        if (waitingFeedPayee is Guid fromPayee && row.PayeeId is Guid toPayee && toPayee != fromPayee)
            RuleMade = await MakePayeeRuleAsync(row, fromPayee, toPayee);
        if (payeeBeforePayment is Guid payingPayee && row.AmountCents < 0 && checkedDraft is { Account.Group: AccountGroup.Cash, TransferAccount: { Group: AccountGroup.Credit or AccountGroup.Loan } paid })
            PaymentLearned = await LearnPaymentAsync(payingPayee, paid);
        return approveIfReady ? approvedNow : null;
    }

    /// <summary>A bank row: a top-level row whose import id the bank feed or a bank file gave it (docs/SPEC.md 4.18, 4.31). Edits reach top-level rows only.</summary>
    private static bool IsBankFeedRow(Transaction row) => BankRows.IsBankImportId(row.ImportId);

    /// <summary>
    /// The payee rule a hand edit makes (docs/SPEC.md 4.12, "Payee rules", "Made automatically"): when <paramref name="row"/>, a
    /// bank feed row that was waiting for approval, moved from a provisional payee to another payee, the rule equals the
    /// provisional payee's name is saved pointing to the new payee (a rule with that kind and text is changed to point there),
    /// and every other row still waiting for approval whose payee is the provisional payee moves to the new payee, with its split
    /// lines, unless it is on a closed account (undo never meets a closed account); a moved row with no budget effect of its own
    /// takes the new payee's category (<see cref="PayeeCategory.GiveToMovedAsync"/>). Changes the unit of work only, so the rule and the rows land in the edit's own save and undo step. Null, changing
    /// nothing, when the old payee is not provisional.
    /// </summary>
    private async Task<RuleMadeView?> MakePayeeRuleAsync(Transaction row, Guid fromPayeeId, Guid toPayeeId)
    {
        var from = await db.Set<Payee>().FindAsync(fromPayeeId);
        var to = await db.Set<Payee>().FindAsync(toPayeeId);
        if (from is not { IsProvisional: true } || to is null) return null;

        var key = Payee.Normalise(from.Name);
        var rule = await db.Set<PayeeRule>().FirstOrDefaultAsync(r => r.Kind == PayeeRuleKind.Equals && r.NormalisedText == key);
        if (rule is null)
        {
            rule = new PayeeRule
            {
                Kind = PayeeRuleKind.Equals, Text = from.Name, NormalisedText = key, PayeeId = to.Id,
                CreatedAt = Timestamps.ToMicroseconds(time.GetUtcNow()),
            };
            db.Add(rule);
        }
        else
        {
            rule.Text = from.Name;
            rule.PayeeId = to.Id;
        }

        var moved = await db.Set<Transaction>()
            .Where(t => t.PayeeId == fromPayeeId && t.SplitParentId == null && t.NeedsApproval && t.Id != row.Id
                && db.Set<Account>().Any(a => a.Id == t.AccountId && !a.IsClosed))
            .ToListAsync();
        var movedIds = moved.Select(t => t.Id).ToList();
        var lines = movedIds.Count == 0 ? []
            : await db.Set<Transaction>().Where(t => t.SplitParentId != null && movedIds.Contains(t.SplitParentId.Value)).ToListAsync();
        foreach (var t in moved.Concat(lines)) t.PayeeId = to.Id;
        // A moved row with no budget effect of its own takes the new payee's category, as a row arriving on it would; the edit's own
        // row counts as the payee's most recent use (it is not saved yet), so a payee the edit creates gives what the edit gave it.
        var editedLines = db.Set<Transaction>().Local.Where(t => t.SplitParentId == row.Id && db.Entry(t).State != EntityState.Deleted);
        await PayeeCategory.GiveToMovedAsync(db, moved, lines.ToLookup(t => t.SplitParentId!.Value), (to.Id, PayeeCategory.UsesOf(row, editedLines)));
        return new RuleMadeView(rule.Kind, rule.Text, to.Name, moved.Count);
    }

    /// <summary>
    /// Sets the provisional payee of a waiting bank row a person just made a payment to be that payment from now on, and confirms it
    /// (docs/SPEC.md 4.24, "Learning it"), in the edit's own save and undo step. Null, changing nothing, for a confirmed payee.
    /// </summary>
    private async Task<PaymentLearnedView?> LearnPaymentAsync(Guid payeeId, Account paid)
    {
        if (await db.Set<Payee>().FindAsync(payeeId) is not { IsProvisional: true } payee) return null;
        payee.PaymentAccountId = paid.Id;
        ProvisionalPayees.Confirm(payee);
        return new PaymentLearnedView(payee.Name, paid.Name);
    }

    public const string LoneLegMoveRefusal =
        "The other side of this transfer is missing. Choose a category for it, or the account it transfers to, before moving it to another account.";

    /// <summary>
    /// The locked fields (<see cref="ReconciledFields"/>) the edit asks for, judged before anything is applied so a locked
    /// change answers the lock's words first and creates no payee. The payee is the one the name answers to, so another name
    /// of the same payee is no change; a transfer has no payee, so its payee text is ignored as on save.
    /// </summary>
    private async Task<ReconciledFields> LockedFieldsOfAsync(Draft draft, Transaction row, List<Transaction> children)
    {
        Guid? payeeId = row.PayeeId;
        string? newPayee = null;
        if (draft.TransferAccountId is null)
        {
            var payee = draft.PayeeName is null ? null : await payees.FindAsync(draft.PayeeName);
            payeeId = payee?.Id;
            newPayee = payee is null ? draft.PayeeName : null;
        }
        // A line whose memo is the stored line's, cleaned alike, keeps the stored text (it may hold a control character from before
        // text was cleaned), so a category-only change to a reconciled split is not read as a change of its memos.
        var lines = draft.Splits?.Select((s, i) => (s.AmountCents,
            i < children.Count && SameMemo(children[i].Memo, s.Memo) ? children[i].Memo : FieldLimits.Clean(s.Memo?.Trim()) ?? "")).ToList();
        return new ReconciledFields(draft.AccountId, draft.Date, draft.AmountCents, payeeId, newPayee, draft.Memo, draft.State, row.NeedsApproval,
            draft.TransferAccountId, draft.IsStartingBalance, lines);
    }

    /// <summary>Whether the lines asked for are the stored lines, in order, apart from their categories.</summary>
    private static bool SameLineShapes(List<Transaction> children, List<SplitInput>? splits) =>
        splits is not null && children.Count == splits.Count
        && children.Zip(splits).All(p => p.First.AmountCents == p.Second.AmountCents && SameMemo(p.First.Memo, p.Second.Memo));

    /// <summary>A stored memo and a sent one are the same once both are cleaned as typed text is (<see cref="FieldLimits.Check"/>).</summary>
    private static bool SameMemo(string stored, string? sent) =>
        (FieldLimits.Clean(stored.Trim()) ?? "") == (FieldLimits.Clean(sent?.Trim()) ?? "");

    /// <summary>Gives a split's stored lines the categories asked for, in order; a holder of the parent sees the change.</summary>
    private void RecategoriseLines(Transaction row, List<Transaction> children, List<SplitInput> splits)
    {
        var changed = false;
        foreach (var (line, wanted) in children.Zip(splits))
        {
            if (line.CategoryId == wanted.CategoryId) continue;
            line.CategoryId = wanted.CategoryId;
            changed = true;
        }
        if (changed) db.Entry(row).Property(r => r.Revision).IsModified = true;
    }

    /// <summary>
    /// Deletes a row and its other leg. A reconciled row is refused with <see cref="ReconciledLock.Code"/> and the question's words
    /// (<see cref="ReconciledLock.DeleteWords"/>) unless <paramref name="unlock"/> (Unlock and delete, owner 8 December 2026): the
    /// unlock and the delete are one write and one undo step, whose undo puts the row back reconciled.
    /// </summary>
    public async Task DeleteAsync(Guid id, bool unlock = false)
    {
        var row = await FindTopLevelAsync(id);
        if (row.State == TransactionState.Reconciled && !unlock)
            throw ApiProblem.Conflict(ReconciledLock.DeleteWords(row.PayeeId is Guid payeeId ? (await db.Set<Payee>().FindAsync(payeeId))?.Name : null), ReconciledLock.Code);
        // A lone leg has no other leg: a row sharing its pair id that does not mirror it is a lone leg of its own, kept.
        var (pair, _) = await HandLegsAsync(row);
        if (pair is not null) TransactionRules.RequireNotReconciled(pair, TransactionRules.OtherLegReconciled);

        await RemoveAsync(row);
        if (pair is not null) await RemoveAsync(pair);
        await SaveRecordedAsync();
    }

    /// <summary>The code of a refusal to change a closed account's balance (docs/SPEC.md 4.4).</summary>
    public const string AccountClosedCode = "account_closed";

    /// <summary>
    /// The words of a refusal to change a closed account's balance, as undo words it. Every hand register write is refused so
    /// where its undo step is recorded (<see cref="Undo.UndoJournal"/>), the one place that sees every one of them.
    /// </summary>
    public static string AccountClosedWords(string name) => $"{name} is closed. Reopen it first.";

    /// <summary>
    /// Applies one action to many transactions. Reconciled rows are counted as skipped and left alone, except by
    /// setCategory, which changes only what <see cref="ReconciledLock"/> leaves open; rows waiting for approval that have
    /// no category are skipped when the action is clear. Transfers and split parents take no category, so setCategory
    /// leaves them alone, as it does starting balances, and counts each; setCategory to Unallocated (<c>isIncome</c>) also
    /// leaves alone, and counts, a row <see cref="TransactionShape.Check"/> refuses income on. The rows are named by ids, or for setCategory by a
    /// filter (<see cref="MatchingNowAsync"/>); either way they are loaded through the budget filter, saved once and recorded
    /// as one undo step. With <c>moveAllocations: true</c> (setCategory only) the past months' allocations follow the change
    /// (<see cref="SaveMovingAllocationsAsync"/>).
    /// </summary>
    public async Task<BulkResult> BulkAsync(BulkInput input)
    {
        if (input.MoveAllocations == true)
        {
            if (input.Action != BulkAction.SetCategory) throw ApiProblem.BadInput(MoveAllocationsNeedsSetCategory);
            BulkApplied? moved = null;
            await SaveMovingAllocationsAsync(async () => moved = await ApplyBulkAsync(input), () => SaveBulkAsync(moved!), input.Action);
            return moved!.Result(journal.LastStepId) with { AllocationMoves = AllocationMoves };
        }
        var applied = await ApplyBulkAsync(input);
        var stayed = input.Action is BulkAction.Clear or BulkAction.Unclear && await follow.WouldMoveAsync();
        var declined = input.MoveAllocations == false && input.Action == BulkAction.SetCategory ? await AppliedNothingAsync() : null;
        await SaveBulkAsync(applied, async () => await SaveRecordedAsync(input.Action));
        return applied.Result(journal.LastStepId) with { AllocationsStayed = stayed, AllocationMoves = declined };
    }

    /// <summary>
    /// The preview of a bulk setCategory's allocations (<c>POST /transactions/bulk/allocation-moves</c>, docs/SPEC.md 4.4): the
    /// write's own code, rows named by ids or by the filter with its count and fingerprint checked, into the unit of work, then
    /// what <see cref="CategoryChangeAllocations"/> would move; the unit of work is thrown away and nothing is saved.
    /// </summary>
    public async Task<AllocationMovesView> PreviewBulkAsync(BulkInput input)
    {
        if (input.Action != BulkAction.SetCategory) throw ApiProblem.BadInput(MoveAllocationsNeedsSetCategory);
        try
        {
            await ApplyBulkAsync(input);
            return await PreviewMovesAsync();
        }
        finally
        {
            db.ChangeTracker.Clear();
        }
    }

    /// <summary>
    /// A preview's answer: the moves the write would make, and the months left out. A month whose moves the write would refuse (a
    /// category holding line items, an allocation beyond the largest amount: <see cref="BudgetService.CheckCategoryChangeMovesAsync"/>)
    /// is excluded from the plan while planning (<see cref="CategoryChangeAllocations.PendingAsync"/>, which the write uses too) and
    /// listed as left out, in the refusal's own words (<see cref="CategoryChangeAllocations.RefusedWords"/>); nothing refuses for it.
    /// The caller throws the unit of work away.
    /// </summary>
    private async Task<AllocationMovesView> PreviewMovesAsync()
    {
        var pending = await follow.PendingAsync();
        return await follow.DescribeAsync(pending.Plan, pending.Refused, RefusedForm.Question);
    }

    public const string MoveAllocationsNeedsSetCategory = "Only setCategory moves allocations with it.";

    /// <summary>What a bulk action built in the unit of work, before its save.</summary>
    private sealed record BulkApplied(bool ByFilter, int Changed, int SkippedReconciled, int SkippedNoCategory, List<Guid> DeletedIds, int Unchanged,
        int SkippedTransfers, int SkippedSplits, int SkippedStarts, int SkippedNoIncome)
    {
        public BulkResult Result(Guid? stepId) => new(Changed, SkippedReconciled, SkippedNoCategory, stepId)
        {
            DeletedIds = DeletedIds, Unchanged = Unchanged, SkippedTransfers = SkippedTransfers, SkippedSplits = SkippedSplits,
            SkippedStartingBalances = SkippedStarts, SkippedNoIncome = SkippedNoIncome,
        };
    }

    /// <summary>
    /// A bulk action's one save (<paramref name="save"/>, which records the step), or the plain save when the step is already
    /// recorded. A matched row changed or gone after the filter was read is the list changing.
    /// </summary>
    private async Task SaveBulkAsync(BulkApplied applied, Func<Task>? save = null)
    {
        try
        {
            if (save is null) await db.SaveChangesAsync();
            else await save();
        }
        catch (DbUpdateConcurrencyException clash) when (applied.ByFilter && clash.Entries.All(e => e.Entity is Transaction))
        {
            // A matched row changed or went after the filter was read: the list is no longer the one counted. Any other clash
            // (the category's hold, Category.ItemsVersion) is the general 409, whose words do not say the list changed.
            throw ListChanged();
        }
    }

    private async Task<BulkApplied> ApplyBulkAsync(BulkInput input)
    {
        var action = input.Action ?? throw ApiProblem.BadInput("action is required: clear, unclear, setCategory or delete.");
        if (input.Ids is not null && input.Filter is not null) throw ApiProblem.BadInput("Send ids or filter, not both.");
        if (input.Ids is null && input.Filter is null) throw ApiProblem.BadInput("ids is required, or for setCategory a filter.");
        if (input.Filter is not null && action != BulkAction.SetCategory)
            throw ApiProblem.BadInput("Only setCategory can act on everything a filter matches. Tick the rows instead.", BulkFilterActionCode);
        if (input.Filter is not null && input.ExpectedCount is null)
            throw ApiProblem.BadInput("expectedCount is required with filter: the number of transactions the list showed.");
        if (input.Filter is not null && string.IsNullOrEmpty(input.Fingerprint))
            throw ApiProblem.BadInput(FingerprintRequired);
        Category? category = null;
        var toIncome = action == BulkAction.SetCategory && input.IsIncome == true;
        if (toIncome && input.CategoryId is not null) throw ApiProblem.BadInput(TransactionShape.IncomeWithCategoryRefusal);
        if (action == BulkAction.SetCategory && !toIncome)
        {
            category = await CategoryRules.RequireLeafAsync(db, input.CategoryId ?? throw ApiProblem.BadInput(SetCategoryNeedsTarget));
            // Judged a leaf here, so held for the save: a line item it gains before then fails the save.
            CategoryRules.HoldAsLeaf(db, category);
        }

        var matched = input.Filter is { } filter ? await MatchingNowAsync(filter, input.ExpectedCount!.Value, input.Fingerprint!) : null;
        var wanted = matched?.Keys.ToList() ?? input.Ids!.Distinct().ToList();
        // As many as the filter form, and one undo step, take (docs/SPEC.md 4.4): no more.
        if (wanted.Count > TransactionQueries.MaxPageSize)
            throw ApiProblem.BadInput(
                $"{wanted.Count.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)} transactions were sent, more than the {TransactionQueries.MaxPageSize.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)} that can be changed at once.",
                BulkTooManyCode);
        var rows = await db.Set<Transaction>().Where(t => t.SplitParentId == null && wanted.Contains(t.Id)).ToListAsync();
        if (matched is not null) HoldAsMatched(rows, matched);
        // Which rows are lone legs (TransferLegs.IsLone), one query for every wanted row: setCategory reaches them as plain rows.
        var lonePairs = action == BulkAction.SetCategory ? await LoneAmongAsync(rows) : null;
        if (category is not null) await RequireUsableOnEveryRowAsync(category, rows, lonePairs!);
        // What TransactionShape.Check reads to judge income on a row: its account, for every wanted row at once.
        var incomeAccounts = toIncome ? await ShapeAccountsOfAsync(rows) : null;

        // Every split line of every wanted row in one query: a query per row made an action on thousands of rows
        // take minutes. Sorted in memory, since sqlite cannot sort DateTimeOffset in SQL.
        var linesByParent = (await db.Set<Transaction>()
                .Where(t => t.SplitParentId != null && wanted.Contains(t.SplitParentId.Value)).ToListAsync())
            .OrderBy(t => t.CreatedAt).ToLookup(t => t.SplitParentId!.Value);
        // What TransactionShape.Check reads for the clear rule, and the accounts and legs a loan payment's category is given
        // from, for every wanted row at once (a query per row is slow).
        var facts = action is BulkAction.Clear or BulkAction.Unclear ? await BulkShapeFactsAsync(rows) : null;
        // What a delete reads for every wanted row and its other leg, in a fixed number of queries (a query per row made a
        // delete of 2,501 transfers take over half a minute).
        var deleting = action == BulkAction.Delete ? await BulkDeleteFactsAsync(rows, linesByParent) : null;
        int changed = 0, skippedReconciled = 0, skippedNoCategory = 0, unchanged = 0, skippedTransfers = 0, skippedSplits = 0, skippedStarts = 0, skippedNoIncome = 0;
        var removed = new HashSet<Guid>();
        var deletedIds = new List<Guid>();
        // The payees of the rows setCategory changes, to remember the category on once after the loop (one query for all).
        // The payees of the rows a clear approves, confirmed once after the loop if provisional (SPEC 4.12; one query for all).
        var approvedPayees = new HashSet<Guid>();

        foreach (var row in rows)
        {
            if (removed.Contains(row.Id)) continue;
            if (row.State == TransactionState.Reconciled && action != BulkAction.SetCategory)
            {
                skippedReconciled++;
                continue;
            }

            var children = linesByParent[row.Id].ToList();
            switch (action)
            {
                case BulkAction.Clear:
                    // A row with nothing to do is left alone first, so skippedNoCategory counts only rows that needed
                    // clearing and were refused (review of 3 December 2026).
                    if (row.State == TransactionState.Cleared && !row.NeedsApproval) continue;
                    // A tick is a hand write: a loan payment takes its payment category first, so it may then be cleared.
                    GiveLoanPaymentCategory(row, facts!);
                    if (!MayClearStored(row, children, facts!))
                    {
                        skippedNoCategory++;
                        continue;
                    }
                    // The decision read the other leg (its category and state), so the save holds it at the revision read.
                    if (OtherLegIn(row, facts!) is { } leg) Revisions.HoldUnchanged(db, leg, leg.Revision);
                    if (row.NeedsApproval && row.PayeeId is Guid approvedPayee) approvedPayees.Add(approvedPayee);
                    SetState(row, children, TransactionState.Cleared);
                    changed++;
                    break;

                case BulkAction.Unclear:
                    if (row.State == TransactionState.Uncleared) continue;
                    GiveLoanPaymentCategory(row, facts!);
                    SetState(row, children, TransactionState.Uncleared);
                    changed++;
                    break;

                case BulkAction.SetCategory:
                    switch (TransactionRules.SkipForBulkCategory(row, children.Count > 0, lonePairs?.Contains(row.Id) == true))
                    {
                        case BulkCategorySkip.Transfer: skippedTransfers++; continue;
                        case BulkCategorySkip.StartingBalance: skippedStarts++; continue;
                        case BulkCategorySkip.Split: skippedSplits++; continue;
                    }
                    if (toIncome)
                    {
                        if (row.IsIncome && row.CategoryId is null) { unchanged++; continue; }
                        // Income is judged by the one shape rule, on the row as it would be: anything it refuses (income off a
                        // cash account) is left alone and counted, as the other skips are.
                        if (!TransactionShape.AcceptsIncome(row, incomeAccounts!)) { skippedNoIncome++; continue; }
                        row.CategoryId = null;
                        row.IsIncome = true;
                        changed++;
                        break;
                    }
                    if (row.CategoryId == category!.Id) { unchanged++; continue; }
                    // Only the category and income flag change, which ReconciledLock leaves open. The shape rules are covered by
                    // RequireLeafAsync (a leaf), RequireUsableOnEveryRowAsync (no payment category on a card) and the skips above.
                    row.CategoryId = category.Id;
                    row.IsIncome = false;
                    changed++;
                    break;

                case BulkAction.Delete:
                    var pair = OtherLegIn(row, deleting!);
                    if (pair is not null && pair.State == TransactionState.Reconciled)
                    {
                        skippedReconciled++;
                        continue;
                    }
                    Remove(row, deleting!.Lines[row.Id], deleting.Tombstoned(row), deleting.Matches[row.Id]);
                    removed.Add(row.Id);
                    deletedIds.Add(row.Id);
                    if (pair is not null)
                    {
                        Remove(pair, deleting.Lines[pair.Id], deleting.Tombstoned(pair), deleting.Matches[pair.Id]);
                        removed.Add(pair.Id);
                    }
                    changed++;
                    break;
            }
        }

        await ProvisionalPayees.ConfirmAsync(db, approvedPayees);
        return new BulkApplied(matched is not null, changed, skippedReconciled, skippedNoCategory, deletedIds, unchanged, skippedTransfers, skippedSplits,
            skippedStarts, skippedNoIncome);
    }

    public const string SetCategoryNeedsTarget = "setCategory needs a categoryId, or isIncome: true for Unallocated.";

    /// <summary>The ids of these rows that are lone transfer legs (<see cref="TransferLegs.IsLone"/>), from one query for every row sharing their pair ids.</summary>
    private async Task<HashSet<Guid>> LoneAmongAsync(IReadOnlyList<Transaction> rows)
    {
        var legs = rows.Where(r => r.TransferAccountId is not null).ToList();
        var pairIds = legs.Where(r => r.TransferPairId is not null).Select(r => r.TransferPairId!.Value).Distinct().ToList();
        var sharing = pairIds.Count == 0 ? Enumerable.Empty<Transaction>().ToLookup(t => Guid.Empty)
            : (await db.Set<Transaction>().AsNoTracking().Where(t => t.SplitParentId == null && t.TransferPairId != null && pairIds.Contains(t.TransferPairId.Value)).ToListAsync())
                .ToLookup(t => t.TransferPairId!.Value);
        return legs.Where(r => TransferLegs.IsLone(r, r.TransferPairId is Guid pair ? sharing[pair] : [])).Select(r => r.Id).ToHashSet();
    }

    /// <summary>The accounts of these rows as <see cref="TransactionShape.Check"/> reads them, in one query.</summary>
    private async Task<Dictionary<Guid, ShapeAccount>> ShapeAccountsOfAsync(IReadOnlyList<Transaction> rows)
    {
        var ids = rows.Select(r => r.AccountId).Distinct().ToList();
        return await db.Set<Account>().Where(a => ids.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ShapeAccount.From);
    }


    public const string BulkFilterActionCode = "bulk_filter_action";
    public const string BulkTooManyCode = "bulk_too_many";
    public const string BulkCountChangedCode = "bulk_count_changed";
    public const string BulkTooLargeCode = "bulk_too_large";
    public const string BulkTooLargeToDeleteWords = "That is too many to delete at once. Delete fewer at a time.";
    public const string BulkTooLargeToChangeWords = "That is too many to change at once. Change fewer at a time.";

    /// <summary>
    /// A bulk action whose undo step would hold more rows than the largest step (<see cref="UndoJournal.MaxRows"/>, counted as the
    /// journal counts them: the rows named, their split lines, transfers' other legs, tombstones and bank match records) is refused before its save
    /// (security review, 21 December 2026; docs/SPEC.md 4.4), rather than made with no way to undo it. Ids are capped at the
    /// largest step, but a delete or a clear of transfers or splits touches more rows than it names. A single write is never
    /// refused for its size (<paramref name="bulk"/> null).
    /// </summary>
    private static Func<Exception>? TooLargeToUndo(BulkAction? bulk) => bulk is not BulkAction action ? null
        : () => ApiProblem.BadInput(action == BulkAction.Delete ? BulkTooLargeToDeleteWords : BulkTooLargeToChangeWords, BulkTooLargeCode);
    private const string FingerprintRequired = "fingerprint is required with filter: the fingerprint of the list shown.";

    /// <summary>
    /// The rows a bulk filter names: every row the All accounts read matches now (the same code reads and refuses the filter),
    /// refused when more than the screen's 5,000 match, when their number is not the count the person was shown, or when their
    /// fingerprint (<see cref="TransactionQueries.Fingerprint"/>) is not the one the read on screen gave (a row left while
    /// another joined, or a matched row changed since), so a list that changed since it was shown never changes rows they did
    /// not see.
    /// </summary>
    private async Task<Dictionary<Guid, int>> MatchingNowAsync(BulkFilter filter, int expectedCount, string fingerprint)
    {
        var ids = await queries.MatchingIdsAsync(filter.AsQuery());
        if (ids.Count > TransactionQueries.MaxPageSize)
            throw ApiProblem.BadInput(
                $"{Count(ids.Count)} transactions match, more than the {Count(TransactionQueries.MaxPageSize)} that can be changed at once. Narrow the filters first.",
                BulkTooManyCode);
        if (ids.Count != expectedCount)
            throw ApiProblem.Conflict(
                $"The list has changed since it was shown: {Count(ids.Count)} transactions match now, not {Count(expectedCount)}. Check it again before changing them.",
                BulkCountChangedCode);
        if (TransactionQueries.Fingerprint(ids) != fingerprint) throw ListChanged();
        return ids.ToDictionary(m => m.Id, m => m.Revision);

        static string Count(int n) => n.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// The filter form decides on the filter's read, so it writes with the revisions that read saw (AGENTS.md: never reload a
    /// row and save it). A matched row gone, or changed since the read, refuses now; one changed after this load fails the
    /// save, which <see cref="BulkAsync"/> answers the same way. Nothing is saved either way.
    /// </summary>
    private void HoldAsMatched(List<Transaction> rows, Dictionary<Guid, int> matched)
    {
        if (rows.Count != matched.Count) throw ListChanged();
        foreach (var row in rows)
        {
            if (row.Revision != matched[row.Id]) throw ListChanged();
            Revisions.Hold(db, row, matched[row.Id]);
        }
    }

    private static ApiProblem ListChanged() =>
        ApiProblem.Conflict("The list has changed since it was shown. Check it again before changing them.", BulkCountChangedCode);

    /// <summary>
    /// Writes a row as an import has it (SPEC 4.11, "Imported transfers"); used only by the importer, through
    /// <c>IngestService</c> for new rows. Changes the unit of work only: the caller saves, so an import can compose
    /// many of these into its one database transaction.
    /// <list type="bullet">
    /// <item><paramref name="row"/> null creates the row with <see cref="ImportedRow.ImportId"/>. Otherwise the row is
    /// changed in place: it keeps its id, account and import id, and must not be reconciled.</item>
    /// <item>A transfer's other leg is the row on the other account with the other side's own import id: the current
    /// leg, a row already here (a plain row becoming a transfer), or a new row created with that import id. Each leg
    /// takes its own side's state, approval and memo; the category or income sits on the leg that carries an effect.
    /// A side tombstoned here is refused, never brought back.</item>
    /// <item>A transfer becoming a plain row (or moving to another account) releases its former leg:
    /// <paramref name="formerOtherSide"/> null means the source no longer has it, so it is removed without a tombstone;
    /// otherwise it is unlinked and written as that plain row.</item>
    /// </list>
    /// Both legs pass <see cref="TransactionShape.Check"/> in <see cref="ShapeMode.Import"/>, a reconciled other leg is
    /// never changed, and the payee's last category is neither applied nor changed.
    /// <para>
    /// Refusals: every rule (both legs' shapes, the starting-balance and balancing-row limits, a reconciled row or leg,
    /// a side deleted here or already in another transfer, a former leg's new shape, field lengths) is checked before
    /// anything is changed, so a thrown <see cref="ApiProblem"/> leaves the unit of work as this call found it. Even so,
    /// a throw means the caller must abandon the whole unit of work: an import is all or nothing.
    /// </para>
    /// <para>
    /// A row may be touched more than once in one unit of work: rows added, changed or removed by earlier calls are seen
    /// as they now stand (a transfer's legs, a split's lines, a row found by import id). Revision holds
    /// (<see cref="Revisions.Hold"/>) are set once, when the row is first loaded.
    /// </para>
    /// </summary>
    internal async Task<Transaction> ApplyImportedAsync(Transaction? row, ImportedRow fields, ImportedRow? formerOtherSide = null, DateTimeOffset? createdAt = null)
    {
        var draft = ImportedDraft(fields);

        Transaction? pair = null;
        List<Transaction> children = [];
        if (row is not null)
        {
            RequireImportedRowKeeps(row, fields);
            // The other leg only as the one rule finds it: a row sharing the pair id that does not mirror it is never re-pointed.
            (pair, _) = await HandLegsAsync(row);
            children = await SplitLinesOfAsync(row.Id);
        }

        var checkedDraft = await CheckAsync(draft, row, ShapeMode.Import);
        var foundLeg = await CheckImportedLegsAsync(row, draft, checkedDraft, fields, pair, formerOtherSide);
        if (checkedDraft.TransferAccount is null && draft.PayeeId is Guid payeeId && await db.Set<Payee>().FindAsync(payeeId) is null)
            throw ApiProblem.Conflict("Its payee was merged or deleted here after the import was worked out. Try again.");

        // Nothing above changes the unit of work; everything below does, and nothing below refuses.
        if (row is null)
        {
            row = new Transaction { ImportId = fields.ImportId, IsStartingBalance = fields.IsStartingBalance, CreatedAt = Timestamps.ToMicroseconds(createdAt ?? DateTimeOffset.UtcNow) };
            db.Add(row);
        }
        await ApplyAsync(row, pair, children, draft, checkedDraft, replaceSplits: !SameLines(children, draft.Splits),
            new ImportApply(fields, formerOtherSide, foundLeg));
        return row;
    }

    /// <summary>The draft an imported row describes; refuses a blank or over-long import id, payee or memo.</summary>
    private static Draft ImportedDraft(ImportedRow fields)
    {
        if (string.IsNullOrWhiteSpace(fields.ImportId)) throw ApiProblem.BadInput("An imported transaction needs an importId.");
        FieldLimits.Check(fields.ImportId, FieldLimits.ImportId, "importId");
        if (fields.PayeeId is not null && fields.PayeeName is not null || fields.CreatesPayee && string.IsNullOrWhiteSpace(fields.PayeeName))
            throw new InvalidOperationException("An imported row names its payee by id, or by a name, not both.");
        if (fields.Transfer is { } side)
        {
            if (string.IsNullOrWhiteSpace(side.ImportId)) throw ApiProblem.BadInput("Each side of an imported transfer needs an importId.");
            FieldLimits.Check(side.ImportId, FieldLimits.ImportId, "importId");
            CleanMemo(side.Memo);
        }
        return new Draft
        {
            AccountId = fields.AccountId,
            Date = fields.Date,
            AmountCents = fields.AmountCents,
            PayeeName = CleanName(fields.PayeeName),
            PayeeId = fields.PayeeId,
            CreatesPayee = fields.CreatesPayee,
            CategoryId = fields.CategoryId,
            IsIncome = fields.IsIncome,
            Memo = CleanMemo(fields.Memo),
            State = fields.State,
            TransferAccountId = fields.Transfer?.AccountId,
            Splits = NormaliseSplits(fields.Splits?.ToList()),
            IsStartingBalance = fields.IsStartingBalance,
        };
    }

    /// <summary>A stored row an import changes keeps its import id, account and starting-balance flag, and is not reconciled or a split line.</summary>
    private static void RequireImportedRowKeeps(Transaction row, ImportedRow fields)
    {
        if (row.SplitParentId is not null)
            throw ApiProblem.Conflict("This is one line of a split. Change the split through its parent transaction.");
        if (row.ImportId != fields.ImportId || row.IsStartingBalance != fields.IsStartingBalance)
            throw new InvalidOperationException("An imported row keeps its import id and whether it is a starting balance.");
        if (row.AccountId != fields.AccountId)
            throw ApiProblem.Conflict("An imported transaction stays on the account it was imported into.");
        TransactionRules.RequireNotReconciled(row);
    }

    /// <summary>
    /// Every refusal about the other leg, made before anything changes: a former leg that is reconciled, or whose new
    /// plain shape is refused; a kept reconciled leg that would change; a row found by the other side's import id that
    /// is the row itself, a split line, a starting balance, a balancing row, reconciled, or already in another transfer;
    /// a side deleted here; and the other leg's own shape. Returns the row found by import id to reuse as the leg, or
    /// null when the leg is kept or is to be created.
    /// </summary>
    private async Task<Transaction?> CheckImportedLegsAsync(
        Transaction? row, Draft draft, CheckedDraft checkedDraft, ImportedRow fields, Transaction? pair, ImportedRow? formerOtherSide)
    {
        var side = fields.Transfer;
        var keep = side is not null && pair is not null && pair.AccountId == side.AccountId && pair.ImportId == side.ImportId;
        if (pair is not null && !keep)
        {
            TransactionRules.RequireNotReconciled(pair, TransactionRules.OtherLegReconciled);
            if (formerOtherSide is not null)
            {
                if (formerOtherSide.Transfer is not null || formerOtherSide.ImportId != pair.ImportId || formerOtherSide.AccountId != pair.AccountId)
                    throw new InvalidOperationException("A former leg of a transfer is written as a plain row with its own import id and account.");
                RequireImportedRowKeeps(pair, formerOtherSide);
                await CheckAsync(ImportedDraft(formerOtherSide), pair, ShapeMode.Import);
            }
        }
        if (side is null) return null;

        Transaction? found = null;
        if (keep)
        {
            var mainLegCarries = checkedDraft.MainLegCarriesEffect;
            var wanted = (new LegShape(side.AccountId, draft.AccountId, draft.Date, -draft.AmountCents,
                mainLegCarries ? null : draft.CategoryId, !mainLegCarries && draft.IsIncome), side.State, side.NeedsApproval, CleanMemo(side.Memo), (Guid?)null);
            if (pair!.State == TransactionState.Reconciled && (Shape(pair), pair.State, pair.NeedsApproval, pair.Memo, pair.PayeeId) != wanted)
                throw ApiProblem.Conflict(TransactionRules.OtherLegReconciled);
        }
        else if ((found = await FindImportedAsync(side.AccountId, side.ImportId)) is not null)
        {
            if (ReferenceEquals(found, row) || found.SplitParentId is not null)
                throw ApiProblem.Conflict("A transfer's two sides must be two different transactions.");
            if (found.IsStartingBalance || found.IsBalancing)
                throw ApiProblem.Conflict("The other side of this transfer is a starting balance or a balancing transaction, so it cannot be part of a transfer.");
            if (found.TransferPairId is not null)
                throw ApiProblem.Conflict("The other side of this transfer is already part of another transfer.");
            TransactionRules.RequireNotReconciled(found, TransactionRules.OtherLegReconciled);
        }
        else if (await IsTombstonedAsync(side.AccountId, side.ImportId))
        {
            throw ApiProblem.Conflict("The other side of this transfer was deleted here, so it is not brought back.");
        }

        await CheckOtherSideAsync(draft, side, keep ? pair : found);
        return found;
    }

    /// <summary>
    /// Removes an imported row the source no longer has, with its split lines and, for a transfer, its other leg,
    /// without writing a tombstone: a tombstone records a person's delete (SPEC 4.11, "Gone from YNAB"). A reconciled
    /// row or leg is refused. Changes the unit of work only; the caller saves.
    /// <para>
    /// Refusals are checked before anything is removed, so a thrown <see cref="ApiProblem"/> leaves the unit of work as
    /// this call found it; even so, a throw means the caller must abandon the whole unit of work. A row added or changed
    /// earlier in the unit of work may be removed: its other leg and split lines are found as they now stand.
    /// </para>
    /// </summary>
    internal async Task RemoveImportedAsync(Transaction row)
    {
        if (row.SplitParentId is not null)
            throw ApiProblem.Conflict("This is one line of a split. Change the split through its parent transaction.");
        TransactionRules.RequireNotReconciled(row);
        // A row sharing its pair id that does not mirror it is a lone leg of its own: never removed with it.
        var (pair, _) = await HandLegsAsync(row);
        if (pair is not null) TransactionRules.RequireNotReconciled(pair, TransactionRules.OtherLegReconciled);
        await RemoveWithoutTombstoneAsync(row);
        if (pair is not null) await RemoveWithoutTombstoneAsync(pair);
    }

    /// <summary>The row on this account with this import id, counting rows added and leaving out rows removed in this unit of work.</summary>
    internal async Task<Transaction?> FindImportedAsync(Guid accountId, string importId)
    {
        var local = Lookups is { } lookups
            ? lookups.Tracked.Imported(accountId, importId)
            : db.Set<Transaction>().Local.FirstOrDefault(t => t.AccountId == accountId && t.ImportId == importId && db.Entry(t).State != EntityState.Deleted);
        if (local is not null) return local;
        if (Lookups?.MayBeStored(accountId, importId) == false) return null;
        var stored = await db.Set<Transaction>().FirstOrDefaultAsync(t => t.AccountId == accountId && t.ImportId == importId);
        return stored is null || db.Entry(stored).State == EntityState.Deleted ? null : stored;
    }

    /// <summary>Whether a person deleted the row with this import id on this account (a tombstone stored or added in this unit of work).</summary>
    internal async Task<bool> IsTombstonedAsync(Guid accountId, string importId) =>
        (Lookups?.Tracked.TombstoneAdded(accountId, importId)
            ?? db.Set<ImportTombstone>().Local.Any(t => t.AccountId == accountId && t.ImportId == importId && db.Entry(t).State == EntityState.Added))
        || (Lookups?.StoredTombstone(accountId, importId) ?? await db.Set<ImportTombstone>().AnyAsync(t => t.AccountId == accountId && t.ImportId == importId));

    /// <summary>The other leg of an imported transfer must be valid from its own side too: its own state decides whether it may be uncategorised.</summary>
    private async Task CheckOtherSideAsync(Draft draft, ImportedTransferSide side, Transaction? existing)
    {
        var shape = new ShapeDraft(side.AccountId, draft.AccountId, -draft.AmountCents, draft.CategoryId, draft.IsIncome, side.State, null,
            existing?.IsStartingBalance ?? false) { OtherLeg = OtherLeg.JudgedOnItsOwn };
        (await ShapeFacts.LoadAsync(db, shape, Lookups?.CategoriesWithItems)).Require(shape, ShapeMode.Import, existing is null ? null : ShapeExisting.From(existing));
    }

    /// <summary>Whether the stored split lines already are the lines asked for, so an unchanged split keeps its rows.</summary>
    private static bool SameLines(List<Transaction> children, List<SplitInput>? splits)
    {
        static string Key(Guid? categoryId, long amount, string memo) => $"{categoryId}|{amount}|{memo}";
        var stored = children.Select(c => Key(c.CategoryId, c.AmountCents, c.Memo)).Order(StringComparer.Ordinal);
        var wanted = (splits ?? []).Select(s => Key(s.CategoryId, s.AmountCents ?? 0, CleanMemo(s.Memo))).Order(StringComparer.Ordinal);
        return stored.SequenceEqual(wanted);
    }

    /// <summary>
    /// Checks the draft against every rule (<see cref="TransactionShape.Check"/>, after the date bounds) and returns the
    /// accounts it names. A refusal is thrown as the problem the write paths have always answered with.
    /// </summary>
    /// <param name="pair">A stored transfer's other leg (by hand: a kept leg keeps its state, so the draft is judged with it).</param>
    /// <param name="loaded">Facts already loaded for this draft's accounts and categories, or null to load them.</param>
    /// <param name="existingShape">The stored row as the check reads it, when not the stored row and its leg (a lone leg made whole is a new transfer).</param>
    private async Task<CheckedDraft> CheckAsync(Draft draft, Transaction? existing, ShapeMode mode, Transaction? pair = null, ShapeFacts? loaded = null,
        ShapeExisting? existingShape = null)
    {
        DateBounds.Check(draft.Date, "date");
        var shape = ToShape(draft, mode, pair);
        var facts = loaded ?? await ShapeFacts.LoadAsync(db, shape, Lookups?.CategoriesWithItems, holdLeaves: mode is not (ShapeMode.Import or ShapeMode.Ingest));
        facts.Require(shape, mode, existingShape ?? (existing is null ? null : ShapeExisting.From(existing, pair)));
        var account = facts.AccountRows[draft.AccountId];
        var other = draft.TransferAccountId is Guid otherId ? facts.AccountRows[otherId] : null;
        return new CheckedDraft(account, other, other is null || TransactionRules.LegCarriesBudgetEffect(account.Group, other.Group));
    }

    /// <summary>
    /// Gives a hand-written loan payment (<see cref="TransactionRules.IsLoanPayment"/>) the loan's payment category, in place
    /// of whatever the draft had, other category or income included (owner, 4 December 2026), when
    /// <see cref="TransactionShape.LoanPaymentOnWrite"/> says the write gives it; otherwise the draft keeps the stored effect.
    /// Leaves any other draft alone; an account that is not found is left for the check to refuse.
    /// </summary>
    private async Task GiveLoanPaymentCategoryAsync(Draft draft, Transaction? existing, Transaction? pair)
    {
        if (draft.TransferAccountId is not Guid otherId) return;
        if (await db.Set<Account>().FindAsync(draft.AccountId) is not { } account || await db.Set<Account>().FindAsync(otherId) is not { } other) return;
        var rule = TransactionShape.LoanPaymentOnWrite(ShapeAccount.From(account), ShapeAccount.From(other), existing is null ? null : ShapeExisting.From(existing, pair));
        if (rule is not { Gives: true }) return;
        draft.CategoryId = rule.Payment;
        draft.IsIncome = false;
    }

    /// <summary>
    /// The bulk form of <see cref="GiveLoanPaymentCategoryAsync"/>: a stored loan payment's cash leg (the row, or its other leg
    /// among the facts' tracked legs) takes the loan's payment category, only where <see cref="TransactionShape.LoanPaymentOnWrite"/>
    /// says the write gives it (never on a reconciled cash leg or a closed loan). A changed leg is saved with the revision it
    /// was loaded at, as any tracked change is. A lone leg (<see cref="TransferLegs.IsLone"/>) is the plain row it is, not a loan
    /// payment, and is left alone.
    /// </summary>
    private static void GiveLoanPaymentCategory(Transaction row, BulkShapeFacts facts)
    {
        if (row.TransferAccountId is not Guid otherId || IsLoneIn(row, facts)) return;
        var pair = OtherLegIn(row, facts);
        var rule = TransactionShape.LoanPaymentOnWrite(facts.Accounts[row.AccountId], facts.Accounts[otherId], ShapeExisting.From(row, pair));
        if (rule is not { Gives: true }) return;
        var cashLeg = facts.Accounts[row.AccountId].Group == AccountGroup.Cash ? row : pair;
        if (cashLeg is null || (cashLeg.CategoryId == rule.Payment && !cashLeg.IsIncome)) return;
        cashLeg.CategoryId = rule.Payment;
        cashLeg.IsIncome = false;
    }

    /// <summary>Whether <see cref="TransactionShape.Check"/> would accept the edited draft as Cleared (the tick's rule).</summary>
    private static bool MayClear(Draft draft, ShapeExisting existing, Transaction? pair, ShapeFacts facts)
    {
        var shape = ToShape(draft, ShapeMode.HandEdit, pair) with { State = TransactionState.Cleared };
        return TransactionShape.Check(shape, ShapeMode.HandEdit, facts.Accounts, facts.Categories, existing) is null;
    }

    /// <summary>
    /// The draft as <see cref="TransactionShape.Check"/> reads it. Its other leg: none for a plain row; for an import, each
    /// side judged on its own (<see cref="CheckOtherSideAsync"/> checks the other); by hand, a kept leg with its state, or a
    /// new or replaced leg, which starts uncleared.
    /// </summary>
    private static ShapeDraft ToShape(Draft draft, ShapeMode mode, Transaction? pair) =>
        new(draft.AccountId, draft.TransferAccountId, draft.AmountCents, draft.CategoryId, draft.IsIncome, draft.State, draft.Splits, draft.IsStartingBalance)
        {
            OtherLeg = draft.TransferAccountId is null ? OtherLeg.None
                : mode is ShapeMode.Import or ShapeMode.Ingest ? OtherLeg.JudgedOnItsOwn
                : pair is not null && pair.AccountId == draft.TransferAccountId ? OtherLeg.Kept(pair.State)
                : OtherLeg.StartsUncleared,
        };

    /// <summary>
    /// What <see cref="TransactionShape.Check"/> reads for a bulk clear: every account the rows touch, every category, and the
    /// legs of every transfer the rows are part of, tracked, by pair id.
    /// </summary>
    private sealed record BulkShapeFacts(IReadOnlyDictionary<Guid, ShapeAccount> Accounts, IReadOnlyDictionary<Guid, ShapeCategory> Categories,
        ILookup<Guid, Transaction> Legs);

    /// <summary>The facts for every wanted row of a bulk clear, in four queries whatever the number of rows.</summary>
    private async Task<BulkShapeFacts> BulkShapeFactsAsync(IReadOnlyList<Transaction> rows)
    {
        var accountIds = rows.Select(r => r.AccountId).Concat(rows.Where(r => r.TransferAccountId is not null).Select(r => r.TransferAccountId!.Value))
            .Distinct().ToList();
        var accounts = (await db.Set<Account>().AsNoTracking().Where(a => accountIds.Contains(a.Id)).ToListAsync())
            .ToDictionary(a => a.Id, ShapeAccount.From);
        var parents = (await db.Set<Category>().Where(c => c.ParentId != null).Select(c => c.ParentId!.Value).Distinct().ToListAsync()).ToHashSet();
        var categories = (await db.Set<Category>().AsNoTracking().ToListAsync())
            .ToDictionary(c => c.Id, c => ShapeCategory.From(c, parents.Contains(c.Id)));
        // Every leg of the rows' transfers in one query, tracked, so a leg is the unit of work's own instance (one query per
        // leg made a large clear slow; review of 3 December 2026).
        var pairIds = rows.Where(r => r.TransferPairId is not null).Select(r => r.TransferPairId!.Value).Distinct().ToList();
        var legs = pairIds.Count == 0 ? []
            : await db.Set<Transaction>().Where(t => t.TransferPairId != null && pairIds.Contains(t.TransferPairId.Value)).ToListAsync();
        return new BulkShapeFacts(accounts, categories, legs.ToLookup(t => t.TransferPairId!.Value));
    }

    /// <summary>
    /// What a bulk delete reads, for every wanted row and every row sharing their pair ids, tracked: those rows by pair id, their
    /// split lines by parent (in the order entered), the (account, import id) pairs already holding a tombstone, and the bank
    /// match records by transaction.
    /// </summary>
    private sealed record BulkDeleteFacts(ILookup<Guid, Transaction> Sharing, ILookup<Guid, Transaction> Lines,
        HashSet<(Guid AccountId, string ImportId)> StoredTombstones, ILookup<Guid, BankMatch> Matches)
    {
        /// <summary>Whether the row's import id already has its tombstone stored (as <see cref="RemoveAsync"/> asks the database).</summary>
        public bool Tombstoned(Transaction row) => row.ImportId is string importId && StoredTombstones.Contains((row.AccountId, importId));
    }

    /// <summary>
    /// The facts for every wanted row of a bulk delete and its other leg, in at most four queries whatever the number of rows.
    /// <paramref name="wantedLines"/> are the wanted rows' split lines, already read.
    /// </summary>
    private async Task<BulkDeleteFacts> BulkDeleteFactsAsync(IReadOnlyList<Transaction> rows, ILookup<Guid, Transaction> wantedLines)
    {
        var pairIds = rows.Where(r => r.TransferPairId is not null).Select(r => r.TransferPairId!.Value).Distinct().ToList();
        var sharing = pairIds.Count == 0 ? []
            : await db.Set<Transaction>().Where(t => t.TransferPairId != null && pairIds.Contains(t.TransferPairId.Value)).ToListAsync();
        var wantedIds = rows.Select(r => r.Id).ToHashSet();
        var others = sharing.Where(t => t.SplitParentId is null && !wantedIds.Contains(t.Id)).Select(t => t.Id).Distinct().ToList();
        var otherLines = others.Count == 0 ? []
            : await db.Set<Transaction>().Where(t => t.SplitParentId != null && others.Contains(t.SplitParentId.Value)).ToListAsync();
        // Sorted in memory, since sqlite cannot sort DateTimeOffset in SQL.
        var lines = rows.SelectMany(r => wantedLines[r.Id]).Concat(otherLines).OrderBy(t => t.CreatedAt).ToLookup(t => t.SplitParentId!.Value);

        var candidates = rows.Concat(sharing.Where(t => t.SplitParentId is null)).DistinctBy(t => t.Id).ToList();
        var imported = candidates.Where(t => t.ImportId is not null).ToList();
        var importIds = imported.Select(t => t.ImportId!).Distinct().ToList();
        var accountIds = imported.Select(t => t.AccountId).Distinct().ToList();
        var stored = importIds.Count == 0 ? []
            : await db.Set<ImportTombstone>().AsNoTracking().Where(t => importIds.Contains(t.ImportId) && accountIds.Contains(t.AccountId))
                .Select(t => new { t.AccountId, t.ImportId }).ToListAsync();
        // Only a bank feed row can be a match (docs/SPEC.md 4.19).
        var bankIds = candidates.Where(BankMatching.IsBankRow).Select(t => t.Id).ToList();
        var matches = bankIds.Count == 0 ? [] : await db.Set<BankMatch>().Where(m => bankIds.Contains(m.TransactionId)).ToListAsync();
        return new BulkDeleteFacts(sharing.ToLookup(t => t.TransferPairId!.Value), lines,
            stored.Select(t => (t.AccountId, t.ImportId)).ToHashSet(), matches.ToLookup(m => m.TransactionId));
    }

    /// <summary>
    /// The other leg a bulk delete removes with a row, by the rule <see cref="HandLegsAsync"/> keeps, among the delete facts'
    /// tracked rows as the unit of work now stands (a row already removed by this delete is not one): a transfer leg's
    /// partner (<see cref="TransferLegs.PartnerOf"/>; none for a lone leg), and for a row that is not a transfer leg the row
    /// sharing its pair id, as <see cref="OtherLegAsync"/> gives it.
    /// </summary>
    private Transaction? OtherLegIn(Transaction row, BulkDeleteFacts facts)
    {
        if (row.TransferPairId is not Guid pairId) return null;
        var sharing = facts.Sharing[pairId].Where(t => !ReferenceEquals(t, row) && db.Entry(t).State != EntityState.Deleted).ToList();
        return row.TransferAccountId is null ? sharing.FirstOrDefault() : TransferLegs.PartnerOf(row, sharing);
    }

    /// <summary>
    /// The other leg of a transfer row among the bulk facts' tracked legs (<see cref="TransferLegs.PartnerOf"/>), or null for a
    /// row that is not a transfer or is a lone leg. Bulk clear holds it at the revision read when it clears the row.
    /// </summary>
    private static Transaction? OtherLegIn(Transaction row, BulkShapeFacts facts) =>
        row.TransferPairId is Guid pairId ? TransferLegs.PartnerOf(row, facts.Legs[pairId]) : null;

    /// <summary>Whether a row is a lone transfer leg (<see cref="TransferLegs.IsLone"/>) among the bulk facts' tracked legs.</summary>
    private static bool IsLoneIn(Transaction row, BulkShapeFacts facts) =>
        TransferLegs.IsLone(row, row.TransferPairId is Guid pairId ? facts.Legs[pairId] : []);

    /// <summary>
    /// Whether a stored row may be cleared, by <see cref="TransactionShape.Check"/> as a hand edit to Cleared, as the tick
    /// judges it (<see cref="MayClear"/>). A transfer leg is judged as the whole transfer: the category or income
    /// either leg carries, and its other leg (<see cref="OtherLegIn"/>) kept with its state; a lone leg as the plain row it is. Bulk clear skips a row this
    /// refuses rather than refusing the request; only a missing category can stop a row saved through the rules.
    /// </summary>
    private static bool MayClearStored(Transaction row, IReadOnlyList<Transaction> children, BulkShapeFacts facts)
    {
        var pair = OtherLegIn(row, facts);
        // A lone leg is judged as the plain row it is in the budget (TransferLegs.IsLone).
        var transferAccountId = IsLoneIn(row, facts) ? null : row.TransferAccountId;
        var draft = new ShapeDraft(row.AccountId, transferAccountId, row.AmountCents, row.CategoryId ?? pair?.CategoryId,
            row.IsIncome || (pair?.IsIncome ?? false), TransactionState.Cleared,
            children.Count == 0 ? null : children.Select(c => new SplitInput(c.CategoryId, c.AmountCents, c.Memo)).ToList(), row.IsStartingBalance)
        {
            IsBalancing = row.IsBalancing,
            OtherLeg = transferAccountId is null ? OtherLeg.None : pair is null ? OtherLeg.StartsUncleared : OtherLeg.Kept(pair.State),
        };
        return TransactionShape.Check(draft, ShapeMode.HandEdit, facts.Accounts, facts.Categories, ShapeExisting.From(row, pair)) is null;
    }

    /// <summary>What an imported write adds to <see cref="ApplyAsync"/>: the source's own fields for both legs, and what
    /// becomes of a former other leg (null: the source no longer has it, so it is removed without a tombstone).</summary>
    private sealed record ImportApply(ImportedRow Fields, ImportedRow? FormerOtherSide, Transaction? FoundLeg);

    private async Task ApplyAsync(
        Transaction row, Transaction? pair, List<Transaction> children, Draft draft, CheckedDraft checkedDraft, bool replaceSplits,
        ImportApply? import = null)
    {
        var isTransfer = checkedDraft.TransferAccount is not null;
        var mainLegCarries = !isTransfer || checkedDraft.MainLegCarriesEffect;

        // A transfer has no payee; nor does a lone leg kept lone (its draft still names the transfer, its check did not).
        Payee? payee = isTransfer || draft.TransferAccountId is not null ? null : await PayeeOfAsync(draft);

        row.AccountId = draft.AccountId;
        row.Date = draft.Date;
        row.AmountCents = draft.AmountCents;
        row.Memo = draft.Memo;
        row.PayeeId = payee?.Id;
        row.CategoryId = mainLegCarries ? draft.CategoryId : null;
        row.IsIncome = mainLegCarries && draft.IsIncome;
        row.TransferAccountId = draft.TransferAccountId;

        var lines = children;
        if (replaceSplits)
        {
            foreach (var old in children) db.Remove(old);
            lines = (draft.Splits ?? []).Select((s, i) => new Transaction
            {
                SplitParentId = row.Id,
                CategoryId = s.CategoryId,
                AmountCents = s.AmountCents!.Value,
                Memo = CleanMemo(s.Memo),
                // Keeps the lines in the order they were entered (microseconds survive on Postgres).
                CreatedAt = row.CreatedAt.AddMicroseconds(i + 1),
            }).ToList();
            db.AddRange(lines);
            // A holder of the parent row (an undo step, an import plan) sees a split arrive or change under it.
            if (db.Entry(row).State != EntityState.Added && (children.Count > 0 || lines.Count > 0))
                db.Entry(row).Property(r => r.Revision).IsModified = true;
        }
        foreach (var line in lines)
        {
            line.AccountId = row.AccountId;
            line.Date = row.Date;
            line.PayeeId = row.PayeeId;
        }
        if (import is null)
        {
            // A provisional payee is confirmed when a person names it, or when this write approves a row naming it (SPEC 4.12).
            var approves = row.NeedsApproval && draft.State != TransactionState.Uncleared;
            if (draft.NamesPayee || approves) ProvisionalPayees.Confirm(payee);
            SetState(row, lines, draft.State);
        }
        else
        {
            // The importer landing a row on a provisional payee confirms it (SPEC 4.12): only the bank feed, which never comes
            // here, leaves one provisional. The payee is tracked (ImportLookups), so this costs no query.
            ProvisionalPayees.Confirm(payee);
            // An import sets approval as the source has it: there a row can be approved and still uncleared.
            foreach (var t in lines.Prepend(row))
            {
                t.State = draft.State;
                t.NeedsApproval = import.Fields.NeedsApproval;
            }
        }

        await ApplyOtherLegAsync(row, pair, draft, mainLegCarries, isTransfer, import);
    }

    /// <summary>
    /// Keeps, moves, creates or removes the other leg so the pair always mirrors this row. By hand, a leg that goes is
    /// deleted as a person's delete (with its tombstone), unless it is a bank feed row, which stays as the bank's own plain row
    /// (<see cref="KeepBankLegAsync"/>), and a new leg starts uncleared. For an import the leg is the
    /// row with the other side's own import id (kept, found here, or created with it) and takes that side's own state,
    /// approval and memo; a former leg the source no longer has is removed without a tombstone, and one it still has
    /// becomes the plain row the caller describes.
    /// </summary>
    private async Task ApplyOtherLegAsync(Transaction row, Transaction? pair, Draft draft, bool mainLegCarries, bool isTransfer, ImportApply? import)
    {
        var side = import?.Fields.Transfer;
        var keep = isTransfer && pair is not null && pair.AccountId == draft.TransferAccountId && (side is null || pair.ImportId == side.ImportId);
        if (pair is not null && !keep)
        {
            TransactionRules.RequireNotReconciled(pair, TransactionRules.OtherLegReconciled);
            if (import is null && BankMatching.IsBankRow(pair)) await KeepBankLegAsync(pair);
            else if (import is null) await RemoveAsync(pair);
            else await ReleaseFormerLegAsync(pair, import.FormerOtherSide);
        }
        if (!isTransfer)
        {
            // A lone leg kept lone keeps its transfer and pair id as stored; a plain row has neither.
            if (draft.TransferAccountId is null) row.TransferPairId = null;
            return;
        }

        var leg = keep ? pair! : side is null ? NewLeg(row) : await ImportedLegAsync(row, side, import!.FoundLeg);
        var before = (Shape(leg), leg.State, leg.NeedsApproval, leg.Memo);
        var lockedBefore = ReconciledFields.Of(leg);
        var wasReconciled = leg.State == TransactionState.Reconciled;
        leg.AccountId = draft.TransferAccountId!.Value;
        leg.TransferAccountId = row.AccountId;
        leg.Date = row.Date;
        leg.AmountCents = -row.AmountCents;
        leg.CategoryId = mainLegCarries ? null : draft.CategoryId;
        leg.IsIncome = !mainLegCarries && draft.IsIncome;
        leg.PayeeId = null;
        if (side is not null)
        {
            leg.State = side.State;
            leg.NeedsApproval = side.NeedsApproval;
            leg.Memo = CleanMemo(side.Memo);
        }
        // By hand a reconciled leg takes a change to the transfer's category or income only (ReconciledLock); an import
        // changes nothing on it.
        if (keep && wasReconciled && import is null)
            ReconciledLock.Require(lockedBefore, ReconciledFields.Of(leg), TransactionRules.OtherLegReconciled);
        else if (keep && wasReconciled && (Shape(leg), leg.State, leg.NeedsApproval, leg.Memo) != before)
            throw ApiProblem.Conflict(TransactionRules.OtherLegReconciled);

        var fresh = row.TransferPairId is null;
        row.TransferPairId ??= Guid.NewGuid();
        leg.TransferPairId = row.TransferPairId;
        Lookups?.Tracked.Paired(row, leg, fresh);
    }

    /// <summary>
    /// The other side of an imported transfer, by its own import id: the row already here (<paramref name="found"/>,
    /// checked by <see cref="CheckImportedLegsAsync"/>; a plain row becoming a leg loses its split lines), or a new row
    /// carrying that import id. Nothing is created without its import id, so no side is counted twice.
    /// </summary>
    private async Task<Transaction> ImportedLegAsync(Transaction row, ImportedTransferSide side, Transaction? found)
    {
        if (found is not null)
        {
            foreach (var line in await SplitLinesOfAsync(found.Id)) db.Remove(line);
            return found;
        }
        var leg = new Transaction { ImportId = side.ImportId, CreatedAt = row.CreatedAt };
        db.Add(leg);
        return leg;
    }

    /// <summary>
    /// A former leg of an imported transfer: removed without a tombstone when the source no longer has it, otherwise
    /// unlinked and written as the plain row the source has.
    /// </summary>
    private async Task ReleaseFormerLegAsync(Transaction leg, ImportedRow? asPlain)
    {
        if (asPlain is null)
        {
            await RemoveWithoutTombstoneAsync(leg);
            return;
        }
        if (asPlain.Transfer is not null || asPlain.ImportId != leg.ImportId || asPlain.AccountId != leg.AccountId)
            throw new InvalidOperationException("A former leg of a transfer is written as a plain row with its own import id and account.");
        leg.TransferPairId = null;
        leg.TransferAccountId = null;
        await ApplyImportedAsync(leg, asPlain);
    }

    /// <summary>
    /// A bank feed row that was the other leg of a transfer a hand edit dropped (docs/SPEC.md 4.24, "Getting out of it"): the bank
    /// still has it, so it stays, as the bank's own plain row waiting for approval, its import id and amount kept. A match's
    /// record goes with the match, and the row takes the bank's date, payee name (a payee rule's payee, or the name's, or a provisional
    /// one, as a row arriving does) and memo from it. No tombstone. Changes the unit of work only.
    /// </summary>
    private async Task KeepBankLegAsync(Transaction leg)
    {
        leg.TransferAccountId = null;
        leg.TransferPairId = null;
        leg.CategoryId = null;
        leg.IsIncome = false;
        leg.State = TransactionState.Uncleared;
        leg.NeedsApproval = true;
        if (await db.Set<BankMatch>().SingleOrDefaultAsync(m => m.TransactionId == leg.Id) is not { } match) return;
        db.Remove(match);
        leg.Date = match.BankDate;
        leg.Memo = match.BankMemo ?? "";
        if (string.IsNullOrWhiteSpace(match.BankPayeeName)) return;
        var payee = PayeeRules.Match(match.BankPayeeName, await db.Set<PayeeRule>().ToListAsync()) is { } rule
            ? await db.Set<Payee>().FindAsync(rule.PayeeId)
            : await payees.FindAsync(match.BankPayeeName) ?? payees.CreateNew(match.BankPayeeName, provisional: true);
        leg.PayeeId = payee?.Id;
    }

    private Transaction NewLeg(Transaction row)
    {
        // The other account's bank has not shown the money yet, so its leg starts uncleared.
        var leg = new Transaction { State = TransactionState.Uncleared, CreatedAt = row.CreatedAt };
        db.Add(leg);
        return leg;
    }

    private static LegShape Shape(Transaction t) => new(t.AccountId, t.TransferAccountId, t.Date, t.AmountCents, t.CategoryId, t.IsIncome);

    /// <summary>
    /// Sets the state on a row and its split lines: the one place a hand write does. Clearing a row is what approves it; marking
    /// a bank feed row not cleared puts it back to waiting for approval, because the bank still has it (docs/SPEC.md 4.20). A row
    /// already Uncleared keeps its approval.
    /// </summary>
    private static void SetState(Transaction row, IEnumerable<Transaction> lines, TransactionState state)
    {
        var waitsAgain = state == TransactionState.Uncleared && row.State != TransactionState.Uncleared && BankMatching.IsBankRow(row);
        foreach (var t in lines.Prepend(row))
        {
            t.State = state;
            if (state != TransactionState.Uncleared) t.NeedsApproval = false;
            else if (waitsAgain) t.NeedsApproval = true;
        }
    }

    /// <summary>Removes a row and its split lines; an imported row leaves a tombstone so it is never imported again.</summary>
    private async Task RemoveAsync(Transaction row)
    {
        var lines = await SplitLinesOfAsync(row.Id);
        var tombstoned = row.ImportId is string importId
            && await db.Set<ImportTombstone>().AnyAsync(t => t.AccountId == row.AccountId && t.ImportId == importId);
        var matches = BankMatching.IsBankRow(row) ? await db.Set<BankMatch>().Where(m => m.TransactionId == row.Id).ToListAsync() : [];
        Remove(row, lines, tombstoned, matches);
    }

    /// <summary>
    /// Removes a row and its split lines, from what was read for it (by <see cref="RemoveAsync"/> for one row, or once for a whole
    /// bulk delete): an imported row leaves a tombstone unless <paramref name="tombstoned"/> (one is stored already), so it is never
    /// imported again. Changes the unit of work only.
    /// </summary>
    private void Remove(Transaction row, IEnumerable<Transaction> lines, bool tombstoned, IEnumerable<BankMatch> matches)
    {
        foreach (var line in lines) db.Remove(line);
        if (row.ImportId is string importId && !tombstoned)
            db.Add(new ImportTombstone { AccountId = row.AccountId, ImportId = importId });
        // A matched row's record goes with it in this save, so the undo step holds it and undoing the delete puts it back
        // (docs/SPEC.md 4.19). Only a bank feed row can be a match.
        if (BankMatching.IsBankRow(row))
            foreach (var match in matches) db.Remove(match);
        db.Remove(row);
    }

    /// <summary>Removes a row and its split lines (stored, or added in this unit of work) and writes no tombstone. Only for imports.</summary>
    private async Task RemoveWithoutTombstoneAsync(Transaction row)
    {
        foreach (var line in await SplitLinesOfAsync(row.Id)) db.Remove(line);
        db.Remove(row);
    }

    /// <summary>
    /// Bulk setCategory refuses the whole request if a payment category would land on card spending: a plain row or a lone leg
    /// (<paramref name="lone"/>, by id) on a card.
    /// </summary>
    private async Task RequireUsableOnEveryRowAsync(Category category, List<Transaction> rows, IReadOnlySet<Guid> lone)
    {
        if (CategoryRules.CanBeUsedOn(category, AccountGroup.Credit)) return;
        var accountIds = rows.Where(r => (!r.IsTransfer || lone.Contains(r.Id)) && !r.IsStartingBalance).Select(r => r.AccountId).Distinct().ToList();
        if (await db.Set<Account>().AnyAsync(a => accountIds.Contains(a.Id) && a.Group == AccountGroup.Credit))
            CategoryRules.RequireUsableOn(category, AccountGroup.Credit);
    }

    /// <summary>The first field a PATCH would set that a starting balance cannot have, or null.</summary>
    private static string? StartingBalanceChange(PatchTransactionInput input, PatchBody<PatchTransactionInput> patch) =>
        patch.Has("transferAccountId") && input.TransferAccountId is not null ? "transfer account"
        : patch.Has("splits") && input.Splits is { Count: > 0 } ? "splits"
        : patch.Has("categoryId") && input.CategoryId is not null ? "category"
        : patch.Has("isIncome") && input.IsIncome == true ? "income flag"
        : null;

    /// <summary>The draft's payee: by id as given, new by name without a lookup, or found or created by name (SPEC 4.12).</summary>
    private async Task<Payee?> PayeeOfAsync(Draft draft)
    {
        if (draft.PayeeId is Guid id)
            return await db.Set<Payee>().FindAsync(id) ?? throw ApiProblem.Conflict("This transaction's payee was merged or deleted meanwhile. Try again.");
        if (draft.PayeeName is null) return null;
        return draft.CreatesPayee ? payees.CreateNew(draft.PayeeName) : await payees.FindOrCreateAsync(draft.PayeeName);
    }

    /// <summary>
    /// Points every transaction and split line of one payee at another (a merge, SPEC 4.12). Sets <c>PayeeId</c> and nothing
    /// else, as tracked updates, so each moved row's revision rises as for any change; reconciled rows move too, since which
    /// payee a row points at affects no balance or budget figure. A row that was untouched
    /// by the import's measure before the move has its <see cref="Transaction.ImportHash"/> written again after it, so a merge
    /// is not an edit. Changes the unit of work only; the caller saves once.
    /// </summary>
    internal async Task MovePayeeAsync(Guid fromPayeeId, Guid toPayeeId)
    {
        var rows = await db.Set<Transaction>().Where(t => t.PayeeId == fromPayeeId).ToListAsync();
        var parentIds = rows.Where(r => r.SplitParentId is null).Select(r => r.Id).ToList();
        var lines = (await db.Set<Transaction>().Where(t => t.SplitParentId != null && parentIds.Contains(t.SplitParentId.Value)).ToListAsync())
            .ToLookup(t => t.SplitParentId!.Value);
        var untouched = rows
            .Where(r => r.SplitParentId is null && r.ImportHash is not null && ImportHashing.Compute(r, lines[r.Id]) == r.ImportHash)
            .ToList();

        foreach (var row in rows) row.PayeeId = toPayeeId;
        foreach (var row in untouched) row.ImportHash = ImportHashing.Compute(row, lines[row.Id]);
    }

    private async Task<Draft> DraftFromRowAsync(Transaction row, Transaction? pair, List<Transaction> children)
    {
        var payeeName = row.PayeeId is Guid payeeId ? (await db.Set<Payee>().FindAsync(payeeId))?.Name : null;
        return new Draft
        {
            AccountId = row.AccountId,
            Date = row.Date,
            AmountCents = row.AmountCents,
            PayeeName = payeeName,
            CategoryId = row.CategoryId ?? pair?.CategoryId,
            IsIncome = row.IsIncome || (pair?.IsIncome ?? false),
            Memo = row.Memo,
            State = row.State,
            TransferAccountId = row.TransferAccountId,
            Splits = children.Count == 0 ? null : children.Select(c => new SplitInput(c.CategoryId, c.AmountCents, c.Memo)).ToList(),
            IsStartingBalance = row.IsStartingBalance,
        };
    }

    private async Task<Transaction> FindTopLevelAsync(Guid id)
    {
        var row = await db.Set<Transaction>().FindAsync(id) ?? throw ApiProblem.NotFound($"There is no transaction with id {id}.");
        if (row.SplitParentId is not null)
            throw ApiProblem.Conflict("This is one line of a split. Change the split through its parent transaction.");
        return row;
    }

    /// <summary>
    /// The other leg of a transfer as the unit of work now stands: stored rows are loaded into it, then rows are
    /// matched on their current values, so a leg added earlier in the unit of work counts and a removed one does not.
    /// </summary>
    /// <remarks>
    /// In an import's apply the rows are found through the tracked rows' index, and the database is asked only for a pair
    /// whose stored legs are not all known to be tracked, once (<see cref="TrackedRows"/>).
    /// </remarks>
    private async Task<Transaction?> OtherLegAsync(Transaction row) =>
        row.TransferPairId is Guid pairId ? (await SharingAsync(row, pairId)).FirstOrDefault() : null;

    /// <summary>
    /// The rows other than <paramref name="row"/> that carry this pair id, as the unit of work now stands: stored rows are loaded
    /// into it, then rows are matched on their current values. In an import's apply through the tracked rows' index, asking the
    /// database only for a pair whose stored legs are not all known to be tracked, once (<see cref="TrackedRows"/>).
    /// </summary>
    private async Task<List<Transaction>> SharingAsync(Transaction row, Guid pairId)
    {
        if (Lookups is { } lookups)
        {
            if (!lookups.Tracked.PairLoaded(pairId))
            {
                await db.Set<Transaction>().Where(t => t.TransferPairId == pairId && t.Id != row.Id).LoadAsync();
                lookups.Tracked.MarkPairLoaded(pairId);
            }
            return lookups.Tracked.Legs(pairId).Where(t => !ReferenceEquals(t, row)).ToList();
        }
        await db.Set<Transaction>().Where(t => t.TransferPairId == pairId && t.Id != row.Id).LoadAsync();
        return Current().Where(t => t.TransferPairId == pairId && !ReferenceEquals(t, row)).ToList();
    }

    /// <summary>
    /// For a hand write or an import: a transfer row's other leg by the one rule (<see cref="TransferLegs.PartnerOf"/>) and whether the row is a
    /// lone leg (<see cref="TransferLegs.IsLone"/>), from the rows sharing its pair id as the unit of work now stands. A row
    /// sharing its pair id that does not mirror it is never its other leg, so a hand write never mirrors, moves or deletes it.
    /// </summary>
    private async Task<(Transaction? Pair, bool Lone)> HandLegsAsync(Transaction row)
    {
        if (row.TransferAccountId is null) return (await OtherLegAsync(row), false);
        if (row.TransferPairId is not Guid pairId) return (null, true);
        var sharing = await SharingAsync(row, pairId);
        return (TransferLegs.PartnerOf(row, sharing), TransferLegs.IsLone(row, sharing));
    }

    /// <summary>
    /// The other leg of a transfer row among the rows this unit of work tracks, without asking the database: for a row just
    /// written here, whose legs are all tracked.
    /// </summary>
    internal Transaction? TrackedOtherLeg(Transaction row) =>
        row.TransferPairId is not Guid pairId ? null
            : Lookups is { } lookups ? lookups.Tracked.Legs(pairId).FirstOrDefault(t => !ReferenceEquals(t, row))
            : Current().FirstOrDefault(t => t.TransferPairId == pairId && !ReferenceEquals(t, row));

    /// <summary>A split's lines as the unit of work now stands (see <see cref="OtherLegAsync"/>), in the order they were entered.</summary>
    private async Task<List<Transaction>> SplitLinesOfAsync(Guid parentId)
    {
        if (Lookups is { } lookups)
        {
            if (!lookups.Tracked.LinesLoaded(parentId))
            {
                await db.Set<Transaction>().Where(t => t.SplitParentId == parentId).LoadAsync();
                lookups.Tracked.MarkLinesLoaded(parentId);
            }
            return lookups.Tracked.Lines(parentId).OrderBy(t => t.CreatedAt).ToList();
        }
        await db.Set<Transaction>().Where(t => t.SplitParentId == parentId).LoadAsync();
        return Current().Where(t => t.SplitParentId == parentId).OrderBy(t => t.CreatedAt).ToList();
    }

    /// <summary>Every transaction tracked by this unit of work that is not being removed.</summary>
    private IEnumerable<Transaction> Current() =>
        db.Set<Transaction>().Local.Where(t => db.Entry(t).State != EntityState.Deleted);

    private static List<SplitInput>? NormaliseSplits(List<SplitInput>? splits) => splits is { Count: > 0 } ? splits : null;

    /// <summary>The most lines a split typed by hand may have (docs/SPEC.md 4.4).</summary>
    public const int MaxSplitLines = 200;

    /// <summary>A hand write's split lines, refused past <see cref="MaxSplitLines"/>.</summary>
    private static List<SplitInput>? HandSplits(List<SplitInput>? splits) =>
        splits?.Count > MaxSplitLines
            ? throw ApiProblem.BadInput($"A split can have at most {MaxSplitLines} lines.")
            // A JSON null in the list binds as null whatever the type says.
            : splits?.Any(s => (SplitInput?)s is null) == true ? throw ApiProblem.BadInput("A split line is empty.")
            : NormaliseSplits(splits);

    private static string? CleanName(string? name) =>
        FieldLimits.Check(name?.Trim(), FieldLimits.Name, "payeeName") is { } cleaned && !string.IsNullOrWhiteSpace(cleaned) ? cleaned : null;

    private static string CleanMemo(string? memo) => FieldLimits.Check(memo?.Trim(), FieldLimits.Memo, "memo") ?? "";
}
