using Budgeting.Api.Accounts;
using Budgeting.Api.BankFeed;
using Budgeting.Api.Categories;
using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
using Budgeting.Api.Ingest;
using Budgeting.Api.Payees;
using Budgeting.Api.Undo;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Transactions;

/// <summary>The body of <c>POST /transactions/merge</c>: the bank row and the typed row it becomes.</summary>
public sealed record MergeInput(Guid? BankId, Guid? TypedId);

/// <summary>
/// Merge and Unmatch by hand (docs/SPEC.md 4.19). Each is one save and one register undo step. Merge makes a typed row the
/// match of a bank row exactly as the automatic match does (<see cref="BankMatching.Apply"/>) and deletes the bank row without a
/// tombstone: its import id lives on in the typed row. Unmatch puts the typed row back as it was and adds the bank row again
/// through the fed path (<see cref="IngestService.AddUnmatchedAsync"/>).
/// </summary>
public sealed class BankMatchWriter(AppDbContext db, IngestService ingest, UndoJournal journal, TimeProvider time)
{
    public const string MergeCode = "merge_not_possible";
    public const string UnmatchCode = "unmatch_not_possible";
    public const string UnmatchText = "Only a matched row still waiting for approval can be unmatched.";

    public const string SplitLineText = "Choose a whole transaction, not one line of a split.";
    public const string NotBankText = "The bank transaction did not come from a bank feed.";
    public const string BankApprovedText = "The bank transaction has already been approved.";
    public const string BankIsMatchText = "The bank transaction is already matched with one typed by hand.";
    public const string TypedImportedText = "The other transaction was not typed by hand: it came from an import or a bank feed.";
    public const string TypedSystemText = "A starting balance or a reconcile's balancing transaction cannot be merged.";
    public const string TypedReconciledText = "The typed transaction is reconciled. Unlock it before merging.";
    public const string AccountsText = "The two transactions are on different accounts.";
    public const string AmountsText = "The two transactions have different amounts.";
    public const string BankLegImportedText = "The bank transaction is now a transfer with a row from a bank feed or an import, so it cannot be merged. Change it back to an ordinary transaction first.";

    private static ApiProblem NotPossible(string words) => ApiProblem.BadInput(words, MergeCode);

    /// <summary>Merges; returns the typed row's id. Refusals name the first rule broken, before anything changes.</summary>
    public async Task<Guid> MergeAsync(MergeInput input)
    {
        var bankId = input.BankId ?? throw ApiProblem.BadInput("bankId is required.");
        var typedId = input.TypedId ?? throw ApiProblem.BadInput("typedId is required.");
        var bank = await db.Set<Transaction>().FindAsync(bankId) ?? throw ApiProblem.NotFound($"There is no transaction with id {bankId}.");
        var typed = await db.Set<Transaction>().FindAsync(typedId) ?? throw ApiProblem.NotFound($"There is no transaction with id {typedId}.");

        if (bank.SplitParentId is not null || typed.SplitParentId is not null) throw NotPossible(SplitLineText);
        if (!BankMatching.IsBankRow(bank)) throw NotPossible(NotBankText);
        if (!bank.NeedsApproval) throw NotPossible(BankApprovedText);
        if (await db.Set<BankMatch>().AnyAsync(m => m.TransactionId == bank.Id)) throw NotPossible(BankIsMatchText);
        if (typed.ImportId is not null) throw NotPossible(TypedImportedText);
        if (typed.IsStartingBalance || typed.IsBalancing) throw NotPossible(TypedSystemText);
        if (typed.State == TransactionState.Reconciled) throw NotPossible(TypedReconciledText);
        if (typed.AccountId != bank.AccountId) throw NotPossible(AccountsText);
        if (typed.AmountCents != bank.AmountCents) throw NotPossible(AmountsText);

        var (leg, lone) = await LegsAsync(typed);
        // A reconciled other leg's date never changes.
        if (BankMatching.DateLocked(leg) && typed.Date != bank.Date) throw ApiProblem.Conflict(TransactionRules.OtherLegReconciled);
        var lines = await LinesAsync(typed.Id);
        await RequireShapeAsync(typed, leg, lone, lines, TransactionState.Uncleared);

        // The bank row goes whole, as a person's delete would take it (its lines, and the other leg if it was made a transfer
        // while waiting), but without a tombstone: its import id lives on in the typed row. An other leg holding an import id of
        // its own (a bank row, an imported row, a match) is never removed this way.
        var (bankLeg, _) = await LegsAsync(bank);
        if (bankLeg is not null && (bankLeg.ImportId is not null || await db.Set<BankMatch>().AnyAsync(m => m.TransactionId == bankLeg.Id)))
            throw ApiProblem.Conflict(BankLegImportedText);
        if (bankLeg is not null) TransactionRules.RequireNotReconciled(bankLeg, TransactionRules.OtherLegReconciled);
        var payeeName = bank.PayeeId is Guid payeeId ? (await db.Set<Payee>().FindAsync(payeeId))?.Name ?? "" : "";
        foreach (var gone in (await LinesAsync(bank.Id)).Append(bank).Concat(bankLeg is null ? [] : [bankLeg])) db.Remove(gone);

        BankMatching.Apply(db, typed, leg, lines, bank.ImportId!, bank.Date, bank.AmountCents, payeeName, bank.Memo);
        await SaveRecordedAsync();
        return typed.Id;
    }

    /// <summary>Unmatches a proposed match; returns the typed row's id. Anything else is 409 <see cref="UnmatchCode"/>.</summary>
    public async Task<Guid> UnmatchAsync(Guid id, CancellationToken ct)
    {
        var row = await db.Set<Transaction>().FindAsync(id) ?? throw ApiProblem.NotFound($"There is no transaction with id {id}.");
        var match = row.SplitParentId is null && row.NeedsApproval && row.ImportId is not null
            ? await db.Set<BankMatch>().SingleOrDefaultAsync(m => m.TransactionId == row.Id, ct)
            : null;
        if (match is null) throw ApiProblem.Conflict(UnmatchText, UnmatchCode);
        var account = await db.Set<Account>().FindAsync([row.AccountId], ct) ?? throw ApiProblem.NotFound($"There is no account with id {row.AccountId}.");

        var (leg, lone) = await LegsAsync(row);
        var lines = await LinesAsync(row.Id);
        await RequireShapeAsync(row, leg, lone, lines, match.TypedState);

        // The typed date comes back only where the match moved it and the row still holds the bank's date: a date the person
        // changed since is theirs. Both legs keep one date, so the other leg follows the row.
        var restoreDate = match.DateMoved && row.Date == match.BankDate;
        if (restoreDate && leg is { State: TransactionState.Reconciled } && leg.Date != match.TypedDate)
            throw ApiProblem.Conflict(TransactionRules.OtherLegReconciled);
        var importId = row.ImportId!;
        row.ImportId = null;
        foreach (var t in lines.Prepend(row))
        {
            if (restoreDate) t.Date = match.TypedDate;
            t.State = match.TypedState;
            t.NeedsApproval = match.TypedNeedsApproval;
        }
        if (restoreDate && leg is not null) leg.Date = match.TypedDate;
        db.Remove(match);

        await ingest.AddUnmatchedAsync(account, new FeedRow(importId, match.BankDate, match.BankAmountCents, match.BankPayeeName, match.BankMemo),
            Timestamps.ToMicroseconds(time.GetUtcNow()), ct);
        await SaveRecordedAsync();
        return row.Id;
    }

    private async Task SaveRecordedAsync()
    {
        await journal.RecordAsync(UndoKind.Register);
        await db.SaveChangesAsync();
        await journal.PruneAsync();
    }

    /// <summary>A row's other leg and whether it is lone (<see cref="TransferLegs"/>), from every top-level row sharing its pair id.</summary>
    private async Task<(Transaction? Leg, bool Lone)> LegsAsync(Transaction row)
    {
        if (row.TransferPairId is not Guid pair) return (null, row.TransferAccountId is not null);
        var sharing = await db.Set<Transaction>().Where(t => t.TransferPairId == pair && t.SplitParentId == null).ToListAsync();
        return (TransferLegs.PartnerOf(row, sharing), TransferLegs.IsLone(row, sharing));
    }

    /// <summary>A split's lines, tracked, in the order they were entered (sorted in memory: sqlite cannot sort the time in SQL).</summary>
    private async Task<List<Transaction>> LinesAsync(Guid parentId) =>
        (await db.Set<Transaction>().Where(t => t.SplitParentId == parentId).ToListAsync()).OrderBy(t => t.CreatedAt).ThenBy(t => t.Id).ToList();

    /// <summary>
    /// <see cref="BankMatching.Check"/> on the row as the write leaves it: every account and category it names loaded through the
    /// budget filter, each category held as a leaf for the save (<see cref="CategoryRules.HoldAsLeaf"/>).
    /// </summary>
    private async Task RequireShapeAsync(Transaction row, Transaction? leg, bool lone, List<Transaction> lines, TransactionState state)
    {
        var accounts = new Dictionary<Guid, ShapeAccount>();
        foreach (var accountId in new[] { row.AccountId, row.TransferAccountId }.OfType<Guid>().Distinct())
            if (await db.Set<Account>().FindAsync(accountId) is { } account) accounts[accountId] = ShapeAccount.From(account);
        var categories = new Dictionary<Guid, ShapeCategory>();
        foreach (var categoryId in lines.Select(l => l.CategoryId).Append(row.CategoryId).Append(leg?.CategoryId).OfType<Guid>().Distinct())
        {
            if (await db.Set<Category>().FindAsync(categoryId) is not { } category) continue;
            categories[categoryId] = ShapeCategory.From(category, await CategoryRules.HasItemsAsync(db, categoryId));
            CategoryRules.HoldAsLeaf(db, category);
        }
        if (BankMatching.Check(row, leg, lone, lines, accounts, categories, state) is { } refusal) throw refusal.ToProblem();
    }
}
