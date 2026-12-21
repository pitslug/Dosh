using Budgeting.Api.Accounts;
using Budgeting.Api.BankFeed;
using Budgeting.Api.Categories;
using Budgeting.Api.Data;
using Budgeting.Api.Payees;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace Budgeting.Api.Assistant;

/// <summary>
/// What the one save an assistant's changing tool is allowed may write (docs/SPEC.md 4.42, "What such a request can save"). The
/// server decides it here, not the tools: <see cref="AppDbContext"/>'s save override asks <see cref="Require"/> for that save and
/// throws on anything outside the list, as it does for every other save of a request on a key.
/// </summary>
internal static class AssistantChangeGuard
{
    public const string Refusal = "This request may change only what the assistant's two tools change.";

    private static readonly HashSet<string> TransactionFields =
    [
        nameof(Transaction.CategoryId), nameof(Transaction.IsIncome), nameof(Transaction.State), nameof(Transaction.NeedsApproval), nameof(Transaction.Revision),
    ];

    private static readonly HashSet<string> AccountTokens = [nameof(Account.Group), nameof(Account.IsClosed), nameof(Account.ReconcileRevision)];

    /// <summary>
    /// Holds the key the request was let in by, for the coming save, at the values it was read with: the save writes its row with
    /// <see cref="AssistantKey.KeyId"/>, <see cref="AssistantKey.IncludePayees"/> and <see cref="AssistantKey.MayChange"/> as its
    /// condition and changes nothing, so a key turned off, replaced or narrowed since fails the whole save. Call with the very key
    /// <c>/mcp</c> accepted, never one read again.
    /// </summary>
    public static void HoldKey(AppDbContext db, AssistantKey key)
    {
        db.Attach(key);
        db.Entry(key).Property(k => k.MayChange).IsModified = true;
    }

    /// <summary>Throws unless every change in the save is on the list, and the key is held at <paramref name="keyId"/>.</summary>
    public static void Require(ChangeTracker tracker, Guid keyId)
    {
        var changes = tracker.Entries().Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted).ToList();
        if (changes.Count == 0) return;
        var keysHeld = 0;
        foreach (var entry in changes)
        {
            if (entry.Entity is AssistantKey && IsKeyHold(entry, keyId))
            {
                keysHeld++;
                continue;
            }
            if (!IsAllowed(entry)) throw new InvalidOperationException(Refusal);
        }
        if (keysHeld != 1) throw new InvalidOperationException(Refusal);
    }

    private static bool IsAllowed(EntityEntry entry) => entry.Entity switch
    {
        Transaction => entry.State == EntityState.Modified && IsAllowedTransaction(entry),
        Payee => entry.State == EntityState.Modified && Only(entry, [nameof(Payee.IsProvisional)])
            && Original<bool>(entry, nameof(Payee.IsProvisional)) && !Current<bool>(entry, nameof(Payee.IsProvisional)),
        // A mark is added or written again, never removed: only Checked removes one.
        AssistantMark => entry.State is EntityState.Added or EntityState.Modified,
        Category => entry.State == EntityState.Modified && Only(entry, [nameof(Category.ItemsVersion)]) && Unchanged(entry),
        Account => entry.State == EntityState.Modified && Only(entry, AccountTokens) && Unchanged(entry),
        _ => false,
    };

    /// <summary>
    /// A top-level bank row that is not a transfer (a lone leg included), stored Uncleared and waiting, now still that, or Cleared and
    /// approved; nothing else of it changed. Which row it is, is read from the entry's own values, which nothing else of it may change.
    /// </summary>
    private static bool IsAllowedTransaction(EntityEntry entry)
    {
        if (!Only(entry, TransactionFields)) return false;
        if (Current<Guid?>(entry, nameof(Transaction.SplitParentId)) is not null || Current<Guid?>(entry, nameof(Transaction.TransferAccountId)) is not null
            || Current<Guid?>(entry, nameof(Transaction.TransferPairId)) is not null || !BankRows.IsBankImportId(Current<string?>(entry, nameof(Transaction.ImportId))))
            return false;
        if (Original<TransactionState>(entry, nameof(Transaction.State)) != TransactionState.Uncleared || !Original<bool>(entry, nameof(Transaction.NeedsApproval)))
            return false;
        var (state, waiting) = (Current<TransactionState>(entry, nameof(Transaction.State)), Current<bool>(entry, nameof(Transaction.NeedsApproval)));
        return (state == TransactionState.Uncleared && waiting) || (state == TransactionState.Cleared && !waiting);
    }

    /// <summary>The key held by <see cref="HoldKey"/>: nothing but the permission marked, which is and stays on, at the key the request was let in by.</summary>
    private static bool IsKeyHold(EntityEntry entry, Guid keyId) =>
        entry.State == EntityState.Modified && Only(entry, [nameof(AssistantKey.MayChange)]) && Unchanged(entry)
        && Original<bool>(entry, nameof(AssistantKey.MayChange))
        && Original<Guid>(entry, nameof(AssistantKey.KeyId)) == keyId && Current<Guid>(entry, nameof(AssistantKey.KeyId)) == keyId;

    private static bool Only(EntityEntry entry, ICollection<string> names) => entry.Properties.Where(p => p.IsModified).All(p => names.Contains(p.Metadata.Name));

    /// <summary>Every property marked modified holds the value it was read with: a hold.</summary>
    private static bool Unchanged(EntityEntry entry) => entry.Properties.Where(p => p.IsModified).All(p => Equals(p.OriginalValue, p.CurrentValue));

    private static T Original<T>(EntityEntry entry, string name) => (T)entry.Property(name).OriginalValue!;

    private static T Current<T>(EntityEntry entry, string name) => (T)entry.Property(name).CurrentValue!;
}
