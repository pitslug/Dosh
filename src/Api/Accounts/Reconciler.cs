using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
using Budgeting.Api.Transactions;
using Budgeting.Api.Undo;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Accounts;

/// <summary>
/// Reconciling is done to the account (brief 5.3). If the cleared balance agrees with the bank, every cleared
/// transaction is locked as reconciled. If not, either a cleared balancing transaction for the difference is
/// added first and then everything is locked, or nothing changes and the difference is reported. A cleared row that still
/// needs a category is never locked: the reconcile is refused before anything is added or changed (docs/SPEC.md 4.2).
/// </summary>
public sealed class Reconciler(AppDbContext db, TimeProvider time, UndoJournal journal)
{
    public const string BalancingMemo = "Balancing transaction";

    public async Task<ReconcileResult> ReconcileAsync(Guid accountId, ReconcileInput input)
    {
        var account = await db.Set<Account>().FindAsync(accountId) ?? throw ApiProblem.NotFound($"There is no account with id {accountId}.");
        if (account.IsClosed) throw ApiProblem.Conflict($"{account.Name} is closed. Reopen it to reconcile it.");
        if (account.Group == AccountGroup.Tracking) throw ApiProblem.Conflict($"{account.Name} is a tracking account; it is valued, not reconciled.");
        var bankBalance = AmountBounds.Require(input.BankBalanceCents ?? throw ApiProblem.BadInput("bankBalanceCents is required."), "The bank balance");

        var settled = await db.Set<Transaction>()
            .Where(t => t.AccountId == accountId && t.SplitParentId == null && t.State != TransactionState.Uncleared)
            .ToListAsync();
        var difference = checked(bankBalance - settled.Sum(t => t.AmountCents));

        var toLock = settled.Where(t => t.State == TransactionState.Cleared).ToList();
        if (difference != 0 && input.AddBalancingTransaction != true) return new ReconcileResult(false, difference, 0);

        var splitLines = await db.Set<Transaction>().Where(t => t.AccountId == accountId && t.SplitParentId != null).ToListAsync();
        // A cleared row that still needs a category can only be one stored before the category rule; locked, it could not be
        // given one without asking. The reconcile is refused before anything is added or changed.
        var needing = await NeedingCategoryAsync(account, toLock, splitLines);
        if (needing > 0) throw ApiProblem.Conflict(NeedsCategoryRefusal(needing), NeedsCategoryCode);

        if (difference != 0)
        {
            // The balancing row is an amount like any other: each figure is bounded, the difference between them may not be.
            AmountBounds.Require(difference, "The difference from the bank balance");
            var balancing = BalancingTransaction(account, difference);
            db.Add(balancing);
            toLock.Add(balancing);
        }

        var lockedIds = toLock.Select(t => t.Id).ToList();
        foreach (var row in toLock.Concat(splitLines.Where(l => lockedIds.Contains(l.SplitParentId!.Value))))
            row.State = TransactionState.Reconciled;

        db.Add(new Reconciliation { AccountId = accountId, At = Timestamps.ToMicroseconds(time.GetUtcNow()), BalanceCents = bankBalance });
        account.ReconcileRevision++;
        await journal.RecordAsync(UndoKind.Register);
        await db.SaveChangesAsync();
        await journal.PruneAsync();
        return new ReconcileResult(true, difference, toLock.Count, journal.LastStepId);
    }

    public const string NeedsCategoryCode = "reconcile_needs_category";

    /// <summary>The words of the refusal: "1 cleared transaction needs a category. Give it one, ..." or the plural.</summary>
    public static string NeedsCategoryRefusal(int count) => count == 1
        ? "1 cleared transaction needs a category. Give it one, or mark it not cleared, before reconciling."
        : $"{count.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)} cleared transactions need a category. Give them one, or mark them not cleared, before reconciling.";

    /// <summary>
    /// How many of the cleared rows a reconcile would lock still need a category, by the one rule for stored rows
    /// (<see cref="TransactionRules.NeedsCategory"/>): a transfer leg reads its other leg's category and that leg's account, and
    /// a lone leg (<see cref="TransferLegs.IsLone"/>) is judged as the plain row it is in the budget.
    /// </summary>
    private async Task<int> NeedingCategoryAsync(Account account, List<Transaction> rows, List<Transaction> splitLines)
    {
        var splitParents = splitLines.Select(l => l.SplitParentId!.Value).ToHashSet();
        var pairIds = rows.Where(t => t.TransferPairId is not null).Select(t => t.TransferPairId!.Value).Distinct().ToList();
        var rowIds = rows.Select(t => t.Id).ToList();
        var otherLegs = pairIds.Count == 0 ? []
            : await db.Set<Transaction>().AsNoTracking()
                .Where(t => t.TransferPairId != null && pairIds.Contains(t.TransferPairId.Value) && !rowIds.Contains(t.Id)).ToListAsync();
        var sharingByPair = otherLegs.Concat(rows).Where(t => t.TransferPairId is not null).ToLookup(t => t.TransferPairId!.Value);
        var otherAccountIds = rows.Where(t => t.TransferAccountId is not null).Select(t => t.TransferAccountId!.Value).Distinct().ToList();
        var otherAccounts = otherAccountIds.Count == 0 ? new Dictionary<Guid, Account>()
            : await db.Set<Account>().AsNoTracking().Where(a => otherAccountIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id);
        return rows.Count(t =>
        {
            var other = t.TransferAccountId is Guid otherId && otherAccounts.TryGetValue(otherId, out var found) ? found : null;
            var sharing = t.TransferPairId is Guid pair ? sharingByPair[pair] : [];
            var leg = TransferLegs.PartnerOf(t, sharing);
            return TransactionRules.NeedsCategory(new StoredCategoryFacts(
                t.CategoryId, t.IsIncome, splitParents.Contains(t.Id), TransactionRules.MayBeUncategorised(t), account.Group, other?.Group,
                leg?.CategoryId, leg?.IsIncome ?? false, other?.IsClosed ?? false, TransferLegs.IsLone(t, sharing)));
        });
    }

    /// <summary>
    /// On a cash account the difference goes to Unallocated (income), so the budget still matches the bank. A
    /// card or loan difference is debt with no budget effect.
    /// </summary>
    private Transaction BalancingTransaction(Account account, long difference) => new()
    {
        AccountId = account.Id,
        Date = AccountService.Today(time),
        AmountCents = difference,
        Memo = BalancingMemo,
        State = TransactionState.Cleared,
        IsIncome = account.Group == AccountGroup.Cash,
        IsBalancing = true,
        CreatedAt = Timestamps.ToMicroseconds(time.GetUtcNow()),
    };
}
