using Budgeting.Api.Data;
using Budgeting.Api.Transactions;
using Budgeting.Api.Undo;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Accounts;

/// <summary>
/// Reconciling is done to the account (brief 5.3). If the cleared balance agrees with the bank, every cleared
/// transaction is locked as reconciled. If not, either a cleared balancing transaction for the difference is
/// added first and then everything is locked, or nothing changes and the difference is reported.
/// </summary>
public sealed class Reconciler(AppDbContext db, TimeProvider time, UndoJournal journal)
{
    public const string BalancingMemo = "Balancing transaction";

    public async Task<ReconcileResult> ReconcileAsync(Guid accountId, ReconcileInput input)
    {
        var account = await db.Set<Account>().FindAsync(accountId) ?? throw ApiProblem.NotFound($"There is no account with id {accountId}.");
        if (account.IsClosed) throw ApiProblem.Conflict($"{account.Name} is closed. Reopen it to reconcile it.");
        if (account.Group == AccountGroup.Tracking) throw ApiProblem.Conflict($"{account.Name} is a tracking account; it is valued, not reconciled.");
        var bankBalance = input.BankBalanceCents ?? throw ApiProblem.BadInput("bankBalanceCents is required.");

        var settled = await db.Set<Transaction>()
            .Where(t => t.AccountId == accountId && t.SplitParentId == null && t.State != TransactionState.Uncleared)
            .ToListAsync();
        var difference = bankBalance - settled.Sum(t => t.AmountCents);

        var toLock = settled.Where(t => t.State == TransactionState.Cleared).ToList();
        if (difference != 0)
        {
            if (input.AddBalancingTransaction != true) return new ReconcileResult(false, difference, 0);
            var balancing = BalancingTransaction(account, difference);
            db.Add(balancing);
            toLock.Add(balancing);
        }

        var lockedIds = toLock.Select(t => t.Id).ToList();
        var splitLines = await db.Set<Transaction>().Where(t => t.AccountId == accountId && t.SplitParentId != null).ToListAsync();
        foreach (var row in toLock.Concat(splitLines.Where(l => lockedIds.Contains(l.SplitParentId!.Value))))
            row.State = TransactionState.Reconciled;

        db.Add(new Reconciliation { AccountId = accountId, At = Timestamps.ToMicroseconds(time.GetUtcNow()), BalanceCents = bankBalance });
        account.ReconcileRevision++;
        await journal.RecordAsync(UndoKind.Register);
        await db.SaveChangesAsync();
        await journal.PruneAsync();
        return new ReconcileResult(true, difference, toLock.Count, journal.LastStepId);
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
