using Budgeting.Api.Accounts;
using Budgeting.Api.Categories;
using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
using Budgeting.Api.Ingest;
using Budgeting.Api.Scheduled;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;
using BudgetRow = Budgeting.Api.Budgets.Budget;

namespace Budgeting.Api.Import;

/// <summary>
/// The only code that writes an import (SPEC 4.11). Applies a plan as it is, in one serialisable database transaction: groups,
/// categories and accounts, then every row through <see cref="TransactionWriter"/> and <see cref="IngestService"/> (so every
/// write-path rule holds), then reconciliations and allocations, then closes. It saves more than once inside the transaction,
/// which is this operation's stated exception to one SaveChanges; any refusal or clash rolls all of it back.
/// <para>
/// The plan's reads are held to: every row the plan changes or deletes (both legs, every split line) is loaded once, before
/// the transaction, and written with the revision the plan saw as its original value, so an edit or reconcile committed at
/// any moment after the snapshot makes the save fail. Held rows are written at the first save so even a row the writes leave
/// as it is is checked; such a row keeps its revision (<see cref="Revisions.HoldUnchanged"/>).
/// </para>
/// <para>
/// Its cost grows with the plan, not the plan squared (SPEC 4.11, "Cost"): after the first save change detection is manual,
/// and what is known before the rows are written (stored import ids and tombstones, categories holding line items,
/// allocations) is read once inside the transaction.
/// </para>
/// </summary>
public sealed class ImportWriter(AppDbContext db, IngestService ingest, TransactionWriter writer, TimeProvider clock, Budget.BudgetSnapshotLoader budget)
{
    /// <summary>Tags the query that loads the rows a plan changes, so a test can interleave another writer just before it.</summary>
    public const string LoadTag = "import: load the rows the plan changes";

    public const string Changed = "Something in this budget changed while the import was being worked out. Nothing was imported; try again.";

    private readonly Dictionary<string, Account> _accounts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Category> _categories = new(StringComparer.Ordinal);
    private readonly HashSet<Transaction> _written = [];

    public async Task ApplyAsync(ImportPlan plan, CancellationToken ct)
    {
        var loaded = await LoadAndHoldAsync(plan, ct);

        // Serialisable, as every other allocation writer is (BudgetService): the apply reads every allocation and writes some,
        // and reads which categories hold line items before landing rows on them, so a fund underfunded run, any other
        // allocation write or a line item added meanwhile cannot interleave with it. A clash is the import's "try again".
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
        await CheckTargetAsync(plan, ct);
        var today = clock.Today();

        // Groups, categories (with their Needed) and accounts first: rows can only use categories that are saved.
        var groups = new Dictionary<string, CategoryGroup>(StringComparer.Ordinal);
        foreach (var g in plan.Groups)
        {
            var group = new CategoryGroup { Name = g.Name, SortOrder = g.SortOrder, ExternalId = g.SourceId };
            db.Add(group);
            groups[g.SourceId] = group;
        }
        foreach (var c in plan.Categories)
        {
            var category = new Category
            {
                GroupId = c.Group.Id ?? groups[c.Group.SourceId!].Id,
                Name = c.Name,
                Kind = CategoryKind.Normal,
                Priority = CategoryPriority.Important,
                SortOrder = c.SortOrder,
                IsHidden = c.Hidden,
                ExternalId = c.SourceId,
            };
            db.Add(category);
            _categories[c.SourceId] = category;
            if (c.Need is { } need) db.Add(new Need { CategoryId = category.Id, Kind = need.Kind, AmountCents = need.AmountCents, Mode = need.Mode });
        }
        foreach (var a in plan.Accounts)
        {
            _accounts[a.SourceId] = await AccountCreation.AddAsync(db, new NewAccount(a.Name, a.Group, a.TrackingKind)
            {
                ExternalId = a.SourceId,
                AsAt = a.Group == AccountGroup.Tracking ? today : null,
                OpeningCents = a.ValuationCents ?? 0,
                PaymentCategoryExternalId = a.PaymentCategorySourceId,
            }, today);
        }
        await db.SaveChangesAsync(ct);

        // From here change detection is manual (SPEC 4.11, "Cost"): with it automatic, every read of DbSet.Local, Entries or
        // an entry's state scans every tracked row, and the writes below make such reads for every row, so the apply grew
        // with the square of its size. The save override detects once before each save; nothing below reads a state that
        // depends on detection (only Added and Deleted, which are set when a row is added or removed).
        var autoDetect = db.ChangeTracker.AutoDetectChangesEnabled;
        db.ChangeTracker.AutoDetectChangesEnabled = false;
        try
        {
            writer.Lookups = await ImportLookups.LoadAsync(db, PlannedAccountIds(plan), PlannedPayeeIds(plan), plan.FirstImport, ct);
            await WriteRowsAndAllocationsAsync(plan, loaded, today, ct);
        }
        finally
        {
            writer.Lookups?.Dispose();
            writer.Lookups = null;
            db.ChangeTracker.AutoDetectChangesEnabled = autoDetect;
        }
        await transaction.CommitAsync(ct);
    }

    /// <summary>Every account a planned row or its other side is written to, the accounts this apply created included.</summary>
    private List<Guid> PlannedAccountIds(ImportPlan plan)
    {
        var rows = plan.Creates.Select(c => c.Row).Concat(plan.Updates.Select(u => u.Row)).Concat(plan.Updates.Select(u => u.FormerOtherSide).OfType<PlannedRow>());
        var ids = new HashSet<Guid>();
        foreach (var r in rows)
        {
            ids.Add(AccountId(r.Account));
            if (r.Transfer is { } side) ids.Add(AccountId(side.Account));
        }
        return ids.ToList();
    }

    /// <summary>Every existing payee a planned row names by id.</summary>
    private static List<Guid> PlannedPayeeIds(ImportPlan plan) =>
        plan.Creates.Select(c => c.Row).Concat(plan.Updates.Select(u => u.Row)).Concat(plan.Updates.Select(u => u.FormerOtherSide).OfType<PlannedRow>())
            .Select(r => r.Payee?.Id).OfType<Guid>().Distinct().ToList();

    /// <summary>Rows, then reconciliations and allocations, then closes; runs with change detection manual.</summary>
    private async Task WriteRowsAndAllocationsAsync(ImportPlan plan, Dictionary<Guid, Transaction> loaded, DateOnly today, CancellationToken ct)
    {
        // Rows: changes, then removals, then new rows. Any refusal is fatal for the whole import.
        foreach (var u in plan.Updates)
        {
            var row = loaded[u.RowId];
            Transaction result;
            try
            {
                result = await writer.ApplyImportedAsync(row, Resolve(u.Row), u.FormerOtherSide is { } former ? Resolve(former) : null);
            }
            catch (ApiProblem problem)
            {
                throw Refused(u.Row.SourceId, problem);
            }
            await CollectAsync(result);
            if (u.FormerOtherSide is { } f && await writer.FindImportedAsync(AccountId(f.Account), f.ImportId) is { } formerLeg) _written.Add(formerLeg);
        }
        foreach (var d in plan.Deletes)
        {
            try
            {
                await writer.RemoveImportedAsync(loaded[d.RowId]);
            }
            catch (ApiProblem problem)
            {
                throw Refused(d.ImportId[ImportPlanner.ImportIdPrefix.Length..], problem);
            }
        }
        var now = Timestamps.ToMicroseconds(clock.GetUtcNow());
        var order = 0;
        foreach (var c in plan.Creates)
        {
            ImportedIngestResult result;
            try
            {
                result = await ingest.AddImportedAsync(Resolve(c.Row), now.AddMicroseconds(order++), skipPayeeLastCategory: true);
            }
            catch (ApiProblem problem)
            {
                throw Refused(c.Row.SourceId, problem);
            }
            if (result.Status != IngestStatus.Created || result.TransactionId is not Guid id)
                throw ApiProblem.Conflict($"The import stopped at {c.Row.SourceId} from YNAB: it was added or deleted here while the import ran. Nothing was imported; try again.");
            await CollectAsync(db.Set<Transaction>().Local.FindEntry(id)?.Entity ?? throw new InvalidOperationException("A row just created is tracked."));
        }

        foreach (var row in _written.Where(r => db.Entry(r).State != EntityState.Deleted && r.SplitParentId is null))
            row.ImportHash = Hash(row);
        await db.SaveChangesAsync(ct);

        foreach (var a in plan.Accounts)
            if (a.Reconciliation is { } r) db.Add(new Reconciliation { AccountId = _accounts[a.SourceId].Id, At = Timestamps.ToMicroseconds(r.At), BalanceCents = r.BalanceCents });

        // Allocations are history: written as the source has them. Every allocation
        // of the budget is read once, inside the transaction, and found by month and category (at most one each, by the
        // unique index); none is added or removed in this unit of work before this point. The planner never removes and sets
        // the same month and category.
        if (plan.AllocationRemovals.Count + plan.AllocationSets.Count > 0)
        {
            var stored = await db.Set<Allocation>().ToListAsync(ct);
            var byId = stored.ToDictionary(a => a.Id);
            var byKey = stored.ToDictionary(a => (a.Month, a.CategoryId));
            foreach (var r in plan.AllocationRemovals)
            {
                if (!byId.TryGetValue(r.AllocationId, out var allocation) || allocation.Month != r.Month || allocation.CategoryId != r.CategoryId)
                    throw ApiProblem.Conflict(Changed);
                db.Remove(allocation);
            }
            foreach (var s in plan.AllocationSets)
            {
                var categoryId = CategoryId(s.Category) ?? throw ApiProblem.Conflict(Changed);
                if (byKey.TryGetValue((s.Month, categoryId), out var allocation)) allocation.AmountCents = s.AmountCents;
                else
                {
                    allocation = new Allocation { Month = s.Month, CategoryId = categoryId, AmountCents = s.AmountCents };
                    db.Add(allocation);
                    byKey[(s.Month, categoryId)] = allocation;
                }
            }
        }

        await db.SaveChangesAsync(ct);

        // Closing reads balances and this month's Available (whether a payment category is hidden) from the database, so it
        // comes after the rows and allocations are saved.
        // The whole budget is read at most once for all of them (closes change no Available), not once per account.
        var closing = plan.Accounts.Where(a => a.CloseAfter).ToList();
        if (closing.Count == 0) return;
        var money = new Budget.MoneyAheadOnce(budget);
        foreach (var a in closing)
        {
            try
            {
                await AccountCreation.CloseAsync(db, _accounts[a.SourceId], today, money);
            }
            catch (ApiProblem problem)
            {
                throw Refused(a.SourceId, problem);
            }
        }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Loads every held row once and holds it at the plan's revision. A row the plan saw that is gone is a clash.</summary>
    private async Task<Dictionary<Guid, Transaction>> LoadAndHoldAsync(ImportPlan plan, CancellationToken ct)
    {
        var held = plan.Updates.SelectMany(u => u.Held).Concat(plan.Deletes.SelectMany(d => d.Held))
            .GroupBy(h => h.Id).Select(g => g.First()).ToList();
        if (held.Count == 0) return [];
        var ids = held.Select(h => h.Id).ToList();
        var rows = await db.Set<Transaction>().TagWith(LoadTag).Where(t => ids.Contains(t.Id)).ToListAsync(ct);
        if (rows.Count != ids.Count) throw ApiProblem.Conflict(Changed);
        var byId = rows.ToDictionary(r => r.Id);
        // Written at the first save with the plan's revision as the condition and as the value: that checks and locks every
        // held row, and one the apply then leaves as it is keeps its revision; one it changes rises once, at a later save.
        foreach (var h in held) Revisions.HoldUnchanged(db, byId[h.Id], h.Revision);
        return byId;
    }

    /// <summary>The target rule again, inside the transaction; a first import also records where the budget came from.</summary>
    private async Task CheckTargetAsync(ImportPlan plan, CancellationToken ct)
    {
        var budget = await db.Set<BudgetRow>().SingleOrDefaultAsync(b => b.Id == plan.BudgetId, ct) ?? throw ApiProblem.BudgetNotFound();
        var empty = !await db.Set<Account>().AnyAsync(ct) && !await db.Set<Category>().AnyAsync(ct) && !await db.Set<Transaction>().AnyAsync(ct);
        var first = ImportTarget.Check(budget.ImportSource, budget.ImportSourceId, empty, plan.SourcePlanId);
        if (first != plan.FirstImport) throw ApiProblem.Conflict(Changed);
        if (!first) return;
        budget.ImportSource = ImportTarget.Source;
        budget.ImportSourceId = plan.SourcePlanId;
    }

    private static ApiProblem Refused(string sourceId, ApiProblem problem) =>
        ApiProblem.Conflict($"The import stopped at {sourceId} from YNAB: {problem.Message} Nothing was imported.");

    /// <summary>The tracked rows, indexed once for the apply's rows (never walked per row, SPEC 4.11 "Cost").</summary>
    private TrackedRows Tracked => writer.Lookups?.Tracked ?? throw new InvalidOperationException("The apply's rows are written with its lookups set.");

    /// <summary>A written row and the other leg of its transfer, as the unit of work now stands.</summary>
    private Task CollectAsync(Transaction row)
    {
        _written.Add(row);
        if (row.TransferPairId is Guid pair)
            foreach (var leg in Tracked.Legs(pair))
                _written.Add(leg);
        return Task.CompletedTask;
    }

    /// <summary>The import hash of a row as it is about to be stored: memo trimmed, payee by id, its split lines as they now stand.</summary>
    private string Hash(Transaction row) => ImportHashing.Compute(row, Tracked.Lines(row.Id));

    /// <summary>
    /// The row as the write path takes it. An existing payee goes by the id the plan was given and a new one is created by
    /// name only (<see cref="ImportedRow.CreatesPayee"/>): the name is never looked up again (SPEC 4.12).
    /// </summary>
    private ImportedRow Resolve(PlannedRow r) => new(
        AccountId(r.Account),
        r.ImportId,
        r.Date,
        r.AmountCents,
        r.Payee?.NewName,
        CategoryId(r.Category),
        r.IsIncome,
        r.Memo,
        r.State,
        r.NeedsApproval,
        r.Splits?.Select(l => new SplitInput(CategoryId(l.Category), l.AmountCents, l.Memo)).ToList(),
        r.Transfer is { } s ? new ImportedTransferSide(AccountId(s.Account), s.ImportId, s.State, s.NeedsApproval, s.Memo) : null,
        r.IsStartingBalance)
    {
        PayeeId = r.Payee?.Id,
        CreatesPayee = r.Payee is { Id: null },
    };

    private Guid AccountId(AccountRef r) => r.Id ?? _accounts[r.SourceId!].Id;

    private Guid? CategoryId(CategoryRef? r) => r switch
    {
        null => null,
        { Id: Guid id } => id,
        { SourceId: string src } => _categories[src].Id,
        { PaymentOfAccount: string acct } => _accounts[acct].PaymentCategoryId,
        _ => null,
    };
}
