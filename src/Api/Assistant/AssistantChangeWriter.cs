using System.Text.Json;
using Budgeting.Api.Accounts;
using Budgeting.Api.BankFeed;
using Budgeting.Api.Categories;
using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
using Budgeting.Api.Logging;
using Budgeting.Api.Payees;
using Budgeting.Api.Scheduled;
using Budgeting.Api.Transactions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Assistant;

/// <summary>One line of an answer: done with the row's version after the save, or refused in words. A null field is left out.</summary>
public sealed record AssistantChangeLine(string Id, bool? Done, int? Version, string? Refused);

public sealed record AssistantChangeAnswer(IReadOnlyList<AssistantChangeLine> Transactions);

/// <summary>
/// The write of the assistant's two changing tools (docs/SPEC.md 4.42): its own, not the bulk change's. It reads the rows and every fact
/// <see cref="AssistantChanges.Refusal"/> needs once, holds each row it changes at the version the assistant read, the category as a leaf
/// and the account at its kind, as a person's edit does, writes or rewrites each changed row's mark, and saves everything that may change
/// in one save, which the key's hold makes fail if the key was turned off, replaced or narrowed meanwhile. No undo step, no allocation
/// moves, no payee rule: nobody is signed in to undo it, and what it changes teaches nothing until a person has checked it.
/// </summary>
internal sealed class AssistantChangeWriter(AppDbContext db, CurrentBudget current, TimeProvider clock, ILoggerFactory loggers)
{
    public const int MaxLines = 50;

    /// <summary>One transaction sent: its id (null when it is not one), the text sent for it, the version read and, to categorise, the category.</summary>
    public sealed record Sent(Guid? Id, string Text, int Version, WantedCategory? Category);

    public async Task<AssistantChangeAnswer> RunAsync(AssistantKey key, AssistantChange change, JsonElement? arguments, CancellationToken ct)
    {
        var sent = Read(change, arguments);

        var ids = sent.Where(s => s.Id is not null).Select(s => s.Id!.Value).ToList();
        var rows = (await db.Set<Transaction>().Where(t => t.SplitParentId == null && ids.Contains(t.Id)).ToListAsync(ct)).ToDictionary(t => t.Id);
        var facts = await FactsAsync(rows.Values.ToList(), ct);
        var today = clock.Today();

        var lines = new List<(Sent Sent, Transaction? Row, string? Refused)>();
        var changing = 0;
        foreach (var s in sent)
        {
            if (s.Id is not Guid id || !rows.TryGetValue(id, out var row))
            {
                lines.Add((s, null, AssistantChanges.NoSuchTransaction));
                continue;
            }
            // A category it already gave, sent again (an answer lost after the commit), is done with nothing saved.
            if (s.Category is { } again && AssistantChanges.GaveIt(row, facts) && row.CategoryId == again.Id && row.IsIncome == again.Income
                && AssistantChanges.Refusal(row, change, facts) is null)
            {
                lines.Add((s, row, null));
                continue;
            }
            var refused = row.Revision != s.Version ? AssistantChanges.Changed
                : AssistantChanges.Refusal(row, change, facts) ?? (s.Category is { } wanted ? AssistantChanges.CategoryRefusal(row, wanted, facts) : null);
            if (refused is not null)
            {
                lines.Add((s, row, refused));
                continue;
            }

            Revisions.Hold(db, row, s.Version);
            Account.HoldKind(db, facts.Accounts[row.AccountId]);
            var mark = facts.Marks.GetValueOrDefault(row.Id);
            bool gave;
            if (s.Category is { } category)
            {
                row.CategoryId = category.Id;
                row.IsIncome = category.Income;
                gave = true;
            }
            else
            {
                // What a person's tick does: cleared, approved, and its provisional payee confirmed (docs/SPEC.md 4.12, 4.20).
                gave = AssistantChanges.GaveIt(row, facts);
                row.State = TransactionState.Cleared;
                row.NeedsApproval = false;
                ProvisionalPayees.Confirm(row.PayeeId is Guid payeeId ? facts.Payees.GetValueOrDefault(payeeId) : null);
            }
            if (row.CategoryId is Guid leaf) CategoryRules.HoldAsLeaf(db, facts.Categories[leaf]);
            if (mark is null) db.Add(AssistantMark.For(row, gave, approved: change == AssistantChange.Approve, today));
            else mark.Record(row, gave, approved: change == AssistantChange.Approve, today);
            lines.Add((s, row, null));
            changing++;
        }

        var refusedCount = lines.Count(l => l.Refused is not null);
        if (changing > 0)
        {
            AssistantChangeGuard.HoldKey(db, key);
            // Asked only now, just before the one save it allows, so a call that saves nothing leaves the request read only; that save
            // may write only the list in AssistantChangeGuard.
            current.AllowAssistantChanges(key.KeyId);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (Exception e) when (IsSaveClash(e))
            {
                Log(key, change, 0, refusedCount);
                throw ApiProblem.Conflict(AssistantChanges.Clash);
            }
        }
        Log(key, change, changing, refusedCount);
        return new AssistantChangeAnswer(lines.Select(l => l.Refused is { } words
            ? new AssistantChangeLine(l.Sent.Text, null, null, words)
            : new AssistantChangeLine(l.Sent.Text, true, l.Row!.Revision, null)).ToList());
    }

    private void Log(AssistantKey key, AssistantChange change, int changed, int refused) =>
        AppEvents.AssistantChanged(loggers.CreateLogger(AppEvents.AssistantCategory), key.BudgetId, key.KeyId, AssistantTools.ChangeToolName(change), changed, refused);

    /// <summary>
    /// The facts for every row sent, read once: every account and category of the budget (tracked, for the holds), and for the rows their
    /// split lines, bank matches, payees and marks (tracked, to confirm and rewrite), and every top-level row near them in amount (either
    /// sign) and date, with the rows sharing a pair id with any of those.
    /// </summary>
    private async Task<AssistantChangeFacts> FactsAsync(List<Transaction> rows, CancellationToken ct)
    {
        var ids = rows.Select(r => r.Id).ToList();
        var accounts = await db.Set<Account>().ToDictionaryAsync(a => a.Id, ct);
        var categories = await db.Set<Category>().ToDictionaryAsync(c => c.Id, ct);
        var withItems = categories.Values.Where(c => c.ParentId is not null).Select(c => c.ParentId!.Value).ToHashSet();
        var split = (await db.Set<Transaction>().Where(t => t.SplitParentId != null && ids.Contains(t.SplitParentId.Value)).Select(t => t.SplitParentId!.Value)
            .Distinct().ToListAsync(ct)).ToHashSet();
        var matched = (await db.Set<BankMatch>().Where(m => ids.Contains(m.TransactionId)).Select(m => m.TransactionId).ToListAsync(ct)).ToHashSet();
        var payeeIds = rows.Where(r => r.PayeeId is not null).Select(r => r.PayeeId!.Value).Distinct().ToList();
        var payees = await db.Set<Payee>().Where(p => payeeIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        var marks = await db.Set<AssistantMark>().Where(m => ids.Contains(m.TransactionId)).ToDictionaryAsync(m => m.TransactionId, ct);

        List<Transaction> nearby = [];
        ILookup<Guid, Transaction> legs = Enumerable.Empty<Transaction>().ToLookup(t => Guid.Empty);
        if (rows.Count > 0)
        {
            var amounts = rows.SelectMany(r => new[] { r.AmountCents, -r.AmountCents }).Distinct().ToList();
            var from = rows.Min(r => r.Date).AddDays(-BankMatching.PaymentDays);
            var to = rows.Max(r => r.Date).AddDays(BankMatching.PaymentDays);
            nearby = await db.Set<Transaction>().AsNoTracking()
                .Where(t => t.SplitParentId == null && amounts.Contains(t.AmountCents) && t.Date >= from && t.Date <= to).ToListAsync(ct);
            var pairIds = nearby.Where(t => t.TransferPairId is not null).Select(t => t.TransferPairId!.Value).Distinct().ToList();
            if (pairIds.Count > 0)
                legs = (await db.Set<Transaction>().AsNoTracking()
                    .Where(t => t.SplitParentId == null && t.TransferPairId != null && pairIds.Contains(t.TransferPairId.Value)).ToListAsync(ct))
                    .ToLookup(t => t.TransferPairId!.Value);
        }
        return new AssistantChangeFacts(accounts, categories, withItems, split, matched, payees, marks, nearby, legs);
    }

    /// <summary>
    /// Whether the save lost to a change made meanwhile, so nothing was changed: a row or a hold at another version, a unique index on the
    /// marks (another write gave one of these rows a mark), or the mark's row gone (deleted meanwhile; Postgres names the foreign key,
    /// sqlite names none, and in this save only a mark's row can be gone from under an insert, so any foreign key failure there is it).
    /// </summary>
    internal static bool IsSaveClash(Exception? e)
    {
        if (e is DbUpdateConcurrencyException) return true;
        if (e is not DbUpdateException) return false;
        if (UniqueClash.On(e, MarkIndexes)) return true;
        for (e = e.InnerException; e is not null; e = e.InnerException)
        {
            if (e is Npgsql.PostgresException { SqlState: "23503" } foreign && foreign.ConstraintName == "FK_AssistantMarks_Transactions_TransactionId") return true;
            if (e is SqliteException { SqliteExtendedErrorCode: 787 }) return true;
        }
        return false;
    }

    /// <summary>The marks' primary key and unique index on <c>Id</c>; sqlite names the table's columns either way.</summary>
    private static readonly UniqueIndex[] MarkIndexes =
        [UniqueIndex.PrimaryKey("PK_AssistantMarks", "AssistantMarks."), UniqueIndex.Named("IX_AssistantMarks_Id", "AssistantMarks.")];

    /// <summary>
    /// The arguments: exactly <c>transactions</c>, 1 to 50 objects of <c>{ id, version }</c> (and <c>category</c> to categorise), each id
    /// sent once. Anything else refuses the whole call before anything is read.
    /// </summary>
    private static List<Sent> Read(AssistantChange change, JsonElement? arguments)
    {
        var each = change == AssistantChange.Categorise ? "{ id, version, category }" : "{ id, version }";
        var shape = ApiProblem.BadInput($"Send transactions: a list of 1 to {MaxLines}, each {each}.");
        if (arguments is not { } given || given.ValueKind != JsonValueKind.Object) throw shape;
        JsonElement? list = null;
        foreach (var property in given.EnumerateObject())
        {
            if (!property.NameEquals("transactions")) throw ApiProblem.BadInput("This takes only transactions.");
            list = property.Value;
        }
        if (list is not { ValueKind: JsonValueKind.Array } items || items.GetArrayLength() is < 1 or > MaxLines) throw shape;

        var sent = new List<Sent>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) throw shape;
            string? id = null, category = null;
            int? version = null;
            var fields = 0;
            foreach (var field in item.EnumerateObject())
            {
                fields++;
                if (field.NameEquals("id")) id = AssistantJson.Text(field.Value);
                else if (field.NameEquals("version") && field.Value.ValueKind == JsonValueKind.Number && field.Value.TryGetInt32(out var v) && v >= 0) version = v;
                else if (field.NameEquals("category") && change == AssistantChange.Categorise) category = AssistantJson.Text(field.Value);
                else throw shape;
            }
            if (id is null || version is null || (change == AssistantChange.Categorise && category is null) || fields != (change == AssistantChange.Categorise ? 3 : 2))
                throw shape;
            var parsed = Guid.TryParseExact(id, "D", out var g) ? g : (Guid?)null;
            var text = parsed?.ToString() ?? id;
            if (!seen.Add(text)) throw ApiProblem.BadInput(AssistantChanges.SentTwice);
            sent.Add(new Sent(parsed, text, version.Value, category is null ? null : Wanted(category)));
        }
        return sent;
    }

    /// <summary><c>income</c> is Unallocated; anything that is not a category's id is a category that is not there.</summary>
    private static WantedCategory Wanted(string category) =>
        category == "income" ? new WantedCategory(null, true)
        : new WantedCategory(Guid.TryParseExact(category, "D", out var id) ? id : Guid.Empty, false);
}
