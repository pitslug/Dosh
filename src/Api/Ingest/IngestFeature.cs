using Budgeting.Api.Accounts;
using Budgeting.Api.BankFeed;
using Budgeting.Api.Categories;
using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
using Budgeting.Api.Payees;
using Budgeting.Api.Scheduled;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Ingest;

public sealed record IngestRow(string? ImportId, DateOnly? Date, long? AmountCents, string? PayeeName, string? Memo);

public sealed record IngestBatch(string? Source, List<IngestRow>? Transactions);

/// <summary>
/// What became of one arriving row. <see cref="Matched"/>: a bank row matched with a typed one (docs/SPEC.md 4.19); nothing was added.
/// <see cref="FromFile"/>: a bank feed row took over a bank file's row (4.31); nothing was added.
/// </summary>
public enum IngestStatus { Created, Duplicate, PreviouslyDeleted, Matched, FromFile }

public sealed record IngestRowResult(string ImportId, IngestStatus Status, Guid? TransactionId);

public sealed record IngestResult(int Created, int Duplicates, IReadOnlyList<IngestRowResult> Results);

/// <summary>
/// What happened to one imported row, or to both sides of an imported transfer, which are one result: either both
/// legs were created, or neither was. <see cref="OtherTransactionId"/> is the other leg of a created transfer, or the
/// row already on the other side when only that side exists.
/// </summary>
public sealed record ImportedIngestResult(IngestStatus Status, Guid? TransactionId, Guid? OtherTransactionId);

/// <summary>
/// What one pull of a link reads once, before its first row (<see cref="IngestService.LoadFedLookupsAsync"/>), so its rows
/// cost no query each: the account's bank feed import ids stored and deleted (tombstones), the payees its rows name that
/// already exist (tracked, by normalised name), the payee a payee rule gives each name a rule matches (docs/SPEC.md 4.12,
/// "Payee rules"; tracked, by normalised name), and what the payee's category (<see cref="Payees.PayeeCategory"/>) needs for
/// all those payees. <see cref="IngestService.AddFedAsync"/> adds each row it creates to <see cref="Stored"/>, so the same id twice in one
/// pull is created once.
/// </summary>
public sealed class FedLookups(Guid accountId, HashSet<string> stored, HashSet<string> deleted, IReadOnlyDictionary<string, Payee> payeesFound,
    IReadOnlySet<Guid> categoriesWithItems, IReadOnlyDictionary<string, Payee>? ruledPayees = null)
{
    public Guid AccountId { get; } = accountId;
    public HashSet<string> Stored { get; } = stored;
    public HashSet<string> Deleted { get; } = deleted;
    public IReadOnlyDictionary<string, Payee> PayeesFound { get; } = payeesFound;
    public IReadOnlySet<Guid> CategoriesWithItems { get; } = categoriesWithItems;

    /// <summary>The payee the winning rule (<see cref="PayeeRules.Match"/>) gives each name a rule matches, by normalised name.</summary>
    public IReadOnlyDictionary<string, Payee> RuledPayees { get; } = ruledPayees ?? new Dictionary<string, Payee>();

    /// <summary>The payee's category (docs/SPEC.md 4.12) for every payee in <see cref="PayeesFound"/> and <see cref="RuledPayees"/>.</summary>
    public required PayeeCategory PayeeCategory { get; init; }

    /// <summary>
    /// The typed rows a bank row may be matched with (docs/SPEC.md 4.19), read with the rest, or null when the caller matches
    /// nothing (Unmatch adding its bank row back).
    /// </summary>
    public FedCandidates? Typed { get; init; }

    /// <summary>
    /// The bank file's row each new bank feed row of a pull takes over (docs/SPEC.md 4.31, <see cref="BankMatching.PairFileRows"/>), by the
    /// feed row's import id, tracked; null when the caller takes over nothing (anything but a pull).
    /// </summary>
    public Dictionary<string, Transaction>? FromFile { get; init; }

    /// <summary>What turns a row into a payment to a card or loan (docs/SPEC.md 4.24); null when no row may be one: not a pull, or no payee of its rows is set to be one.</summary>
    public FedPayments? Payments { get; init; }
}

/// <summary>
/// The open cards and loans the pull's payees are set to pay (docs/SPEC.md 4.24; tracked, by id), and the plain bank feed rows on
/// them near the pull's dates, approved or not, any of which may be the same payment seen from the other side.
/// </summary>
public sealed record FedPayments(IReadOnlyDictionary<Guid, Account> Targets, IReadOnlyList<OtherSideBankRow> OtherSide);

public sealed record OtherSideBankRow(Guid AccountId, DateOnly Date, long AmountCents);

/// <summary>
/// The typed rows on the account stored before the pull that a bank row of it could match (docs/SPEC.md 4.19), tracked, with
/// what judging and changing them needs: their split lines, every top-level row sharing a transfer leg's pair id, and the
/// pairs <see cref="BankMatching.Pair"/> makes of them and the pull's new bank rows, judged once over all of them so the order
/// rows arrive in decides nothing. A typed row is in at most one pair.
/// </summary>
public sealed class FedCandidates(Dictionary<string, Transaction> pairs, ILookup<Guid, Transaction> lines, ILookup<Guid, Transaction> sharing)
{
    /// <summary>The typed row each bank row of the pull takes, by import id (<see cref="BankMatching.Pair"/>), worked out before the first row.</summary>
    public Dictionary<string, Transaction> Pairs { get; } = pairs;
    public ILookup<Guid, Transaction> Lines { get; } = lines;
    public ILookup<Guid, Transaction> Sharing { get; } = sharing;
}

/// <summary>
/// What an HTTP ingest batch reads once, before its first row (docs/SPEC.md 4.5): the payees its rows name that exist (tracked, by
/// normalised name) and the payee's category for all of them (<see cref="Payees.PayeeCategory"/>).
/// </summary>
public sealed record IngestBatchLookups(IReadOnlyDictionary<string, Payee> PayeesFound, PayeeCategory PayeeCategory);

public sealed class IngestFeature : IFeature
{
    public void AddServices(IServiceCollection services, IConfiguration configuration) =>
        services.AddScoped<IngestService>();

    public void MapEndpoints(IEndpointRouteBuilder api)
    {
    }

    public void MapBudgetEndpoints(RouteGroupBuilder budget)
    {
        var group = budget.MapGroup("/ingest").AddEndpointFilter<ApiErrorFilter>();
        // Read by hand, not bound: a bound body is read before the budget filter, and this one may be large.
        group.MapPost("/accounts/{id:guid}/transactions", async (Guid id, HttpContext http, IngestService ingest) =>
            await ingest.IngestAsync(id, await BodyLimits.ReadJsonAsync<IngestBatch>(http.Request))).WithBodyLimit(BodyLimits.IngestBatch);
    }
}

/// <summary>
/// The one way transactions arrive from outside the UI (SPEC 4.5 and 4.11), behind both the ingest endpoint and the
/// importer. Idempotent on (account, importId); an import id the user deleted is never created again. Every row passes
/// <see cref="TransactionShape.Check"/> before it is saved; nothing is matched to a need by a date or a pay (docs/SPEC.md 4.15).
/// </summary>
public sealed class IngestService(AppDbContext db, PayeeDirectory payees, TransactionWriter writer)
{
    /// <summary>
    /// The endpoint's batch (SPEC 4.5, unchanged): plain rows, uncleared and waiting for approval, taking the payee's category
    /// (<see cref="PayeeCategory"/>) if any. Saved with one SaveChanges, so all of it lands or none.
    /// </summary>
    public async Task<IngestResult> IngestAsync(Guid accountId, IngestBatch batch)
    {
        var account = await db.Set<Account>().FindAsync(accountId) ?? throw ApiProblem.NotFound($"There is no account with id {accountId}.");
        RequireIngestible(account, isTransfer: false);
        var rows = batch.Transactions ?? throw ApiProblem.BadInput("transactions is required.");
        if (rows.Count > MaxBatchRows)
            throw ApiProblem.BadInput(FormattableString.Invariant($"A batch can have at most {MaxBatchRows:N0} transactions. Nothing was imported."));
        RequireComplete(rows);

        var importIds = rows.Select(r => r.ImportId!).Distinct().ToList();
        var existing = await db.Set<Transaction>()
            .Where(t => t.AccountId == accountId && t.ImportId != null && importIds.Contains(t.ImportId))
            .ToDictionaryAsync(t => t.ImportId!, t => t.Id);
        var deleted = (await db.Set<ImportTombstone>()
            .Where(t => t.AccountId == accountId && importIds.Contains(t.ImportId))
            .Select(t => t.ImportId)
            .ToListAsync()).ToHashSet();

        // The batch's payees that exist, and the payee's category for all of them, read once: a batch's reads do not grow with the
        // payees it names (docs/SPEC.md 4.5, 4.12).
        var found = await payees.PreloadAsync(rows.Where(r => !string.IsNullOrWhiteSpace(r.PayeeName)).Select(r => r.PayeeName!));
        var lookups = new IngestBatchLookups(found, await PayeeCategory.LoadAsync(db, [.. found.Values.DistinctBy(p => p.Id)]));

        var now = Timestamps.ToMicroseconds(DateTimeOffset.UtcNow);
        var results = new List<IngestRowResult>();
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            var importId = row.ImportId!;
            if (deleted.Contains(importId))
            {
                results.Add(new IngestRowResult(importId, IngestStatus.PreviouslyDeleted, null));
            }
            else if (existing.TryGetValue(importId, out var existingId))
            {
                results.Add(new IngestRowResult(importId, IngestStatus.Duplicate, existingId));
            }
            else
            {
                var created = await CreateAsync(account, row, now.AddMicroseconds(i), batch: lookups);
                existing[importId] = created.Id;
                results.Add(new IngestRowResult(importId, IngestStatus.Created, created.Id));
            }
        }

        await db.SaveChangesAsync();
        var createdCount = results.Count(r => r.Status == IngestStatus.Created);
        return new IngestResult(createdCount, results.Count - createdCount, results);
    }

    /// <summary>
    /// The importer's way in (SPEC 4.11, "Ingest"): one row, or one transfer as a pair, with what the endpoint's body
    /// can never carry: a category, the income flag, split lines, a transfer whose legs have their own import id,
    /// state, approval and memo, the state and approval, a starting balance, and a leg on a tracking account (a
    /// tracking account takes only transfer legs). The payee's category (<see cref="PayeeCategory"/>) is applied, as the endpoint does, only to
    /// a plain row with no category, no income and no split, and never when <paramref name="skipPayeeLastCategory"/>.
    /// <para>
    /// A row whose (account, importId) already exists is a <see cref="IngestStatus.Duplicate"/>, and one deleted here
    /// is <see cref="IngestStatus.PreviouslyDeleted"/>. A transfer checks both sides' (account, importId) first: if
    /// either exists or was deleted here, neither leg is created and the pair is that one result (deleted wins).
    /// </para>
    /// <para>
    /// Contract: this method changes the unit of work only and never calls SaveChanges, so the importer can write a
    /// whole plan in its one database transaction. Rows added earlier in the same unit of work count as existing.
    /// A row that breaks a rule is refused by throwing <see cref="ApiProblem"/>, with nothing added for it (every check
    /// comes before the first change); even so, a throw means the caller must abandon the whole unit of work. A row this
    /// method created may be changed or removed later in the same unit of work through
    /// <see cref="TransactionWriter.ApplyImportedAsync"/> and <see cref="TransactionWriter.RemoveImportedAsync"/>. Categories
    /// the row uses must already be saved (whether a category holds line items is read from the database); accounts
    /// may be new in the unit of work.
    /// </para>
    /// </summary>
    internal async Task<ImportedIngestResult> AddImportedAsync(ImportedRow row, DateTimeOffset createdAt, bool skipPayeeLastCategory)
    {
        DateBounds.Check(row.Date, "date");
        if (string.IsNullOrWhiteSpace(row.ImportId)) throw ApiProblem.BadInput("An imported transaction needs an importId.");
        FieldLimits.Check(row.ImportId, FieldLimits.ImportId, "importId");
        FieldLimits.Check(row.PayeeName?.Trim(), FieldLimits.Name, "payeeName");
        FieldLimits.Check(row.Memo?.Trim(), FieldLimits.Memo, "memo");
        var account = await db.Set<Account>().FindAsync(row.AccountId) ?? throw ApiProblem.NotFound($"There is no account with id {row.AccountId}.");
        RequireIngestible(account, isTransfer: row.Transfer is not null);

        var side = row.Transfer;
        if (side is not null)
        {
            if (string.IsNullOrWhiteSpace(side.ImportId)) throw ApiProblem.BadInput("Each side of an imported transfer needs an importId.");
            FieldLimits.Check(side.ImportId, FieldLimits.ImportId, "importId");
            FieldLimits.Check(side.Memo?.Trim(), FieldLimits.Memo, "memo");
        }

        // Both sides are judged before anything is created, so a pair is created whole or not at all.
        if (await writer.IsTombstonedAsync(row.AccountId, row.ImportId)
            || (side is not null && await writer.IsTombstonedAsync(side.AccountId, side.ImportId)))
            return new ImportedIngestResult(IngestStatus.PreviouslyDeleted, null, null);
        var here = await writer.FindImportedAsync(row.AccountId, row.ImportId);
        var there = side is null ? null : await writer.FindImportedAsync(side.AccountId, side.ImportId);
        if (here is not null || there is not null)
            return new ImportedIngestResult(IngestStatus.Duplicate, here?.Id, there?.Id);

        if (!skipPayeeLastCategory && row is { CategoryId: null, IsIncome: false, Splits: null, Transfer: null, IsStartingBalance: false })
            row = await PayeeCategoryAsync(row, account) is { } pick ? row with { CategoryId = pick.CategoryId, IsIncome = pick.IsIncome } : row;

        var created = await writer.ApplyImportedAsync(null, row, createdAt: createdAt);
        var otherLeg = created.TransferPairId is null ? null
            : writer.TrackedOtherLeg(created) ?? throw new InvalidOperationException("A transfer just written has its other leg tracked.");
        return new ImportedIngestResult(IngestStatus.Created, created.Id, otherLeg?.Id);
    }

    /// <summary>
    /// What a pull's rows on <paramref name="accountId"/> need to know, read once (SPEC 4.18 "Pulling"): the bank feed import
    /// ids stored and deleted (narrowed to the account and bank rows' import ids, <see cref="BankRows.IsBankImportId"/>: a pull or a bank file import alike), the payees named by
    /// <paramref name="payeeNames"/> that exist (<see cref="PayeeDirectory.PreloadAsync"/>), the budget's payee rules with their
    /// payees, judged once per name (<see cref="PayeeRules.Match"/>; docs/SPEC.md 4.12, "Payee rules"), the categories used with
    /// all those payees (<see cref="PayeeDirectory.UsedCategoriesAsync"/>), the categories their Suggested answers name
    /// (<see cref="PayeeCategory"/>; tracked, read before the line-item check, as a leaf hold needs) and which of those hold line items.
    /// With <paramref name="matchTyped"/>, also the typed rows the rows could be matched with (docs/SPEC.md 4.19,
    /// <see cref="FedCandidates"/>): those on the account in the window of any row's date with any row's amount, their split
    /// lines and other legs, and the accounts they name. With <paramref name="payments"/> (a pull), also what makes a row a payment
    /// (docs/SPEC.md 4.24, <see cref="FedPayments"/>). With <paramref name="takeOverFiles"/> (a pull), also the bank file's rows its
    /// new rows take over (docs/SPEC.md 4.31, <see cref="FedLookups.FromFile"/>), read in one query. With <paramref name="bringBack"/> (a bank file import bringing back rows deleted
    /// earlier, docs/SPEC.md 4.31), the tombstones of those import ids on the account are removed from the unit of work and the ids
    /// are not read as deleted, so each row enters exactly as a new row does, in the caller's one save. Fourteen queries at most,
    /// however many rows, rules, candidates, payments or rows brought back.
    /// </summary>
    internal async Task<FedLookups> LoadFedLookupsAsync(Guid accountId, IReadOnlyCollection<FeedRow> rows, CancellationToken ct, bool matchTyped = true, bool payments = false,
        IReadOnlyCollection<string>? bringBack = null, bool takeOverFiles = false)
    {
        var names = rows.Select(r => r.PayeeName).ToList();
        var stored = await db.Set<Transaction>().Where(t => t.AccountId == accountId).WithBankImportId()
            .Select(t => t.ImportId!).ToListAsync(ct);
        var deleted = await db.Set<ImportTombstone>().Where(t => t.AccountId == accountId).WithBankImportId()
            .Select(t => t.ImportId).ToListAsync(ct);
        if (bringBack is { Count: > 0 })
        {
            // Rows deleted earlier that the import brings back (docs/SPEC.md 4.31): their tombstones go in the caller's save, and
            // the rows enter as new ones do, matching included.
            var ids = bringBack.ToList();
            var tombstones = await db.Set<ImportTombstone>().Where(t => t.AccountId == accountId && ids.Contains(t.ImportId)).ToListAsync(ct);
            db.RemoveRange(tombstones);
            var back = tombstones.Select(t => t.ImportId).ToHashSet(StringComparer.Ordinal);
            deleted = deleted.Where(id => !back.Contains(id)).ToList();
        }
        var found = await payees.PreloadAsync(names, ct);
        var ruled = await RuledPayeesAsync(names, ct);
        var (candidates, related) = matchTyped ? await CandidatesAsync(accountId, rows, ct) : ([], []);
        var named = found.Values.Concat(ruled.Values).DistinctBy(p => p.Id).ToList();
        var used = await PayeeDirectory.UsedCategoriesAsync(db, named, ct);
        var pays = payments ? await PaymentsAsync(named, rows, ct) : null;
        var lastIds = PayeeCategory.CategoryIds(named, used)
            .Concat(candidates.Concat(related).Select(t => t.CategoryId).OfType<Guid>())
            .Concat((pays?.Targets.Values ?? []).Select(a => a.PaymentCategoryId).OfType<Guid>()).Distinct().ToList();
        var withItems = new HashSet<Guid>();
        if (lastIds.Count > 0)
        {
            await db.Set<Category>().Where(c => lastIds.Contains(c.Id)).LoadAsync(ct);
            withItems = (await db.Set<Category>().Where(c => c.ParentId != null && lastIds.Contains(c.ParentId.Value))
                .Select(c => c.ParentId!.Value).Distinct().ToListAsync(ct)).ToHashSet();
        }
        // The new bank rows, judged once: a file row taken over (4.31) comes first, and a bank row that takes one matches no typed row.
        var arriving = rows.Where(r => !stored.Contains(r.ImportId) && !deleted.Contains(r.ImportId))
            .Select(r => new BankMatching.BankSide(r.ImportId, r.Date, r.AmountCents)).ToList();
        var fromFile = takeOverFiles ? BankMatching.PairFileRows(await FileRowsNearAsync(accountId, rows, ct), arriving, accountId) : null;
        if (fromFile is { Count: > 0 }) arriving = arriving.Where(b => !fromFile.ContainsKey(b.ImportId)).ToList();
        FedCandidates? typed = null;
        if (matchTyped)
        {
            // Everything the shape check reads is tracked by now: no query per row.
            var accountIds = candidates.Concat(related).Select(t => t.TransferAccountId).OfType<Guid>().Append(accountId).ToHashSet();
            var accounts = db.Set<Account>().Local.Where(a => accountIds.Contains(a.Id)).ToDictionary(a => a.Id, ShapeAccount.From);
            var categories = db.Set<Category>().Local.Where(c => lastIds.Contains(c.Id)).ToDictionary(c => c.Id, c => ShapeCategory.From(c, withItems.Contains(c.Id)));
            var lines = related.Where(t => t.SplitParentId is not null).OrderBy(t => t.CreatedAt).ThenBy(t => t.Id).ToLookup(t => t.SplitParentId!.Value);
            var sharing = candidates.Concat(related).Where(t => t.SplitParentId is null && t.TransferPairId is not null).DistinctBy(t => t.Id).ToLookup(t => t.TransferPairId!.Value);
            // Only a candidate whose shape the match allows, and only bank rows that will be new, take part in the pairing.
            var fitting = candidates.Where(t => Fits(t, lines, sharing, accounts, categories)).ToList();
            // A leg whose reconciled other leg would move takes only a bank row on its own date.
            var locked = fitting.Where(t => BankMatching.DateLocked(LegOf(t, sharing).Leg)).ToHashSet();
            // A leg whose other leg is a bank feed row may wait a week for its own (docs/SPEC.md 4.24).
            var waitsLonger = fitting.Where(t => LegOf(t, sharing).Leg is { } leg && BankMatching.IsBankRow(leg)).ToHashSet();
            typed = new FedCandidates(BankMatching.Pair(fitting, arriving, accountId, locked.Contains, waitsLonger.Contains), lines, sharing);
        }
        var payeeCategory = new PayeeCategory(used, id => db.Set<Category>().Local.FindEntry(id)?.Entity, withItems);
        return new FedLookups(accountId, stored.ToHashSet(StringComparer.Ordinal), deleted.ToHashSet(StringComparer.Ordinal), found, withItems, ruled)
        {
            Typed = typed, PayeeCategory = payeeCategory, Payments = pays, FromFile = fromFile,
        };
    }

    /// <summary>
    /// The bank file's rows on the account (top level, <c>file:</c>) that any of <paramref name="rows"/> could take over: within
    /// <see cref="BankMatching.FileDays"/> of some row's date and with some row's amount, tracked, reconciled ones included. One query.
    /// </summary>
    private async Task<List<Transaction>> FileRowsNearAsync(Guid accountId, IReadOnlyCollection<FeedRow> rows, CancellationToken ct)
    {
        if (rows.Count == 0) return [];
        var from = rows.Min(r => r.Date).AddDays(-BankMatching.FileDays);
        var to = rows.Max(r => r.Date).AddDays(BankMatching.FileDays);
        var amounts = rows.Select(r => r.AmountCents).Distinct().ToList();
        return await db.Set<Transaction>()
            .Where(t => t.AccountId == accountId && t.SplitParentId == null && t.ImportId != null && t.ImportId.StartsWith(FileImport.FileRows.ImportIdPrefix)
                && t.Date >= from && t.Date <= to && amounts.Contains(t.AmountCents))
            .ToListAsync(ct);
    }

    /// <summary>The payments <paramref name="named"/> are set to make (docs/SPEC.md 4.24), or null for none: two queries at most, none when no payee is set.</summary>
    private async Task<FedPayments?> PaymentsAsync(IEnumerable<Payee> named, IReadOnlyCollection<FeedRow> rows, CancellationToken ct)
    {
        var ids = named.Select(p => p.PaymentAccountId).OfType<Guid>().Distinct().ToList();
        if (ids.Count == 0) return null;
        var targets = await db.Set<Account>()
            .Where(a => ids.Contains(a.Id) && !a.IsClosed && (a.Group == AccountGroup.Credit || a.Group == AccountGroup.Loan)).ToDictionaryAsync(a => a.Id, ct);
        if (targets.Count == 0) return null;
        var from = rows.Min(r => r.Date).AddDays(-BankMatching.PaymentDays);
        var to = rows.Max(r => r.Date).AddDays(BankMatching.PaymentDays);
        var otherSide = await db.Set<Transaction>()
            .Where(t => ids.Contains(t.AccountId) && t.SplitParentId == null && t.TransferAccountId == null && t.Date >= from && t.Date <= to)
            .WithBankImportId()
            .Select(t => new OtherSideBankRow(t.AccountId, t.Date, t.AmountCents)).ToListAsync(ct);
        return new FedPayments(targets, otherSide);
    }

    /// <summary>
    /// The typed rows (<see cref="BankMatching.IsTyped"/>) on the account that any of <paramref name="rows"/> could match: in the
    /// window of some row's date and with some row's amount, tracked. Then, when there are any, their split lines and every
    /// top-level row sharing a transfer leg's pair id (tracked), and the accounts those are on or name (loaded into the unit of
    /// work). Three queries at most. Only rows stored now are candidates, so a row typed after this read is never matched.
    /// </summary>
    private async Task<(List<Transaction> Candidates, List<Transaction> Related)> CandidatesAsync(Guid accountId, IReadOnlyCollection<FeedRow> rows, CancellationToken ct)
    {
        if (rows.Count == 0) return ([], []);
        var from = rows.Min(r => r.Date).AddDays(-BankMatching.PaymentDays); // the widest window; Pair narrows it
        var to = rows.Max(r => r.Date).AddDays(BankMatching.DaysAfter);
        var amounts = rows.Select(r => r.AmountCents).Distinct().ToList();
        var candidates = await db.Set<Transaction>()
            .Where(t => t.AccountId == accountId && t.SplitParentId == null && t.ImportId == null && !t.IsStartingBalance && !t.IsBalancing
                && t.State != TransactionState.Reconciled && t.Date >= from && t.Date <= to && amounts.Contains(t.AmountCents))
            .ToListAsync(ct);
        if (candidates.Count == 0) return ([], []);
        var ids = candidates.Select(t => t.Id).ToList();
        var pairIds = candidates.Select(t => t.TransferPairId).OfType<Guid>().Distinct().ToList();
        var related = await db.Set<Transaction>()
            .Where(t => (t.SplitParentId != null && ids.Contains(t.SplitParentId.Value))
                || (t.SplitParentId == null && t.TransferPairId != null && pairIds.Contains(t.TransferPairId.Value)))
            .ToListAsync(ct);
        var accountIds = candidates.Concat(related).Select(t => t.TransferAccountId).OfType<Guid>().Concat(related.Select(t => t.AccountId)).Distinct().ToList();
        if (accountIds.Count > 0) await db.Set<Account>().Where(a => accountIds.Contains(a.Id)).LoadAsync(ct);
        return (candidates, related);
    }

    /// <summary>
    /// The payee the winning rule gives each of <paramref name="names"/> that a rule matches, by normalised name: every rule and
    /// its payee read in one query (tracked, so the row's payee is the one the unit of work holds), then judged in memory.
    /// </summary>
    private async Task<Dictionary<string, Payee>> RuledPayeesAsync(List<string> names, CancellationToken ct)
    {
        var ruled = new Dictionary<string, Payee>(StringComparer.Ordinal);
        if (names.Count == 0) return ruled;
        var rules = await db.Set<PayeeRule>()
            .Join(db.Set<Payee>(), r => r.PayeeId, p => p.Id, (r, p) => new { Rule = r, Payee = p })
            .ToListAsync(ct);
        if (rules.Count == 0) return ruled;
        var payeeOf = rules.ToDictionary(r => r.Rule.Id, r => r.Payee);
        foreach (var key in names.Select(Payee.Normalise).Where(k => k.Length > 0).Distinct())
            if (PayeeRules.Match(key, rules.Select(r => r.Rule)) is { } rule) ruled[key] = payeeOf[rule.Id];
        return ruled;
    }

    /// <summary>
    /// The bank feed's way in (docs/SPEC.md 4.18 "Pulling", step 4): one plain row, as the endpoint makes it (Uncleared,
    /// waiting for approval, the payee's category (<see cref="PayeeCategory"/>) if any), from a pull rather than an HTTP body. An import id
    /// already on the account is <see cref="IngestStatus.Duplicate"/> and one the person deleted is
    /// <see cref="IngestStatus.PreviouslyDeleted"/>, never created again, judged from <paramref name="known"/>
    /// (<see cref="LoadFedLookupsAsync"/>, read in the same unit of work before its first row, with this row's payee name among
    /// those it was given). A payee rule matching the name decides the payee (docs/SPEC.md 4.12, "Payee rules"), and no payee is
    /// made; otherwise a payee it found is used; any other name becomes a new payee through
    /// <see cref="PayeeDirectory.CreateNew"/> (one added earlier in the unit of work is reused). The same contract as
    /// <see cref="AddImportedAsync"/>: it changes the unit of work only and never saves; rows added earlier in the unit of
    /// work count as existing; a refusal throws <see cref="ApiProblem"/> before anything is added for the row, and the caller
    /// then abandons the unit of work.
    /// </summary>
    internal async Task<IngestStatus> AddFedAsync(Account account, FeedRow row, DateTimeOffset createdAt, FedLookups known)
    {
        if (known.AccountId != account.Id) throw new ArgumentException("The import ids were read for another account.", nameof(known));
        DateBounds.Check(row.Date, "date");
        if (string.IsNullOrWhiteSpace(row.ImportId)) throw ApiProblem.BadInput("A fed transaction needs an importId.");
        FieldLimits.Check(row.ImportId, FieldLimits.ImportId, "importId");
        FieldLimits.Check(row.PayeeName.Trim(), FieldLimits.Name, "payeeName");
        FieldLimits.Check(row.Memo?.Trim(), FieldLimits.Memo, "memo");
        RequireIngestible(account, isTransfer: false);

        if (known.Deleted.Contains(row.ImportId)) return IngestStatus.PreviouslyDeleted;
        if (known.Stored.Contains(row.ImportId)) return IngestStatus.Duplicate;
        if (known.FromFile is { } files && files.Remove(row.ImportId, out var fileRow))
        {
            BankMatching.TakeOver(fileRow, row.ImportId);
            known.Stored.Add(row.ImportId);
            return IngestStatus.FromFile;
        }
        if (known.Typed is { } typed && Match(row, typed))
        {
            known.Stored.Add(row.ImportId);
            return IngestStatus.Matched;
        }
        if (known.Payments is null || !await AddPaymentAsync(account, row, createdAt, known, known.Payments))
            await CreateAsync(account, new IngestRow(row.ImportId, row.Date, row.AmountCents, row.PayeeName, row.Memo), createdAt, known);
        known.Stored.Add(row.ImportId);
        return IngestStatus.Created;
    }

    /// <summary>
    /// Adds the bank row as a payment to the card or loan its payee is set to pay (docs/SPEC.md 4.24): both legs of one transfer, as
    /// "Payment: {account}" typed by hand would store it. False, adding nothing, when it is an ordinary row: not money out of a cash
    /// account, its payee not set (a payee made here never is), a bank row that may be the same payment already there, or a
    /// shape the rules refuse. Changes the unit of work only; reads nothing from the database.
    /// </summary>
    private async Task<bool> AddPaymentAsync(Account account, FeedRow row, DateTimeOffset createdAt, FedLookups known, FedPayments payments)
    {
        if (account.Group != AccountGroup.Cash || row.AmountCents >= 0) return false;
        var key = Payee.Normalise(row.PayeeName);
        var payee = known.RuledPayees.GetValueOrDefault(key) ?? known.PayeesFound.GetValueOrDefault(key);
        if (payee?.PaymentAccountId is not Guid targetId || !payments.Targets.TryGetValue(targetId, out var target)) return false;
        if (payments.OtherSide.Any(w => w.AccountId == targetId && w.AmountCents == -row.AmountCents
            && Math.Abs(w.Date.DayNumber - row.Date.DayNumber) <= BankMatching.PaymentDays)) return false;

        var categoryId = TransactionShape.LoanPaymentCategory(ShapeAccount.From(account), ShapeAccount.From(target));
        var shape = new ShapeDraft(account.Id, targetId, row.AmountCents, categoryId, false, TransactionState.Uncleared, null) { OtherLeg = OtherLeg.StartsUncleared };
        // The linked account is not held (a pull's rows never are); the payment's other account is held below, closed or not.
        var facts = await ShapeFacts.LoadAsync(db, shape, known.CategoriesWithItems, holdLeaves: true, holdKinds: false);
        if (TransactionShape.Check(shape, ShapeMode.HandNew, facts.Accounts, facts.Categories) is not null) return false;

        var pairId = Guid.NewGuid();
        db.Add(new Transaction
        {
            AccountId = account.Id, Date = row.Date, AmountCents = row.AmountCents, CategoryId = categoryId, Memo = FieldLimits.Clean(row.Memo?.Trim()) ?? "",
            State = TransactionState.Uncleared, NeedsApproval = true, ImportId = row.ImportId, TransferAccountId = targetId, TransferPairId = pairId,
            CreatedAt = createdAt,
        });
        db.Add(new Transaction
        {
            AccountId = targetId, Date = row.Date, AmountCents = -row.AmountCents, State = TransactionState.Uncleared, TransferAccountId = account.Id,
            TransferPairId = pairId, CreatedAt = createdAt,
        });
        // Closed meanwhile, the save fails and the next pull brings the row in as an ordinary one.
        db.Entry(target).Property(a => a.IsClosed).IsModified = true;
        return true;
    }

    /// <summary>
    /// Matches the bank row with the typed row it was paired with (docs/SPEC.md 4.19, "On arrival, automatically";
    /// <see cref="BankMatching.Pair"/>), if any. Changes the unit of work only; reads nothing from the database.
    /// </summary>
    private bool Match(FeedRow row, FedCandidates typed)
    {
        if (!typed.Pairs.Remove(row.ImportId, out var chosen) || chosen.ImportId is not null) return false;
        BankMatching.Apply(db, chosen, LegOf(chosen, typed.Sharing).Leg, typed.Lines[chosen.Id], row.ImportId, row.Date, row.AmountCents, row.PayeeName, row.Memo);
        return true;
    }

    /// <summary>Whether the match allows the candidate's shape (<see cref="BankMatching.Check"/>), judged in memory.</summary>
    private static bool Fits(Transaction t, ILookup<Guid, Transaction> lines, ILookup<Guid, Transaction> sharing,
        IReadOnlyDictionary<Guid, ShapeAccount> accounts, IReadOnlyDictionary<Guid, ShapeCategory> categories)
    {
        var (leg, lone) = LegOf(t, sharing);
        return BankMatching.Check(t, leg, lone, lines[t.Id].ToList(), accounts, categories) is null;
    }

    /// <summary>A candidate's other leg and whether it is lone, by the one rule (<see cref="TransferLegs"/>).</summary>
    private static (Transaction? Leg, bool Lone) LegOf(Transaction t, ILookup<Guid, Transaction> sharingByPair)
    {
        if (t.TransferPairId is not Guid pair) return (null, t.TransferAccountId is not null);
        var sharing = sharingByPair[pair].ToList();
        return (TransferLegs.PartnerOf(t, sharing), TransferLegs.IsLone(t, sharing));
    }

    /// <summary>
    /// Unmatch's bank row (docs/SPEC.md 4.19, "Unmatch"): added through the fed path, waiting for approval, a payee rule deciding
    /// its payee or else a provisional payee, matching nothing. The import id was freed earlier in the unit of work by the row
    /// that held it. Never saves.
    /// </summary>
    internal async Task AddUnmatchedAsync(Account account, FeedRow row, DateTimeOffset createdAt, CancellationToken ct)
    {
        var known = await LoadFedLookupsAsync(account.Id, [row], ct, matchTyped: false);
        // Read as stored under the row that held it; the save frees it in the same unit of work.
        known.Stored.Remove(row.ImportId);
        if (await AddFedAsync(account, row, createdAt, known) != IngestStatus.Created)
            throw new InvalidOperationException("Unmatch adds its bank row back.");
    }

    /// <summary>A closed account takes nothing; a tracking account takes only the legs of transfers.</summary>
    private static void RequireIngestible(Account account, bool isTransfer)
    {
        if (account.IsClosed) throw ApiProblem.Conflict($"{account.Name} is closed. Reopen it before importing.");
        if (account.Group == AccountGroup.Tracking && !isTransfer)
            throw ApiProblem.Conflict($"{account.Name} is a tracking account; it holds valuations, not transactions.");
    }

    /// <summary>Why the ingest endpoint refuses a <c>bank-feed:</c> import id (docs/SPEC.md 4.5).</summary>
    public const string BankFeedPrefixRefusal = "import IDs starting bank-feed: are kept for the bank feed.";

    /// <summary>Why the ingest endpoint refuses a <c>file:</c> import id (docs/SPEC.md 4.5, 4.31).</summary>
    public const string FilePrefixRefusal = "import IDs starting file: are kept for bank file imports.";

    /// <summary>Why the ingest endpoint refuses an import id holding a control character (docs/SPEC.md 4.5).</summary>
    public const string ImportIdControlRefusal = "holds a control character, which import IDs may not.";

    /// <summary>The most rows one ingest batch may hold (docs/SPEC.md 4.5), as many as a bank file.</summary>
    public const int MaxBatchRows = FileImport.BankFileReader.MaxRows;

    /// <summary>Checks every row before anything is added, so a bad row refuses the whole batch.</summary>
    private static void RequireComplete(List<IngestRow> rows)
    {
        for (var i = 0; i < rows.Count; i++)
        {
            // A JSON null in the list binds as null whatever the type says.
            var row = (IngestRow?)rows[i] ?? throw ApiProblem.BadInput($"Transaction {i + 1} is empty. Nothing was imported.");
            if (string.IsNullOrWhiteSpace(row.ImportId)) throw ApiProblem.BadInput($"Transaction {i + 1} has no importId. Nothing was imported.");
            // Before any message names the id: Postgres refuses NUL in text, so one would fail the whole batch as a 500 (security
            // review, 21 December 2026). Refused whole, never cleaned, since the id is what makes a re-run idempotent.
            if (row.ImportId.Any(char.IsControl)) throw ApiProblem.BadInput($"Transaction {i + 1}'s importId {ImportIdControlRefusal} Nothing was imported.");
            // The prefix is what makes a row a bank row (docs/SPEC.md 4.5, 4.19): only the bank feed writes one.
            if (row.ImportId.StartsWith(FeedRows.ImportIdPrefix, StringComparison.Ordinal))
                throw ApiProblem.BadInput($"Transaction {i + 1}: {BankFeedPrefixRefusal} Nothing was imported.");
            if (row.ImportId.StartsWith(FileImport.FileRows.ImportIdPrefix, StringComparison.Ordinal))
                throw ApiProblem.BadInput($"Transaction {i + 1}: {FilePrefixRefusal} Nothing was imported.");
            if (row.Date is null) throw ApiProblem.BadInput($"Transaction {i + 1} ({row.ImportId}) has no date. Nothing was imported.");
            if (row.AmountCents is null) throw ApiProblem.BadInput($"Transaction {i + 1} ({row.ImportId}) has no amountCents. Nothing was imported.");
            // Bounded before anything is added (AmountBounds); TransactionShape.Check asks the same of every row it judges.
            if (!AmountBounds.Holds(row.AmountCents.Value))
                throw ApiProblem.BadInput($"Transaction {i + 1} ({row.ImportId}): {AmountBounds.Beyond("its amount")} Nothing was imported.");
            DateBounds.Check(row.Date.Value, $"Transaction {i + 1}'s date");
            FieldLimits.Check(row.ImportId, FieldLimits.ImportId, $"Transaction {i + 1}'s importId");
            FieldLimits.Check(row.PayeeName?.Trim(), FieldLimits.Name, $"Transaction {i + 1}'s payeeName");
            FieldLimits.Check(row.Memo?.Trim(), FieldLimits.Memo, $"Transaction {i + 1}'s memo");
        }
    }

    /// <summary>
    /// The payee's category (<see cref="PayeeCategory"/>; docs/SPEC.md 4.12) for an imported row. Finds the payee (by the id
    /// given, or by name through <see cref="PayeeDirectory"/>) without creating it; a payee the row creates has none.
    /// </summary>
    private async Task<PayeeCategoryPick?> PayeeCategoryAsync(ImportedRow row, Account account)
    {
        var payee = row.PayeeId is Guid id ? await db.Set<Payee>().FindAsync(id)
            : row.CreatesPayee || string.IsNullOrWhiteSpace(row.PayeeName) ? null
            : await payees.FindAsync(row.PayeeName);
        return payee is null ? null : (await PayeeCategoryOfAsync(payee)).For(payee, account.Group);
    }

    /// <summary>The payee's category facts for one payee, read once per payee in this unit of work (an ingest batch names a payee many times).</summary>
    private async Task<PayeeCategory> PayeeCategoryOfAsync(Payee payee)
    {
        if (!_payeeCategories.TryGetValue(payee.Id, out var facts))
            _payeeCategories[payee.Id] = facts = await PayeeCategory.LoadAsync(db, [payee]);
        return facts;
    }

    private readonly Dictionary<Guid, PayeeCategory> _payeeCategories = [];

    /// <summary>
    /// An endpoint row waits for approval, uncleared, with the payee's category (<see cref="PayeeCategory"/>) if it has one.
    /// <paramref name="createdAt"/> steps by a microsecond per row so rows on one day keep the batch order.
    /// </summary>
    private async Task<Transaction> CreateAsync(Account account, IngestRow row, DateTimeOffset createdAt, FedLookups? fed = null, IngestBatchLookups? batch = null)
    {
        if ((fed is null) == (batch is null)) throw new ArgumentException("A row is created from a pull's lookups or a batch's, never both or neither.");
        // A payee the bank feed creates is provisional; one it finds is left as it is. HTTP ingest naming a provisional payee
        // confirms it (docs/SPEC.md 4.12, "Provisional payees").
        // A name of only control characters names no payee, as by hand.
        Payee? payee = string.IsNullOrWhiteSpace(row.PayeeName) || string.IsNullOrWhiteSpace(Accounts.FieldLimits.Clean(row.PayeeName)) ? null
            // A name the batch read finds its tracked payee with no query; any other is new (one added earlier in the batch is reused).
            : batch is not null ? (batch.PayeesFound.ContainsKey(Payee.Normalise(row.PayeeName)) ? await payees.FindAsync(row.PayeeName) : null)
                ?? payees.CreateNew(row.PayeeName)
            : fed!.RuledPayees.TryGetValue(Payee.Normalise(row.PayeeName), out var ruledPayee) ? ruledPayee
            // A payee rule decides a bank feed row's payee (SPEC 4.12, "Payee rules"); HTTP ingest never reads one.
            : fed.PayeesFound.ContainsKey(Payee.Normalise(row.PayeeName)) ? await payees.FindAsync(row.PayeeName) ?? payees.CreateNew(row.PayeeName, provisional: true)
            : payees.CreateNew(row.PayeeName, provisional: true);
        if (fed is null) ProvisionalPayees.Confirm(payee);
        // The payee's category (docs/SPEC.md 4.12), from the facts read once: a payee made here has none.
        var facts = fed?.PayeeCategory ?? batch!.PayeeCategory;
        var pick = payee is null || db.Entry(payee).State == EntityState.Added ? null : facts.For(payee, account.Group);
        var categoryId = pick?.CategoryId;
        var isIncome = pick?.IsIncome ?? false;

        var shape = new ShapeDraft(account.Id, null, row.AmountCents!.Value, categoryId, isIncome, TransactionState.Uncleared, null) { OtherLeg = OtherLeg.None };
        // A pull's row (fed) does not hold its account: a linked account's kind cannot change and an unlink waits on the
        // connection's lock, so a reconcile or close meanwhile never fails the pull's save (docs/SPEC.md 4.18, "Pulling").
        (await ShapeFacts.LoadAsync(db, shape, fed?.CategoriesWithItems ?? batch!.PayeeCategory.CategoriesWithItems, holdLeaves: true, holdKinds: fed is null))
            .Require(shape, ShapeMode.Ingest, existing: null);

        var transaction = new Transaction
        {
            AccountId = account.Id,
            Date = row.Date!.Value,
            AmountCents = row.AmountCents!.Value,
            PayeeId = payee?.Id,
            CategoryId = categoryId,
            IsIncome = isIncome,
            Memo = FieldLimits.Clean(row.Memo?.Trim()) ?? "",
            State = TransactionState.Uncleared,
            NeedsApproval = true,
            ImportId = row.ImportId,
            CreatedAt = createdAt,
        };
        db.Add(transaction);
        return transaction;
    }
}
