using Budgeting.Api.Accounts;
using Budgeting.Api.Categories;
using Budgeting.Api.Data;
using Budgeting.Api.Payees;
using Budgeting.Api.Scheduled;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Transactions;

/// <summary>
/// Creates, edits and deletes transactions typed in through the UI. Every public method ends in exactly one
/// SaveChanges, which EF Core runs as one database transaction: both legs of a transfer, the lines of a
/// split and any import tombstone are saved together or not at all. A rule broken part-way throws before
/// anything is saved.
/// </summary>
public sealed class TransactionWriter(AppDbContext db, PayeeDirectory payees, OccurrenceMatcher matcher)
{
    /// <summary>What a transaction should look like once the request is applied, before it is checked.</summary>
    private sealed class Draft
    {
        public Guid AccountId { get; set; }
        public DateOnly Date { get; set; }
        public long AmountCents { get; set; }
        public string? PayeeName { get; set; }

        /// <summary>The budget effect of the whole transaction; for a transfer it lands on whichever leg carries it.</summary>
        public Guid? CategoryId { get; set; }

        public bool IsIncome { get; set; }
        public string Memo { get; set; } = "";
        public TransactionState State { get; set; }
        public Guid? TransferAccountId { get; set; }
        public List<SplitInput>? Splits { get; set; }
    }

    private sealed record CheckedDraft(Account Account, Account? TransferAccount, bool MainLegCarriesEffect);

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
            CategoryId = input.CategoryId,
            IsIncome = input.IsIncome ?? false,
            Memo = CleanMemo(input.Memo),
            State = input.Cleared == true ? TransactionState.Cleared : TransactionState.Uncleared,
            TransferAccountId = input.TransferAccountId,
            Splits = NormaliseSplits(input.Splits),
        };
        var checkedDraft = await CheckAsync(draft, existing: null);

        var row = new Transaction { CreatedAt = DateTimeOffset.UtcNow };
        db.Add(row);
        await ApplyAsync(row, pair: null, children: [], draft, checkedDraft, replaceSplits: true, rememberCategory: true);
        await matcher.MatchAsync(row, isSplit: draft.Splits is not null);
        await MatchOtherLegAsync(row, dateChanged: true);
        await db.SaveChangesAsync();
        return row.Id;
    }

    public async Task UpdateAsync(Guid id, PatchBody<PatchTransactionInput> patch)
    {
        var row = await FindTopLevelAsync(id);
        var input = patch.Value;
        var children = await SplitLinesOfAsync(row.Id);

        if (patch.Has("unlock"))
        {
            if (input.Unlock != true) throw ApiProblem.BadInput("unlock can only be true.");
            if (patch.Fields.Count > 1) throw ApiProblem.BadInput("Send unlock on its own: unlock first, then make the change.");
            if (row.State == TransactionState.Reconciled) SetState(row, children, TransactionState.Cleared);
            await db.SaveChangesAsync();
            return;
        }

        TransactionRules.RequireNotReconciled(row);
        if (row.IsStartingBalance && StartingBalanceChange(input, patch) is string field)
            throw ApiProblem.Conflict($"A starting balance has only a date, an amount and a memo, so its {field} cannot be set.");
        var pair = await OtherLegAsync(row);
        var draft = await DraftFromRowAsync(row, pair, children);
        var (originalCategoryId, originalPayeeName) = (draft.CategoryId, draft.PayeeName);

        if (patch.Has("accountId")) draft.AccountId = input.AccountId ?? throw ApiProblem.BadInput("accountId cannot be empty.");
        if (patch.Has("date")) draft.Date = input.Date ?? throw ApiProblem.BadInput("date cannot be empty.");
        if (patch.Has("amountCents")) draft.AmountCents = input.AmountCents ?? throw ApiProblem.BadInput("amountCents cannot be empty.");
        if (patch.Has("payeeName")) draft.PayeeName = CleanName(input.PayeeName);
        if (patch.Has("memo")) draft.Memo = CleanMemo(input.Memo);
        if (patch.Has("transferAccountId")) draft.TransferAccountId = input.TransferAccountId;
        if (patch.Has("splits")) draft.Splits = NormaliseSplits(input.Splits);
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
        if (row.ImportId is not null && draft.AccountId != row.AccountId)
            throw ApiProblem.Conflict("An imported transaction stays on the account it was imported into.");

        // Only an edit that changes the category or the payee says anything new about the payee's category.
        var rememberCategory = draft.CategoryId != originalCategoryId
            || Payee.Normalise(draft.PayeeName ?? "") != Payee.Normalise(originalPayeeName ?? "");
        var checkedDraft = await CheckAsync(draft, row);
        var dateChanged = draft.Date != row.Date;
        await ApplyAsync(row, pair, children, draft, checkedDraft, replaceSplits: patch.Has("splits"), rememberCategory);
        await LinkScheduledAsync(row, patch, isSplit: draft.Splits is not null, dateChanged);
        await db.SaveChangesAsync();
    }

    /// <summary>Fields whose change can change which bill or pay occurrence the row settles.</summary>
    private static readonly string[] MatchingFields =
        ["accountId", "date", "amountCents", "payeeName", "categoryId", "isIncome", "transferAccountId", "splits"];

    /// <summary>
    /// An explicit <c>scheduledItemId</c> / <c>scheduledDate</c> sets or (with a null item) clears the link;
    /// otherwise a change to a matching field keeps a link that still fits or matches again.
    /// </summary>
    private async Task LinkScheduledAsync(Transaction row, PatchBody<PatchTransactionInput> patch, bool isSplit, bool dateChanged)
    {
        var input = patch.Value;
        if (patch.Has("scheduledItemId") || patch.Has("scheduledDate"))
        {
            var itemId = patch.Has("scheduledItemId") ? input.ScheduledItemId : row.ScheduledItemId;
            if (itemId is not Guid id)
            {
                row.ScheduledItemId = null;
                row.ScheduledDate = null;
                return;
            }
            var date = patch.Has("scheduledDate") ? input.ScheduledDate : patch.Has("scheduledItemId") ? null : row.ScheduledDate;
            await matcher.LinkAsync(row, id, date ?? throw ApiProblem.BadInput("scheduledDate is required with scheduledItemId: the occurrence this settles."), isSplit);
        }
        else if (MatchingFields.Any(patch.Has))
        {
            await matcher.MatchAsync(row, isSplit, dateChanged);
            await MatchOtherLegAsync(row, dateChanged);
        }
    }

    /// <summary>
    /// A transfer's category sits on its cash leg, which may be the other leg of the row being written (a loan
    /// repayment entered from the loan's side). That leg is matched too, so the repayment settles the loan's bill
    /// whichever side it was entered from. A reconciled leg is left as it is.
    /// </summary>
    private async Task MatchOtherLegAsync(Transaction row, bool dateChanged)
    {
        if (row.TransferPairId is not Guid pairId) return;
        var other = db.Set<Transaction>().Local.FirstOrDefault(t =>
            t.TransferPairId == pairId && !ReferenceEquals(t, row) && db.Entry(t).State != EntityState.Deleted);
        if (other is null || other.State == TransactionState.Reconciled) return;
        await matcher.MatchAsync(other, isSplit: false, dateChanged);
    }

    public async Task DeleteAsync(Guid id)
    {
        var row = await FindTopLevelAsync(id);
        TransactionRules.RequireNotReconciled(row);
        var pair = await OtherLegAsync(row);
        if (pair is not null) TransactionRules.RequireNotReconciled(pair, TransactionRules.OtherLegReconciled);

        await RemoveAsync(row);
        if (pair is not null) await RemoveAsync(pair);
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Applies one action to many transactions. Reconciled rows are never changed and are counted as skipped;
    /// so are rows waiting for approval that have no category when the action is clear. Transfers and split
    /// parents take no category, so setCategory leaves them alone.
    /// </summary>
    public async Task<BulkResult> BulkAsync(BulkInput input)
    {
        var ids = input.Ids ?? throw ApiProblem.BadInput("ids is required.");
        var action = input.Action ?? throw ApiProblem.BadInput("action is required: clear, unclear, setCategory or delete.");
        Category? category = null;
        if (action == BulkAction.SetCategory)
            category = await CategoryRules.RequireLeafAsync(db, input.CategoryId ?? throw ApiProblem.BadInput("categoryId is required for setCategory."));

        var wanted = ids.Distinct().ToList();
        var rows = await db.Set<Transaction>().Where(t => t.SplitParentId == null && wanted.Contains(t.Id)).ToListAsync();
        if (category is not null) await RequireUsableOnEveryRowAsync(category, rows);
        int changed = 0, skippedReconciled = 0, skippedNoCategory = 0;
        var removed = new HashSet<Guid>();

        foreach (var row in rows)
        {
            if (removed.Contains(row.Id)) continue;
            if (row.State == TransactionState.Reconciled)
            {
                skippedReconciled++;
                continue;
            }

            var children = await SplitLinesOfAsync(row.Id);
            switch (action)
            {
                case BulkAction.Clear:
                    if (!await CanClearAsync(row, children.Count > 0))
                    {
                        skippedNoCategory++;
                        continue;
                    }
                    if (row.State == TransactionState.Cleared && !row.NeedsApproval) continue;
                    SetState(row, children, TransactionState.Cleared);
                    changed++;
                    break;

                case BulkAction.Unclear:
                    if (row.State == TransactionState.Uncleared) continue;
                    SetState(row, children, TransactionState.Uncleared);
                    changed++;
                    break;

                case BulkAction.SetCategory:
                    if (row.IsTransfer || row.IsStartingBalance || children.Count > 0 || row.CategoryId == category!.Id) continue;
                    row.CategoryId = category.Id;
                    row.IsIncome = false;
                    await RememberCategoryAsync(row.PayeeId, category.Id);
                    await matcher.MatchAsync(row, dateChanged: false);
                    changed++;
                    break;

                case BulkAction.Delete:
                    var pair = await OtherLegAsync(row);
                    if (pair is not null && pair.State == TransactionState.Reconciled)
                    {
                        skippedReconciled++;
                        continue;
                    }
                    await RemoveAsync(row);
                    removed.Add(row.Id);
                    if (pair is not null)
                    {
                        await RemoveAsync(pair);
                        removed.Add(pair.Id);
                    }
                    changed++;
                    break;
            }
        }

        await db.SaveChangesAsync();
        return new BulkResult(changed, skippedReconciled, skippedNoCategory);
    }

    /// <summary>Checks the draft against every rule and loads the accounts it needs.</summary>
    private async Task<CheckedDraft> CheckAsync(Draft draft, Transaction? existing)
    {
        DateBounds.Check(draft.Date, "date");
        var account = await db.Set<Account>().FindAsync(draft.AccountId)
            ?? throw ApiProblem.BadInput($"There is no account with id {draft.AccountId}.");
        if (account.IsClosed && existing?.AccountId != account.Id)
            throw ApiProblem.Conflict($"{account.Name} is closed. Reopen it to add transactions.");

        Account? other = null;
        if (draft.TransferAccountId is Guid otherId)
        {
            if (otherId == draft.AccountId) throw ApiProblem.BadInput("A transfer needs two different accounts.");
            other = await db.Set<Account>().FindAsync(otherId) ?? throw ApiProblem.BadInput($"There is no account with id {otherId}.");
            if (other.IsClosed && existing?.TransferAccountId != other.Id)
                throw ApiProblem.Conflict($"{other.Name} is closed. Reopen it to transfer to it.");
            if (!TransactionRules.IsAllowedTransfer(account.Group, other.Group))
                throw ApiProblem.BadInput("A card can only transfer to or from a cash account or another card, not a loan or tracking account.");
        }

        if (draft.Splits is not null)
        {
            if (other is not null) throw ApiProblem.BadInput("A transfer cannot be split.");
            if (draft.CategoryId is not null) throw ApiProblem.BadInput("A split takes its categories from its lines, so leave categoryId empty.");
            if (draft.IsIncome) throw ApiProblem.BadInput("Income cannot be split.");
            long total = 0;
            foreach (var line in draft.Splits)
            {
                var lineCategory = await CategoryRules.RequireLeafAsync(db, line.CategoryId ?? throw ApiProblem.BadInput("Every split line needs a categoryId."));
                CategoryRules.RequireUsableOn(lineCategory, account.Group);
                FieldLimits.Check(line.Memo?.Trim(), FieldLimits.Memo, "A split line's memo");
                total += line.AmountCents ?? throw ApiProblem.BadInput("Every split line needs an amountCents.");
            }
            if (total != draft.AmountCents)
                throw ApiProblem.BadInput($"The split lines add up to {CentsText.Format(total)} but the transaction is {CentsText.Format(draft.AmountCents)}.");
        }

        if (draft.CategoryId is Guid categoryId)
        {
            if (draft.IsIncome) throw ApiProblem.BadInput("Income goes to Unallocated, so it takes no category.");
            CategoryRules.RequireUsableOn(await CategoryRules.RequireLeafAsync(db, categoryId), account.Group);
        }

        var mainLegCarries = true;
        var transferWithoutEffect = false;
        if (other is not null)
        {
            mainLegCarries = TransactionRules.LegCarriesBudgetEffect(account.Group, other.Group);
            transferWithoutEffect = TransactionRules.IsTransferWithoutBudgetEffect(account.Group, other.Group);
            if ((draft.CategoryId is not null || draft.IsIncome) && transferWithoutEffect)
                throw ApiProblem.BadInput(
                    "This transfer takes no category or income. Only the cash side of a transfer with a loan or tracking account does.");
        }
        else if (draft.IsIncome && account.Group != AccountGroup.Cash)
        {
            throw ApiProblem.BadInput("Only a cash account receives income.");
        }

        RequireCategory(draft, existing, transferWithoutEffect);
        return new CheckedDraft(account, other, mainLegCarries);
    }

    /// <summary>
    /// Whether a stored row may be cleared: it has a category (for a transfer leg, counting the category or income
    /// its other leg carries), or it is a system row that may be uncategorised.
    /// </summary>
    private async Task<bool> CanClearAsync(Transaction row, bool isSplit)
    {
        if (TransactionRules.MayBeUncategorised(row)) return true;
        if (row.TransferAccountId is not Guid otherId)
            return TransactionRules.HasCategory(row.CategoryId, row.IsIncome, isSplit, isTransferWithoutBudgetEffect: false);

        var groups = await db.Set<Account>().Where(a => a.Id == row.AccountId || a.Id == otherId).ToDictionaryAsync(a => a.Id, a => a.Group);
        if (TransactionRules.IsTransferWithoutBudgetEffect(groups[row.AccountId], groups[otherId])) return true;
        var pair = await OtherLegAsync(row);
        return TransactionRules.HasCategory(row.CategoryId ?? pair?.CategoryId, row.IsIncome || (pair?.IsIncome ?? false), isSplit, false);
    }

    /// <summary>
    /// Everything needs a category (SPEC 3). A row typed in by hand needs one to be saved at all. No row becomes or
    /// stays cleared without one, except the system rows that may be uncategorised; so a cleared row must be
    /// un-cleared before its category can be removed.
    /// </summary>
    private static void RequireCategory(Draft draft, Transaction? existing, bool transferWithoutEffect)
    {
        var hasCategory = TransactionRules.HasCategory(draft.CategoryId, draft.IsIncome, draft.Splits is not null, transferWithoutEffect);
        if (hasCategory) return;
        if (existing is null) throw ApiProblem.BadInput(TransactionRules.ChooseCategory);
        if (draft.State != TransactionState.Cleared || TransactionRules.MayBeUncategorised(existing)) return;
        throw ApiProblem.Conflict(existing.State == TransactionState.Cleared
            ? "This transaction is cleared, so it needs a category. Un-clear it before removing its category."
            : "Choose a category before clearing this transaction.");
    }

    private async Task ApplyAsync(
        Transaction row, Transaction? pair, List<Transaction> children, Draft draft, CheckedDraft checkedDraft, bool replaceSplits, bool rememberCategory)
    {
        var isTransfer = checkedDraft.TransferAccount is not null;
        var mainLegCarries = !isTransfer || checkedDraft.MainLegCarriesEffect;

        Payee? payee = isTransfer || draft.PayeeName is null ? null : await payees.FindOrCreateAsync(draft.PayeeName);
        if (rememberCategory && payee is not null && draft.CategoryId is not null) payee.LastCategoryId = draft.CategoryId;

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
        }
        foreach (var line in lines)
        {
            line.AccountId = row.AccountId;
            line.Date = row.Date;
            line.PayeeId = row.PayeeId;
        }
        SetState(row, lines, draft.State);

        await ApplyOtherLegAsync(row, pair, draft, mainLegCarries, isTransfer);
    }

    /// <summary>Keeps, moves, creates or removes the other leg so the pair always mirrors this row.</summary>
    private async Task ApplyOtherLegAsync(Transaction row, Transaction? pair, Draft draft, bool mainLegCarries, bool isTransfer)
    {
        var keep = isTransfer && pair is not null && pair.AccountId == draft.TransferAccountId;
        if (pair is not null && !keep)
        {
            TransactionRules.RequireNotReconciled(pair, TransactionRules.OtherLegReconciled);
            await RemoveAsync(pair);
        }
        if (!isTransfer)
        {
            row.TransferPairId = null;
            return;
        }

        var leg = keep ? pair! : NewLeg(row);
        var before = Shape(leg);
        leg.AccountId = draft.TransferAccountId!.Value;
        leg.TransferAccountId = row.AccountId;
        leg.Date = row.Date;
        leg.AmountCents = -row.AmountCents;
        leg.CategoryId = mainLegCarries ? null : draft.CategoryId;
        leg.IsIncome = !mainLegCarries && draft.IsIncome;
        leg.PayeeId = null;
        if (keep && leg.State == TransactionState.Reconciled && Shape(leg) != before)
            throw ApiProblem.Conflict(TransactionRules.OtherLegReconciled);

        row.TransferPairId ??= Guid.NewGuid();
        leg.TransferPairId = row.TransferPairId;
    }

    private Transaction NewLeg(Transaction row)
    {
        // The other account's bank has not shown the money yet, so its leg starts uncleared.
        var leg = new Transaction { State = TransactionState.Uncleared, CreatedAt = row.CreatedAt };
        db.Add(leg);
        return leg;
    }

    private static LegShape Shape(Transaction t) => new(t.AccountId, t.TransferAccountId, t.Date, t.AmountCents, t.CategoryId, t.IsIncome);

    /// <summary>Sets the state on a row and its split lines. Clearing a row is what approves it.</summary>
    private static void SetState(Transaction row, IEnumerable<Transaction> lines, TransactionState state)
    {
        foreach (var t in lines.Prepend(row))
        {
            t.State = state;
            if (state != TransactionState.Uncleared) t.NeedsApproval = false;
        }
    }

    /// <summary>Removes a row and its split lines; an imported row leaves a tombstone so it is never imported again.</summary>
    private async Task RemoveAsync(Transaction row)
    {
        foreach (var line in await SplitLinesOfAsync(row.Id)) db.Remove(line);
        if (row.ImportId is string importId
            && !await db.Set<ImportTombstone>().AnyAsync(t => t.AccountId == row.AccountId && t.ImportId == importId))
            db.Add(new ImportTombstone { AccountId = row.AccountId, ImportId = importId });
        db.Remove(row);
    }

    /// <summary>Bulk setCategory refuses the whole request if a payment category would land on card spending.</summary>
    private async Task RequireUsableOnEveryRowAsync(Category category, List<Transaction> rows)
    {
        if (CategoryRules.CanBeUsedOn(category, AccountGroup.Credit)) return;
        var accountIds = rows.Where(r => !r.IsTransfer && !r.IsStartingBalance && r.State != TransactionState.Reconciled).Select(r => r.AccountId).Distinct().ToList();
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

    private async Task RememberCategoryAsync(Guid? payeeId, Guid categoryId)
    {
        if (payeeId is not Guid id) return;
        var payee = await db.Set<Payee>().FindAsync(id);
        if (payee is not null) payee.LastCategoryId = categoryId;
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
        };
    }

    private async Task<Transaction> FindTopLevelAsync(Guid id)
    {
        var row = await db.Set<Transaction>().FindAsync(id) ?? throw ApiProblem.NotFound($"There is no transaction with id {id}.");
        if (row.SplitParentId is not null)
            throw ApiProblem.Conflict("This is one line of a split. Change the split through its parent transaction.");
        return row;
    }

    private async Task<Transaction?> OtherLegAsync(Transaction row) =>
        row.TransferPairId is Guid pairId
            ? await db.Set<Transaction>().FirstOrDefaultAsync(t => t.TransferPairId == pairId && t.Id != row.Id)
            : null;

    private Task<List<Transaction>> SplitLinesOfAsync(Guid parentId) =>
        db.Set<Transaction>().Where(t => t.SplitParentId == parentId).ToListAsync();

    private static List<SplitInput>? NormaliseSplits(List<SplitInput>? splits) => splits is { Count: > 0 } ? splits : null;

    private static string? CleanName(string? name) =>
        string.IsNullOrWhiteSpace(name) ? null : FieldLimits.Check(name.Trim(), FieldLimits.Name, "payeeName");

    private static string CleanMemo(string? memo) => FieldLimits.Check(memo?.Trim(), FieldLimits.Memo, "memo") ?? "";
}
