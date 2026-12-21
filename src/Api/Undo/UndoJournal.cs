using System.Text.Json;
using System.Text.Json.Serialization;
using Budgeting.Api.Accounts;
using Budgeting.Api.Auth;
using Budgeting.Api.BankFeed;
using Budgeting.Api.Budget;
using Budgeting.Api.Categories;
using Budgeting.Api.Data;
using Budgeting.Api.Payees;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace Budgeting.Api.Undo;

/// <summary>
/// Records undo steps and keeps few of them (docs/SPEC.md 4.14). The only code that reads or writes
/// <see cref="UndoStep.Rows"/>, and with <c>BudgetRemoval</c> the only code that deletes steps.
/// <para>
/// The nine write paths call <see cref="RecordAsync"/> immediately before their one <c>SaveChanges</c>, so a step lands
/// with its change or not at all, and <see cref="PruneAsync"/> after the change has committed. Nothing here logs a
/// step's contents or an exception's message.
/// </para>
/// </summary>
public sealed class UndoJournal(AppDbContext db, TimeProvider time, IHttpContextAccessor http, ILogger<UndoJournal> logger)
{
    /// <summary>How many of a person's newest steps in a budget are kept.</summary>
    public const int KeptPerPerson = 20;

    /// <summary>
    /// A change whose step would hold more rows than this, after widening to whole transactions, records none. As many as
    /// All accounts shows and a bulk filter may change (raised from 2,000 on 3 December 2026), so recategorising everything a
    /// filter matches is one undo step.
    /// </summary>
    public const int MaxRows = TransactionQueries.MaxPageSize;

    /// <summary>Steps older than this are removed, and answer as gone even before they are.</summary>
    public static readonly TimeSpan KeptFor = TimeSpan.FromHours(24);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>The step the last <see cref="RecordAsync"/> in this request added, or null if it recorded none.</summary>
    public Guid? LastStepId { get; private set; }

    /// <summary>Set by <see cref="TooLarge"/> while one <see cref="RecordAsync"/> runs.</summary>
    private bool tooLarge;

    /// <summary>The signed-in person, or null when the request has none.</summary>
    public Guid? UserId() => http.HttpContext?.User is { } user ? AuthPrincipal.UserId(user) : null;

    /// <summary>
    /// Reads the change tracker (after <c>DetectChanges</c>) and adds the step the coming save records. A register step takes
    /// the added, changed and deleted transactions, tombstones, reconciliations and payee rules, widened to whole transactions; an
    /// allocation step takes allocations. <paramref name="withAllocations"/> (a register write that moves past months' allocations
    /// with a category change, owner 5 December 2026): a register step that also holds the allocations and moves-list rows the
    /// save changes, so the rows and the allocations are one step, undone and redone together. Any other budget-data change is a
    /// programming error and throws, whoever is signed in. Records nothing when the save changes nothing of the step's kind,
    /// when the step would hold more than <see cref="MaxRows"/> rows, or when there is no signed-in person. A bulk action passes
    /// <paramref name="whenTooLarge"/>: then a step that would hold more than <see cref="MaxRows"/> rows throws it, before the save,
    /// rather than let a change be made that cannot be undone (docs/SPEC.md 4.4); any other write still saves with no step.
    /// </summary>
    public async Task RecordAsync(UndoKind kind, bool withAllocations = false, Func<Exception>? whenTooLarge = null)
    {
        LastStepId = null;
        tooLarge = false;
        if (withAllocations && kind != UndoKind.Register) throw new ArgumentException("Only a register step holds allocations beside its rows.", nameof(withAllocations));
        db.ChangeTracker.DetectChanges();
        RequireOnlyChangesOfKind(kind, withAllocations);
        if (kind == UndoKind.Register) await RequireOpenForBalanceAsync();
        var rows = kind == UndoKind.Register ? await RegisterRowsAsync() : AllocationRows();
        if (tooLarge && whenTooLarge is not null) throw whenTooLarge();
        if (rows is not null && withAllocations) rows.Allocations = PendingAllocations();
        if (rows is null || UserId() is not Guid userId) return;

        var step = new UndoStep
        {
            UserId = userId,
            CreatedTicks = time.GetUtcNow().UtcTicks,
            Kind = kind,
            Format = UndoStep.CurrentFormat,
            Rows = JsonSerializer.Serialize(rows, Json),
        };
        db.Add(step);
        LastStepId = step.Id;
    }

    /// <summary>
    /// A closed account's balance stays where the close left it (security review, 21 December 2026; docs/SPEC.md 4.4). Every hand
    /// register write records a step here, and importers never do, so this is the one place the rule is kept: a top-level row
    /// added to or removed from an account, or one whose amount, account or transfer changes, refuses the write with 409
    /// <see cref="TransactionWriter.AccountClosedCode"/> while that account (before or after) is closed. Split lines, categories,
    /// memos, payees, dates and states are open. Every account so judged open is held (<see cref="Account.HoldKind"/>), so a close
    /// landing before the save fails it rather than leaving a closed account with a balance.
    /// </summary>
    private async Task RequireOpenForBalanceAsync()
    {
        var ids = new HashSet<Guid>();
        foreach (var e in db.ChangeTracker.Entries<Transaction>())
        {
            var original = e.State == EntityState.Added ? null : e.OriginalValues;
            switch (e.State)
            {
                case EntityState.Added when e.Entity.SplitParentId is null:
                    ids.Add(e.Entity.AccountId);
                    break;
                case EntityState.Deleted when original!.GetValue<Guid?>(nameof(Transaction.SplitParentId)) is null:
                    ids.Add(original.GetValue<Guid>(nameof(Transaction.AccountId)));
                    break;
                case EntityState.Modified when original!.GetValue<Guid?>(nameof(Transaction.SplitParentId)) is null
                    && (original.GetValue<long>(nameof(Transaction.AmountCents)) != e.Entity.AmountCents
                        || original.GetValue<Guid>(nameof(Transaction.AccountId)) != e.Entity.AccountId
                        || original.GetValue<Guid?>(nameof(Transaction.TransferAccountId)) != e.Entity.TransferAccountId):
                    ids.Add(original.GetValue<Guid>(nameof(Transaction.AccountId)));
                    ids.Add(e.Entity.AccountId);
                    break;
            }
        }
        if (ids.Count == 0) return;
        var accounts = await db.Set<Account>().Where(a => ids.Contains(a.Id)).ToListAsync();
        if (accounts.Where(a => a.IsClosed).OrderBy(a => a.Name, StringComparer.Ordinal).ThenBy(a => a.Id).FirstOrDefault() is { } closed)
            throw Infrastructure.ApiProblem.Conflict(TransactionWriter.AccountClosedWords(closed.Name), TransactionWriter.AccountClosedCode);
        foreach (var account in accounts) Account.HoldKind(db, account);
    }

    /// <summary>
    /// Removes the person's steps in this budget beyond their newest <see cref="KeptPerPerson"/>, and every step in the
    /// budget older than <see cref="KeptFor"/>. Called after the write has committed, never inside an open transaction.
    /// Selects ids only; a failure is swallowed (logging only its type), so pruning never fails the write it follows.
    /// </summary>
    public async Task PruneAsync()
    {
        if (db.Database.CurrentTransaction is not null)
            throw new InvalidOperationException("Undo steps are pruned only after the write's transaction has committed.");
        try
        {
            var cutoff = time.GetUtcNow().UtcTicks - KeptFor.Ticks;
            var ids = await db.Set<UndoStep>().Where(s => s.CreatedTicks < cutoff).Select(s => s.Id).ToListAsync();
            if (UserId() is Guid userId)
            {
                ids.AddRange(await db.Set<UndoStep>().Where(s => s.UserId == userId)
                    .OrderByDescending(s => s.CreatedTicks).ThenByDescending(s => s.Id)
                    .Select(s => s.Id).Skip(KeptPerPerson).ToListAsync());
            }
            ids = ids.Distinct().ToList();
            if (ids.Count == 0) return;
            await db.Set<UndoStep>().Where(s => ids.Contains(s.Id)).ExecuteDeleteAsync();
        }
        catch (Exception ex)
        {
            logger.LogWarning("Pruning undo steps failed ({FailureType}); the write stands.", ex.GetType().Name);
        }
    }

    /// <summary>
    /// The step with this id in the current budget, tracked, if it belongs to the signed-in person, is of the current format
    /// and is no older than <see cref="KeptFor"/>; otherwise null, the same for every reason.
    /// </summary>
    public async Task<UndoStep?> FindAsync(Guid id)
    {
        if (UserId() is not Guid userId) return null;
        // Every condition is in the query, so another person's step, or one of another format or too old, is never read.
        var cutoff = time.GetUtcNow().UtcTicks - KeptFor.Ticks;
        return await db.Set<UndoStep>().SingleOrDefaultAsync(s =>
            s.Id == id && s.UserId == userId && s.Format == UndoStep.CurrentFormat && s.CreatedTicks >= cutoff);
    }

    /// <summary>What the step holds.</summary>
    public StepRows Read(UndoStep step) => JsonSerializer.Deserialize<StepRows>(step.Rows, Json)
        ?? throw new InvalidOperationException("An undo step holds no rows.");

    /// <summary>Stores what the step holds after an undo or redo changed it (the revisions beside removed rows).</summary>
    public void Rewrite(UndoStep step, StepRows rows) => step.Rows = JsonSerializer.Serialize(rows, Json);

    private void RequireOnlyChangesOfKind(UndoKind kind, bool withAllocations)
    {
        // Allocations, and the moves list's rows written in the same save, belong to an allocation step, or to a register step
        // that holds them beside its rows.
        var allocationsAllowed = kind == UndoKind.Allocation || withAllocations;
        foreach (var entry in db.ChangeTracker.Entries().Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
        {
            if (entry.Entity is not IBudgetOwned) continue;
            var allowed = entry.Entity switch
            {
                Transaction or ImportTombstone or Reconciliation => kind == UndoKind.Register,
                // The payee rule a hand edit makes automatically (docs/SPEC.md 4.12, "Made automatically"), undone with the rows.
                PayeeRule => kind == UndoKind.Register,
                // A bank match a merge makes, or an unmatch or delete removes (docs/SPEC.md 4.19), undone with the rows.
                BankMatch => kind == UndoKind.Register,
                Allocation => allocationsAllowed,
                // The moves list's rows, written in the same save as the allocations they describe.
                AllocationChange when entry.State == EntityState.Added => allocationsAllowed,
                Payee or PayeeName when entry.State == EntityState.Added => kind == UndoKind.Register,
                // Confirming a provisional payee (docs/SPEC.md 4.12), which undo never puts back, and the payment an edit taught
                // it (4.24), which it does.
                Payee when OnlyModified(entry, nameof(Payee.IsProvisional), nameof(Payee.PaymentAccountId)) => kind == UndoKind.Register,
                // A reconcile's revision, and the hold of an account at the kind a write judged a row on (Account.HoldKind), never a change of it.
                Account when OnlyModified(entry, nameof(Account.ReconcileRevision), nameof(Account.Group))
                    && Equals(entry.Property(nameof(Account.Group)).OriginalValue, entry.Property(nameof(Account.Group)).CurrentValue) => kind == UndoKind.Register,
                // A category a register write gives a row, held as a leaf at its ItemsVersion (CategoryRules.HoldAsLeaf).
                Category when OnlyModified(entry, nameof(Category.ItemsVersion)) => kind == UndoKind.Register,
                // Hiding a category clears it out (BudgetService.HideAsync): its allocations are the step; the hide, saved
                // with them, is not undone (docs/SPEC.md 4.14).
                Category when OnlyModified(entry, nameof(Category.IsHidden)) => kind == UndoKind.Allocation,
                // Hiding a group hides a closed account's payment category in it by that category's own guard, which holds the
                // account at the closed state it read (PaymentCategories.RequireCanHideAsync); only that hold passes, never a change of it.
                Account when OnlyModified(entry, nameof(Account.IsClosed)) && Equals(entry.Property(nameof(Account.IsClosed)).OriginalValue, entry.Property(nameof(Account.IsClosed)).CurrentValue)
                    => kind == UndoKind.Allocation,
                _ => false,
            };
            if (!allowed)
                throw new InvalidOperationException($"A {kind} undo step cannot record a change to {entry.Metadata.ClrType.Name}: this write path changes more than undo covers.");
        }
    }

    private static bool OnlyModified(EntityEntry entry, params string[] properties) =>
        entry.State == EntityState.Modified && entry.Properties.Where(p => p.IsModified).All(p => properties.Contains(p.Metadata.Name));

    private StepRows? AllocationRows()
    {
        var entries = PendingAllocations();
        return entries.Count == 0 ? null : new StepRows { Allocations = entries };
    }

    /// <summary>
    /// Each allocation the coming save changes: month, category, the amount before and after (a missing row is zero), only
    /// where the two differ. The one diff an allocation step and the moves list (<c>AllocationLog</c>) are both built from.
    /// </summary>
    public List<AllocationEntry> PendingAllocations()
    {
        db.ChangeTracker.DetectChanges();
        return db.ChangeTracker.Entries<Allocation>()
            .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .Select(e => new AllocationEntry(
                e.Entity.Month,
                e.Entity.CategoryId,
                e.State == EntityState.Added ? 0 : e.Property(a => a.AmountCents).OriginalValue,
                e.State == EntityState.Deleted ? 0 : e.Entity.AmountCents))
            .Where(a => a.Before != a.After)
            .OrderBy(a => a.Month).ThenBy(a => a.CategoryId)
            .ToList();
    }

    /// <summary>A row of a whole transaction as the change found and left it.</summary>
    private sealed record Imaged(TransactionImage? Before, int? BeforeRevision, TransactionImage? After, int? AfterRevision)
    {
        public bool Changed => Before is null || After is null || Before != After;

        public IEnumerable<TransactionImage> Images => new[] { Before, After }.OfType<TransactionImage>();
    }

    private StepRows? TooLarge()
    {
        tooLarge = true;
        return null;
    }

    private async Task<StepRows?> RegisterRowsAsync()
    {
        var tracked = db.ChangeTracker.Entries<Transaction>().ToDictionary(e => e.Entity.Id);
        var tombstones = db.ChangeTracker.Entries<ImportTombstone>()
            .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .Select(e => new TombstoneEntry
            {
                Id = e.Entity.Id,
                Before = e.State == EntityState.Added ? null : TombstoneImage.From((ImportTombstone)e.OriginalValues.ToObject()),
                After = e.State == EntityState.Deleted ? null : TombstoneImage.From(e.Entity),
            }).ToList();
        var reconciliations = db.ChangeTracker.Entries<Reconciliation>()
            .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .Select(e => new ReconciliationEntry
            {
                Id = e.Entity.Id,
                Before = e.State == EntityState.Added ? null : ReconciliationImage.From((Reconciliation)e.OriginalValues.ToObject()),
                After = e.State == EntityState.Deleted ? null : ReconciliationImage.From(e.Entity),
            }).ToList();

        var payeeRules = db.ChangeTracker.Entries<PayeeRule>()
            .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .Select(e => new PayeeRuleEntry
            {
                Id = e.Entity.Id,
                Before = e.State == EntityState.Added ? null : PayeeRuleImage.From((PayeeRule)e.OriginalValues.ToObject()),
                After = e.State == EntityState.Deleted ? null : PayeeRuleImage.From(e.Entity),
            })
            .Where(r => r.Before != r.After)
            .ToList();

        var payeePayments = db.ChangeTracker.Entries<Payee>()
            .Where(e => e.State == EntityState.Modified)
            .Select(e => new PayeePaymentEntry(e.Entity.Id, e.Property(p => p.PaymentAccountId).OriginalValue, e.Entity.PaymentAccountId))
            .Where(p => p.Before != p.After)
            .ToList();

        var bankMatches = db.ChangeTracker.Entries<BankMatch>()
            .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .Select(e => new BankMatchEntry
            {
                Id = e.Entity.Id,
                Before = e.State == EntityState.Added ? null : BankMatchImage.From((BankMatch)e.OriginalValues.ToObject()),
                After = e.State == EntityState.Deleted ? null : BankMatchImage.From(e.Entity),
            })
            .Where(m => m.Before != m.After)
            .ToList();

        var step = new Dictionary<Guid, Imaged>();
        foreach (var (id, entry) in tracked)
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted)) continue;
            var imaged = FromTracker(entry);
            if (imaged.Changed) step[id] = imaged;
        }
        if (step.Count == 0 && tombstones.Count == 0 && reconciliations.Count == 0 && payeeRules.Count == 0 && bankMatches.Count == 0) return null;

        // Widen to whole transactions: a split's parent and every line, a transfer's other leg and every line under it.
        HashSet<Guid> parents = [], pairs = [], ids = [];
        while (true)
        {
            var wanted = WantedBy(step.Values, parents, pairs, ids);
            if (!wanted) break;
            foreach (var (id, entry) in tracked)
                if (!step.ContainsKey(id) && Belongs(Images(entry), parents, pairs, ids)) step[id] = FromTracker(entry);
            if (step.Count > MaxRows) return TooLarge();
            var stored = await db.Set<Transaction>().AsNoTracking()
                .Where(t => ids.Contains(t.Id)
                    || (t.SplitParentId != null && parents.Contains(t.SplitParentId.Value))
                    || (t.TransferPairId != null && pairs.Contains(t.TransferPairId.Value)))
                .ToListAsync();
            foreach (var row in stored.Where(r => !tracked.ContainsKey(r.Id) && !step.ContainsKey(r.Id)))
            {
                var image = TransactionImage.From(row);
                step[row.Id] = new Imaged(image, row.Revision, image, row.Revision);
            }
            if (step.Count > MaxRows) return TooLarge();
        }

        var count = step.Count + tombstones.Count + reconciliations.Count + payeeRules.Count + bankMatches.Count;
        if (count > MaxRows) return TooLarge();

        var context = ContextRows(step);
        return new StepRows
        {
            Transactions = step.OrderBy(r => r.Value.Images.First().SplitParentId is null ? 0 : 1).ThenBy(r => r.Value.Images.First().CreatedAt).ThenBy(r => r.Key)
                .Select(r => new TransactionEntry
                {
                    Id = r.Key,
                    Before = r.Value.Before,
                    BeforeRevision = r.Value.BeforeRevision,
                    After = r.Value.After,
                    AfterRevision = r.Value.AfterRevision,
                    Context = context.Contains(r.Key),
                }).ToList(),
            Tombstones = tombstones,
            Reconciliations = reconciliations,
            PayeeRules = payeeRules,
            PayeePayments = payeePayments,
            BankMatches = bankMatches,
        };
    }

    private Imaged FromTracker(EntityEntry<Transaction> entry)
    {
        var revision = entry.Property(t => t.Revision);
        TransactionImage? before = null;
        int? beforeRevision = null;
        if (entry.State != EntityState.Added)
        {
            before = TransactionImage.From((Transaction)entry.OriginalValues.ToObject());
            beforeRevision = revision.OriginalValue;
        }
        TransactionImage? after = null;
        int? afterRevision = null;
        if (entry.State != EntityState.Deleted)
        {
            after = TransactionImage.From(entry.Entity);
            // What the save will store: a changed row goes up by one from the revision it was read at, a row only held keeps
            // its revision (AppDbContext.RevisionAfterSave); a new row starts at 0.
            afterRevision = entry.State == EntityState.Modified ? db.RevisionAfterSave(entry)
                : entry.State == EntityState.Added ? 0
                : revision.CurrentValue;
        }
        return new Imaged(before, beforeRevision, after, afterRevision);
    }

    private static IEnumerable<TransactionImage> Images(EntityEntry<Transaction> entry)
    {
        if (entry.State != EntityState.Added) yield return TransactionImage.From((Transaction)entry.OriginalValues.ToObject());
        if (entry.State != EntityState.Deleted) yield return TransactionImage.From(entry.Entity);
    }

    /// <summary>Adds to the sets what the rows' whole transactions need; true if anything was added.</summary>
    private static bool WantedBy(IEnumerable<Imaged> rows, HashSet<Guid> parents, HashSet<Guid> pairs, HashSet<Guid> ids)
    {
        var added = false;
        foreach (var image in rows.SelectMany(r => r.Images).ToList())
        {
            if (image.SplitParentId is Guid parent)
            {
                added |= ids.Add(parent);
                added |= parents.Add(parent);
            }
            else
            {
                added |= parents.Add(image.Id);
                if (image.TransferPairId is Guid pair) added |= pairs.Add(pair);
            }
        }
        return added;
    }

    private static bool Belongs(IEnumerable<TransactionImage> images, HashSet<Guid> parents, HashSet<Guid> pairs, HashSet<Guid> ids) =>
        images.Any(i => ids.Contains(i.Id)
            || (i.SplitParentId is Guid p && parents.Contains(p))
            || (i.TransferPairId is Guid q && pairs.Contains(q)));

    /// <summary>
    /// The other leg of a transfer, with any line under it, that the change left alone: in the step only to show the
    /// transfer is still the same transfer.
    /// </summary>
    private static HashSet<Guid> ContextRows(Dictionary<Guid, Imaged> step)
    {
        var context = new HashSet<Guid>();
        var legs = step.Where(r => r.Value.Images.Any(i => i.SplitParentId is null && i.TransferPairId is not null)).Select(r => r.Key).ToList();
        // The lines under each parent, indexed once: a step of thousands of rows is not scanned again for every leg.
        var linesOf = step.SelectMany(r => r.Value.Images.Where(i => i.SplitParentId is not null).Select(i => (Parent: i.SplitParentId!.Value, Id: r.Key)))
            .Distinct().ToLookup(x => x.Parent, x => x.Id);
        foreach (var leg in legs)
        {
            var rows = linesOf[leg].Prepend(leg).Distinct().ToList();
            if (rows.All(id => !step[id].Changed)) context.UnionWith(rows);
        }
        return context;
    }
}
