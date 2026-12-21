using System.Globalization;
using Budgeting.Api.Accounts;
using Budgeting.Api.Assistant;
using Budgeting.Api.Categories;
using Budgeting.Api.Data;
using Budgeting.Api.Infrastructure;
using Budgeting.Api.Payees;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Transactions;

/// <summary>Reads an account's register, and the All accounts list across every open account.</summary>
public sealed class TransactionQueries(AppDbContext db)
{
    public async Task<TransactionList> ListAsync(Guid accountId, string? from, string? to, bool? includeReconciled)
    {
        if (!await db.Set<Account>().AnyAsync(a => a.Id == accountId))
            throw ApiProblem.NotFound($"There is no account with id {accountId}.");
        var fromDate = ParseDate(from, "from");
        var toDate = ParseDate(to, "to");

        var shown = (await RegisterAsync(accountId))
            .Where(v => fromDate is null || v.Date >= fromDate)
            .Where(v => toDate is null || v.Date <= toDate)
            .Where(v => includeReconciled != false || v.State != TransactionState.Reconciled)
            .ToList();
        return new TransactionList(shown);
    }

    /// <summary>
    /// One top-level row, as the register shows it: what a write answers with. It reads that row, its lines, the rows sharing its
    /// pair id and the names they need, never the rest of the account (docs/SPEC.md 4.26).
    /// </summary>
    public async Task<TransactionView> GetAsync(Guid id)
    {
        var rows = await db.Set<Transaction>().AsNoTracking().Where(t => t.Id == id || t.SplitParentId == id).ToListAsync();
        var row = rows.SingleOrDefault(t => t.Id == id && t.SplitParentId is null) ?? throw ApiProblem.NotFound($"There is no transaction with id {id}.");
        var sharing = row.TransferPairId is not Guid pairId ? []
            : await db.Set<Transaction>().AsNoTracking().Where(t => t.SplitParentId == null && t.TransferPairId == pairId).ToListAsync();
        return (await RegisterRows.LoadAsync(db, rows, _ => sharing)).View(row, await RunningBalanceAsync(row));
    }

    /// <summary>
    /// The running balance after one top-level row, as <see cref="RegisterOrder"/> gives it over the whole account: the database
    /// adds up every row that sorts below the row's own state and day, and the rows sharing both are put in order here.
    /// </summary>
    private async Task<long> RunningBalanceAsync(Transaction row)
    {
        var uncleared = row.State == TransactionState.Uncleared;
        var account = db.Set<Transaction>().AsNoTracking().Where(t => t.AccountId == row.AccountId && t.SplitParentId == null);
        // Uncleared rows sort above the rest, so under an uncleared row lie every settled row and the uncleared ones of earlier days.
        var (below, level) = uncleared
            ? (account.Where(t => t.State != TransactionState.Uncleared || t.Date < row.Date), account.Where(t => t.State == TransactionState.Uncleared))
            : (account.Where(t => t.State != TransactionState.Uncleared && t.Date < row.Date), account.Where(t => t.State != TransactionState.Uncleared));
        var belowCents = await below.SumAsync(t => t.AmountCents);
        var sameDay = await level.Where(t => t.Date == row.Date)
            .Select(t => new Transaction { Id = t.Id, AmountCents = t.AmountCents, State = t.State, Date = t.Date, CreatedAt = t.CreatedAt })
            .ToListAsync();
        // Changed by someone else since it was read: the row as read still has its place.
        if (!sameDay.Exists(t => t.Id == row.Id)) sameDay.Add(row);
        sameDay = RegisterOrder.Sort(sameDay);
        return belowCents + RegisterOrder.RunningBalances(sameDay)[sameDay.FindIndex(t => t.Id == row.Id)];
    }

    /// <summary>
    /// Every row on the account, split lines folded into their parent, in register order with its running
    /// balance. The running balance is worked out over every row before any filter, so it is always the true
    /// account balance whatever the filter hides.
    /// </summary>
    private async Task<List<TransactionView>> RegisterAsync(Guid accountId)
    {
        var rows = await db.Set<Transaction>().AsNoTracking().Where(t => t.AccountId == accountId).ToListAsync();
        var ordered = RegisterOrder.Sort(rows.Where(t => t.SplitParentId is null));
        var running = RegisterOrder.RunningBalances(ordered);

        // Every top-level row sharing a pair id with a transfer leg on this account, whichever account it is on: the other leg
        // (its category or income counts for a leg with a budget effect) and what decides whether a leg is lone.
        var pairIds = ordered.Where(t => t.TransferPairId is not null).Select(t => t.TransferPairId!.Value).Distinct().ToList();
        var sharing = pairIds.Count == 0
            ? Enumerable.Empty<Transaction>().ToLookup(t => Guid.Empty)
            : (await db.Set<Transaction>().AsNoTracking().Where(t => t.SplitParentId == null && t.TransferPairId != null && pairIds.Contains(t.TransferPairId.Value)).ToListAsync())
                .ToLookup(t => t.TransferPairId!.Value);
        var rowsOf = await RegisterRows.LoadAsync(db, rows, t => t.TransferPairId is Guid pairId ? sharing[pairId] : []);

        return ordered.Select((t, i) => rowsOf.View(t, running[i])).ToList();
    }

    /// <summary>
    /// The All accounts list (docs/SPEC.md 4.4): the top-level rows of every open account, newest first, narrowed by the
    /// filters, one page of them, with totals over everything the filters match and the counts of what waits for the
    /// person across every open account. Every row of the budget is read once: the attention and category filters and the
    /// banner's counts apply the counting rule (<see cref="TransactionRules.CountsForAttention"/>) to every row, with no
    /// narrowing in SQL in front of it.
    /// </summary>
    public async Task<AllAccountsList> AllAccountsAsync(AllAccountsQuery raw) => (await AllAccountsWithVersionsAsync(raw, waitingOnly: false)).List;

    /// <summary>
    /// The All accounts list as the AI assistant reads it (docs/SPEC.md 4.42): <paramref name="waitingOnly"/> keeps only the rows waiting
    /// for approval, and the answer also gives the revision, as read, of each row on the page that waits, from the same read. Not an
    /// HTTP filter: the page has none.
    /// </summary>
    internal async Task<(AllAccountsList List, IReadOnlyDictionary<Guid, int> Versions)> AllAccountsWithVersionsAsync(AllAccountsQuery raw, bool waitingOnly)
    {
        var (query, open, matched, rowsOf) = await MatchAsync(raw, waitingOnly);
        long outCents = 0, inCents = 0;
        foreach (var t in matched)
            foreach (var amount in CountedAmounts(t, query, rowsOf))
                if (amount < 0) outCents -= amount;
                else inCents += amount;

        var shown = matched.Skip(query.Offset).Take(query.Limit).ToList();
        var page = shown.Select(t => rowsOf.LedgerRow(t)).ToList();
        var next = query.Offset + query.Limit < matched.Count ? query.Offset + query.Limit : (int?)null;
        var versions = shown.Where(t => t.NeedsApproval).ToDictionary(t => t.Id, t => t.Revision);
        return (new AllAccountsList(
            page, matched.Count, outCents, inCents,
            open.Count(t => t.NeedsApproval && rowsOf.NeedsAttention(t)),
            open.Count(rowsOf.CountsToCategorise),
            next)
        {
            Fingerprint = Fingerprint(matched.Select(t => (t.Id, t.Revision))),
            AssistantCount = open.Count(rowsOf.AssistantMarkShows),
        }, versions);
    }

    /// <summary>
    /// The ids, with the revision read, of every row the All accounts read matches with these filters, now, in its order: the bulk endpoint's filter form
    /// (docs/SPEC.md 4.4). The filters are read and refused by the same code as the read; paging is ignored.
    /// </summary>
    public async Task<IReadOnlyList<(Guid Id, int Revision)>> MatchingIdsAsync(AllAccountsQuery raw) =>
        (await MatchAsync(raw with { Offset = null, Limit = null })).Matched.Select(t => (t.Id, t.Revision)).ToList();

    /// <summary>
    /// The fingerprint of a matched list (docs/SPEC.md 4.4): SHA-256 over every matched row's stored id and revision, sorted by
    /// id, so it names the set of rows and the state each was in, never their order or the page. The read gives it and the
    /// filter form of the bulk change compares it with the one worked out from its own match. Only stored ids enter it, read
    /// back from the database by both requests, never an id made while handling a request, so two reads of an unchanged list
    /// give the same fingerprint (the reading of AGENTS.md's "ids the app generates never enter a hash compared across
    /// requests" that <c>planHash</c> already follows: an existing row is hashed by its app id, docs/SPEC.md 4.11).
    /// </summary>
    public static string Fingerprint(IEnumerable<(Guid Id, int Revision)> matched)
    {
        var text = new System.Text.StringBuilder();
        foreach (var (id, revision) in matched.OrderBy(m => m.Id))
            text.Append(id.ToString("N")).Append(':').Append(revision.ToString(CultureInfo.InvariantCulture)).Append(';');
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text.ToString()));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private async Task<(ReadQuery Query, List<Transaction> Open, List<Transaction> Matched, RegisterRows RowsOf)> MatchAsync(AllAccountsQuery raw, bool waitingOnly = false)
    {
        var query = await ReadQueryAsync(raw) with { WaitingOnly = waitingOnly };

        var all = await db.Set<Transaction>().AsNoTracking().ToListAsync();
        var legsByPair = all.Where(t => t.TransferPairId is not null && t.SplitParentId is null).ToLookup(t => t.TransferPairId!.Value);
        // The rows sharing a leg's pair id: its other leg and whether it is lone come from them (TransferLegs).
        IEnumerable<Transaction> Sharing(Transaction t) => t.TransferPairId is Guid pairId ? legsByPair[pairId] : [];
        // Search text is made only by rows loaded for search (SearchRows), which a read without a search never pays for.
        RegisterRows rowsOf;
        Func<Transaction, bool> searched = _ => true;
        if (query.Search is string search)
        {
            var searchRows = await SearchRows.LoadAsync(db, all, Sharing);
            searched = t => searchRows.SearchText(t).Any(s => s.Contains(search, StringComparison.OrdinalIgnoreCase));
            rowsOf = searchRows;
        }
        else rowsOf = await RegisterRows.LoadAsync(db, all, Sharing);

        // Rows of open accounts only. Newest first; on one day the one entered later first; a final tie on id. Sorted in
        // memory: sqlite cannot sort DateTimeOffset in SQL.
        var open = all.Where(t => t.SplitParentId is null && rowsOf.IsOpen(t.AccountId))
            .OrderByDescending(t => t.Date).ThenByDescending(t => t.CreatedAt).ThenByDescending(t => t.Id)
            .ToList();

        return (query, open, open.Where(t => Matches(t, query, rowsOf) && searched(t)).ToList(), rowsOf);
    }

    /// <summary>Every filter but the search, which <see cref="MatchAsync"/> applies through <see cref="SearchRows"/>.</summary>
    private static bool Matches(Transaction t, ReadQuery q, RegisterRows rowsOf)
    {
        // A lone leg is an ordinary row in the budget, so hiding transfers never hides it.
        if (q.HideTransfers && rowsOf.IsWholeTransferLeg(t)) return false;
        if (q.AccountId is Guid accountId && t.AccountId != accountId) return false;
        if (q.PayeeId is Guid payeeId && t.PayeeId != payeeId) return false;
        if (q.From is DateOnly from && t.Date < from) return false;
        if (q.To is DateOnly to && t.Date > to) return false;
        if (q.NoCategory && !rowsOf.CountsToCategorise(t)) return false;
        if (q.IncomeOnly && !rowsOf.IsIncomeRow(t)) return false;
        if (q.CategoryId is Guid categoryId && !rowsOf.IsInCategory(t, categoryId)) return false;
        if (q.AttentionOnly && !rowsOf.CountsForAttention(t)) return false;
        if (q.AssistantOnly && !rowsOf.AssistantMarkShows(t)) return false;
        if (q.WaitingOnly && !t.NeedsApproval) return false;
        return true;
    }

    /// <summary>
    /// What a matched row adds to the totals: its amount, or with a category id or <c>income</c> filter only its split
    /// lines in that category, or income; and with either filter a transfer adds what its budget effect adds, whichever
    /// leg stands for it (<see cref="RegisterRows.TransferEffectCents"/>).
    /// </summary>
    private static IEnumerable<long> CountedAmounts(Transaction t, ReadQuery q, RegisterRows rowsOf)
    {
        if (rowsOf.IsWholeTransferLeg(t) && (q.CategoryId is not null || q.IncomeOnly)) return [rowsOf.TransferEffectCents(t)];
        var lines = rowsOf.LinesOf(t);
        if (lines.Count == 0) return [t.AmountCents];
        if (q.CategoryId is Guid categoryId) return lines.Where(l => l.CategoryId == categoryId).Select(l => l.AmountCents);
        if (q.IncomeOnly) return lines.Where(l => l.IsIncome).Select(l => l.AmountCents);
        return [t.AmountCents];
    }

    public const int DefaultPageSize = 100;
    public const int MaxPageSize = 5000;
    public const int MaxSearchLength = 200;
    public const string BadQueryCode = "bad_query";
    public const string FilterNotFoundCode = "filter_not_found";

    private sealed record ReadQuery(Guid? CategoryId, bool NoCategory, bool IncomeOnly, Guid? PayeeId, Guid? AccountId, DateOnly? From, DateOnly? To,
        string? Search, bool AttentionOnly, bool HideTransfers, int Offset, int Limit)
    {
        /// <summary><c>category=assistant</c>: the rows whose assistant's mark shows (docs/SPEC.md 4.42).</summary>
        public bool AssistantOnly { get; init; }

        /// <summary>Only the rows waiting for approval: the AI assistant's <c>waiting</c> (docs/SPEC.md 4.42), not an HTTP filter.</summary>
        public bool WaitingOnly { get; init; }
    }

    /// <summary>
    /// Reads every filter as text, so each refusal has the same shape and code. An id is loaded through the budget filter
    /// before it is used: one from another budget answers exactly as an unknown one.
    /// </summary>
    private async Task<ReadQuery> ReadQueryAsync(AllAccountsQuery raw)
    {
        static ApiProblem Bad(string detail) => ApiProblem.BadInput(detail, BadQueryCode);
        static Guid? Id(string? text, string name) =>
            string.IsNullOrWhiteSpace(text) ? null
            : Guid.TryParseExact(text, "D", out var id) ? id
            : throw Bad($"{name} must be an id.");
        static int Whole(string? text, string name, int fallback, int min, int max) =>
            string.IsNullOrWhiteSpace(text) ? fallback
            : int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n >= min && n <= max ? n
            : throw Bad($"{name} must be a whole number from {min} to {max}.");

        var noCategory = raw.Category == "none";
        var income = raw.Category == "income";
        var assistant = raw.Category == "assistant";
        var categoryId = noCategory || income || assistant ? null
            : string.IsNullOrWhiteSpace(raw.Category) ? (Guid?)null
            : Guid.TryParseExact(raw.Category, "D", out var category) ? category
            : throw Bad("category must be a category id, none, income or assistant.");
        var attention = raw.Attention switch
        {
            null or "" or "false" => false,
            "true" => true,
            _ => throw Bad("attention must be true or false."),
        };
        var hideTransfers = raw.Transfers switch
        {
            null or "" or "show" => false,
            "hide" => true,
            _ => throw Bad("transfers must be show or hide."),
        };
        var from = ParseDate(raw.From, "from");
        var to = ParseDate(raw.To, "to");
        if (from > to) throw Bad("from must be on or before to.");
        var search = string.IsNullOrWhiteSpace(raw.Search) ? null : raw.Search.Trim();
        if (search?.Length > MaxSearchLength) throw Bad($"search must be at most {MaxSearchLength} characters.");
        var query = new ReadQuery(categoryId, noCategory, income, Id(raw.PayeeId, "payeeId"), Id(raw.AccountId, "accountId"), from, to, search, attention, hideTransfers,
            Whole(raw.Offset, "offset", 0, 0, int.MaxValue - MaxPageSize), Whole(raw.Limit, "limit", DefaultPageSize, 1, MaxPageSize))
        {
            AssistantOnly = assistant,
        };

        if (query.CategoryId is Guid c && !await db.Set<Category>().AnyAsync(x => x.Id == c))
            throw ApiProblem.NotFound($"There is no category with id {c}.", FilterNotFoundCode);
        if (query.PayeeId is Guid p && !await db.Set<Payee>().AnyAsync(x => x.Id == p))
            throw ApiProblem.NotFound($"There is no payee with id {p}.", FilterNotFoundCode);
        if (query.AccountId is Guid a && !await db.Set<Account>().AnyAsync(x => x.Id == a))
            throw ApiProblem.NotFound($"There is no account with id {a}.", FilterNotFoundCode);
        return query;
    }

    /// <summary>A date filter of either transaction read and of the reports (docs/SPEC.md 4.28): <c>yyyy-MM-dd</c> within <see cref="DateBounds"/>, otherwise 400 <c>bad_query</c>.</summary>
    internal static DateOnly? ParseDate(string? text, string name)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (!DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            throw ApiProblem.BadInput($"{name} must be a date written yyyy-MM-dd.", BadQueryCode);
        return date < DateBounds.Min || date > DateBounds.Max
            ? throw ApiProblem.BadInput($"{name} must be between {DateBounds.Min:yyyy-MM-dd} and {DateBounds.Max:yyyy-MM-dd}.", BadQueryCode)
            : date;
    }

    /// <summary>
    /// Turns stored top-level rows into register rows, so a row reads the same in an account's register and in All
    /// accounts. What the category rule and the names need is read once: every account, payee and category of the budget
    /// (household-sized lists: loading every name is simpler and cheaper than one query per row). Search text is not made here:
    /// only <see cref="SearchRows"/>, loaded for the All accounts search, can make it.
    /// </summary>
    private class RegisterRows
    {
        protected sealed record AccountFacts(string Name, AccountGroup Group, Guid? PaymentCategoryId, bool IsClosed);

        /// <summary>
        /// What every register read loads besides the categories: split lines, every account, every payee name and the rows that
        /// are bank matches (docs/SPEC.md 4.19).
        /// </summary>
        protected sealed record Loaded(ILookup<Guid, Transaction> Lines, Dictionary<Guid, AccountFacts> Accounts, Dictionary<Guid, string> PayeeNames,
            HashSet<Guid> Matched, Dictionary<Guid, AssistantMark> Marks);

        protected readonly Dictionary<Guid, AccountFacts> _accounts;
        private readonly Dictionary<Guid, string> _payeeNames;
        private readonly Dictionary<Guid, string> _categoryNames;
        private readonly HashSet<Guid> _hiddenCategories;
        protected readonly ILookup<Guid, Transaction> _linesByParent;
        private readonly Func<Transaction, IEnumerable<Transaction>> _sharing;
        private readonly HashSet<Guid> _matched;
        private readonly Dictionary<Guid, AssistantMark> _marks;

        private IReadOnlyDictionary<Guid, ShapeAccount>? _shapeAccounts;

        /// <summary>Every account of the budget as <see cref="TransactionShape.Check"/> reads it.</summary>
        public IReadOnlyDictionary<Guid, ShapeAccount> ShapeAccounts => _shapeAccounts ??=
            _accounts.ToDictionary(a => a.Key, a => new ShapeAccount(a.Key, a.Value.Name, a.Value.Group, a.Value.IsClosed, a.Value.PaymentCategoryId));

        protected RegisterRows(Loaded loaded, Dictionary<Guid, string> categoryNames, HashSet<Guid> hiddenCategories, Func<Transaction, IEnumerable<Transaction>> sharing)
        {
            _accounts = loaded.Accounts;
            _payeeNames = loaded.PayeeNames;
            _categoryNames = categoryNames;
            _hiddenCategories = hiddenCategories;
            _linesByParent = loaded.Lines;
            _sharing = sharing;
            _matched = loaded.Matched;
            _marks = loaded.Marks;
        }

        /// <summary>A transfer leg's other leg (<see cref="TransferLegs.PartnerOf"/>), or null for a lone leg or a plain row.</summary>
        private Transaction? OtherLeg(Transaction t) => TransferLegs.PartnerOf(t, _sharing(t));

        /// <summary>Whether a row is a lone transfer leg (<see cref="TransferLegs.IsLone"/>): the plain row it is in the budget.</summary>
        public bool IsLone(Transaction t) => TransferLegs.IsLone(t, _sharing(t));

        /// <summary>A transfer leg that is not lone: one of a transfer's two legs.</summary>
        public bool IsWholeTransferLeg(Transaction t) => t.TransferAccountId is not null && !IsLone(t);

        /// <param name="rows">The stored rows to be shown, with their split lines among them.</param>
        /// <param name="sharing">The top-level rows that share a transfer leg's pair id (the leg itself may be among them).</param>
        public static async Task<RegisterRows> LoadAsync(AppDbContext db, IEnumerable<Transaction> rows, Func<Transaction, IEnumerable<Transaction>> sharing)
        {
            var loaded = await LoadCommonAsync(db, rows);
            var named = await db.Set<Category>().AsNoTracking().Select(c => new { c.Id, c.Name, c.IsHidden }).ToListAsync();
            return new RegisterRows(loaded, named.ToDictionary(c => c.Id, c => c.Name), named.Where(c => c.IsHidden).Select(c => c.Id).ToHashSet(), sharing);
        }

        protected static async Task<Loaded> LoadCommonAsync(AppDbContext db, IEnumerable<Transaction> rows)
        {
            var lines = rows.Where(t => t.SplitParentId is not null).OrderBy(l => l.CreatedAt).ThenBy(l => l.Id).ToLookup(t => t.SplitParentId!.Value);
            var accounts = await db.Set<Account>().AsNoTracking()
                .Select(a => new { a.Id, a.Name, a.Group, a.PaymentCategoryId, a.IsClosed })
                .ToDictionaryAsync(a => a.Id, a => new AccountFacts(a.Name, a.Group, a.PaymentCategoryId, a.IsClosed));
            // Names only, untracked; for one row, only its own.
            var payeeIds = rows.Where(t => t.PayeeId is not null).Select(t => t.PayeeId!.Value).Distinct().Take(2).ToList();
            var payees = db.Set<Payee>().AsNoTracking();
            var payeeNames = await (payeeIds.Count < 2 ? payees.Where(p => payeeIds.Contains(p.Id)) : payees)
                .Select(p => new { p.Id, p.Name }).ToDictionaryAsync(p => p.Id, p => p.Name);
            // Only a row waiting for approval reads its match (proposedMatch, matchRole): only theirs are loaded.
            var waiting = rows.Where(t => t.NeedsApproval && t.SplitParentId is null).Select(t => t.Id).ToList();
            var matched = waiting.Count == 0 ? []
                : (await db.Set<BankFeed.BankMatch>().Where(m => waiting.Contains(m.TransactionId)).Select(m => m.TransactionId).ToListAsync()).ToHashSet();
            // The assistant's marks (docs/SPEC.md 4.42), in one query: only a top-level row that is not a transfer can show one. For
            // one row, its own; for one account, that account's; otherwise every mark of the budget.
            var candidates = rows.Where(t => t.SplitParentId is null && t.TransferAccountId is null && t.TransferPairId is null).Take(2).ToList();
            var candidateAccounts = rows.Where(t => t.SplitParentId is null).Select(t => t.AccountId).Distinct().Take(2).ToList();
            var markQuery = db.Set<AssistantMark>().AsNoTracking();
            if (candidates.Count == 1 && candidateAccounts.Count == 1)
            {
                var only = candidates[0].Id;
                markQuery = markQuery.Where(m => m.TransactionId == only);
            }
            else if (candidateAccounts.Count == 1)
            {
                var account = candidateAccounts[0];
                var onAccount = db.Set<Transaction>().Where(t => t.AccountId == account);
                markQuery = markQuery.Where(m => onAccount.Any(t => t.Id == m.TransactionId));
            }
            var marks = candidates.Count == 0 ? [] : await markQuery.ToDictionaryAsync(m => m.TransactionId);
            return new Loaded(lines, accounts, payeeNames, matched, marks);
        }

        /// <summary>Whether the row carries the assistant's mark: one is stored and it shows (<see cref="AssistantMark.Shows"/>).</summary>
        public bool AssistantMarkShows(Transaction t) => MarkShown(t) is not null;

        private AssistantMark? MarkShown(Transaction t) =>
            _marks.TryGetValue(t.Id, out var mark) && mark.Shows(t, _linesByParent[t.Id].Any()) ? mark : null;

        public bool IsOpen(Guid accountId) => _accounts.TryGetValue(accountId, out var a) && !a.IsClosed;

        public IReadOnlyList<Transaction> LinesOf(Transaction t) => _linesByParent[t.Id].ToList();

        private StoredCategoryFacts Facts(Transaction t)
        {
            var other = OtherLeg(t);
            return new StoredCategoryFacts(
                t.CategoryId, t.IsIncome, _linesByParent[t.Id].Any(), TransactionRules.MayBeUncategorised(t), _accounts[t.AccountId].Group,
                t.TransferAccountId is Guid otherId && _accounts.TryGetValue(otherId, out var otherAccount) ? otherAccount.Group : null,
                other?.CategoryId, other?.IsIncome ?? false,
                t.TransferAccountId is Guid closedId && _accounts.TryGetValue(closedId, out var closedAccount) && closedAccount.IsClosed,
                IsLone(t));
        }

        public bool NeedsAttention(Transaction t) => TransactionRules.NeedsAttention(t.NeedsApproval, Facts(t));

        public bool NeedsCategory(Transaction t) => TransactionRules.NeedsCategory(Facts(t));

        /// <summary>The counting rule (<see cref="TransactionRules.CountsToCategorise"/>): a transfer between cash and a loan counts once.</summary>
        public bool CountsToCategorise(Transaction t) => TransactionRules.CountsToCategorise(Facts(t));

        public bool CountsForAttention(Transaction t) => TransactionRules.CountsForAttention(t.NeedsApproval, Facts(t));

        protected string? PayeeName(Guid? id) => id is Guid key ? _payeeNames.GetValueOrDefault(key) : null;

        private string? CategoryName(Guid? id) => id is Guid key ? _categoryNames.GetValueOrDefault(key) : null;

        /// <summary>
        /// A transfer's budget effect, the same on both legs (SPEC 4.4): the card's payment category for a card payment,
        /// otherwise the category or income on whichever leg stores it (the cash leg). None for a lone leg, whose budget effect
        /// is its own category or income as a plain row's is.
        /// </summary>
        protected TransferCategoryView? TransferCategory(Transaction t)
        {
            if (t.TransferAccountId is not Guid otherId || !_accounts.TryGetValue(otherId, out var otherAccount) || IsLone(t)) return null;
            var here = _accounts[t.AccountId];
            var card = (here.Group, otherAccount.Group) switch
            {
                (AccountGroup.Cash, AccountGroup.Credit) => otherAccount,
                (AccountGroup.Credit, AccountGroup.Cash) => here,
                _ => null,
            };
            if (card is not null) return new TransferCategoryView(card.PaymentCategoryId, CategoryName(card.PaymentCategoryId), false, true);
            if (TransactionRules.IsTransferWithoutBudgetEffect(here.Group, otherAccount.Group)) return null;
            var other = OtherLeg(t);
            var categoryId = t.CategoryId ?? other?.CategoryId;
            // A loan payment's category is fixed (owner, 4 December 2026): whatever is stored is shown, with the category a hand
            // write would store by the one rule (TransactionShape.LoanPaymentOnWrite), so the client works nothing out.
            var isIncome = t.IsIncome || (other?.IsIncome ?? false);
            var rule = TransactionShape.LoanPaymentOnWrite(
                new ShapeAccount(t.AccountId, here.Name, here.Group, here.IsClosed, here.PaymentCategoryId),
                new ShapeAccount(otherId, otherAccount.Name, otherAccount.Group, otherAccount.IsClosed, otherAccount.PaymentCategoryId),
                ShapeExisting.From(t, other));
            var onWrite = rule is { Gives: true } ? rule.Payment : (Guid?)null;
            return new TransferCategoryView(categoryId, CategoryName(categoryId), isIncome,
                TransactionRules.IsLoanPayment(here.Group, otherAccount.Group), onWrite, CategoryName(onWrite), rule?.Payment, CategoryName(rule?.Payment),
                rule is not null && _hiddenCategories.Contains(rule.Payment));
        }

        /// <summary>
        /// Whether a row is in the category: its own category, one of its split lines, or, for a transfer, the budget
        /// effect it shows (<see cref="ShowsTransferEffect"/>).
        /// </summary>
        public bool IsInCategory(Transaction t, Guid categoryId) =>
            t.CategoryId == categoryId
            || _linesByParent[t.Id].Any(l => l.CategoryId == categoryId)
            || (ShowsTransferEffect(t) && TransferCategory(t)?.CategoryId == categoryId);

        /// <summary>Whether a row is income (Unallocated): its own flag, a split line's, or a transfer's effect it shows.</summary>
        public bool IsIncomeRow(Transaction t) =>
            t.IsIncome || _linesByParent[t.Id].Any(l => l.IsIncome) || (ShowsTransferEffect(t) && TransferCategory(t)?.IsIncome == true);

        /// <summary>
        /// Which leg of a transfer answers a category filter for the transfer's budget effect (a card payment's payment
        /// category, or a loan or tracking transfer's category or income): the cash leg, so a transfer between two open
        /// accounts is found once; or the other leg when the cash leg's account is closed, since All accounts leaves
        /// that row out and the transfer would otherwise not be found at all.
        /// </summary>
        private bool ShowsTransferEffect(Transaction t) =>
            _accounts[t.AccountId].Group == AccountGroup.Cash
            || (t.TransferAccountId is Guid otherId && _accounts.TryGetValue(otherId, out var other) && other.Group == AccountGroup.Cash && other.IsClosed);

        /// <summary>
        /// What a transfer's budget effect adds to a category or income total: the cash leg's amount, whichever leg stands
        /// for it (<see cref="ShowsTransferEffect"/>). Found through its other leg (the cash account closed), that leg's
        /// amount turned round, so a 300.00 loan repayment under its category reads 300.00 out from either leg.
        /// </summary>
        public long TransferEffectCents(Transaction t) => _accounts[t.AccountId].Group == AccountGroup.Cash ? t.AmountCents : -t.AmountCents;

        /// <summary>A bank match still waiting for approval (docs/SPEC.md 4.19): approving it accepts the match.</summary>
        private bool ProposedMatch(Transaction t) => t.NeedsApproval && _matched.Contains(t.Id);

        /// <summary>
        /// The part a row may play in Merge (docs/SPEC.md 4.19): <c>bank</c> for a bank feed row still waiting that is not itself a
        /// match, <c>typed</c> for a typed row (<see cref="Budgeting.Api.BankFeed.BankMatching.IsTyped"/>), otherwise null. The
        /// client offers Merge for two ticked rows, one of each, on one account with one amount.
        /// </summary>
        private string? MatchRole(Transaction t) =>
            Budgeting.Api.BankFeed.BankMatching.IsBankRow(t) ? (t.NeedsApproval && !_matched.Contains(t.Id) ? "bank" : null)
            : Budgeting.Api.BankFeed.BankMatching.IsTyped(t) ? "typed"
            : null;

        public TransactionView View(Transaction t, long runningBalanceCents)
        {
            var facts = Facts(t);
            var transferCategory = TransferCategory(t);
            var needsCategory = TransactionRules.NeedsCategory(facts);
            return new TransactionView(
                t.Id, t.BudgetId, t.AccountId, t.Date, t.AmountCents, t.PayeeId, PayeeName(t.PayeeId), t.CategoryId, CategoryName(t.CategoryId),
                t.Memo, t.State, t.NeedsApproval, TransactionRules.NeedsAttention(t.NeedsApproval, facts), needsCategory,
                t.IsIncome, t.IsStartingBalance, t.TransferAccountId,
                transferCategory,
                _linesByParent[t.Id].Select(l => new SplitView(l.Id, l.CategoryId, CategoryName(l.CategoryId), l.AmountCents, l.Memo)).ToList(),
                runningBalanceCents)
            {
                CountsToCategorise = TransactionRules.CountsToCategorise(facts),
                CountsForAttention = TransactionRules.CountsForAttention(t.NeedsApproval, facts),
                TickGivesCategory = needsCategory && transferCategory?.OnWriteCategoryId is not null,
                LoneLeg = facts.IsLoneLeg,
                ProposedMatch = ProposedMatch(t),
                MatchRole = MatchRole(t),
                AssistantMark = MarkShown(t) is { } mark ? new AssistantMarkView(mark.Id, mark.What, mark.On) : null,
            };
        }

        public AllAccountsRow LedgerRow(Transaction t) => AllAccountsRow.From(View(t, 0), _accounts[t.AccountId].Name);
    }

    /// <summary>
    /// Register rows loaded for the All accounts search: they also hold every category's full name, with its group, which only
    /// the search reads, so an account's register and every write answer never pay for it. Search text exists only here, so it
    /// cannot be asked of rows loaded without the names.
    /// </summary>
    private sealed class SearchRows : RegisterRows
    {
        private readonly Dictionary<Guid, string> _fullCategoryNames;

        private SearchRows(Loaded loaded, Dictionary<Guid, string> categoryNames, HashSet<Guid> hiddenCategories, Dictionary<Guid, string> fullCategoryNames,
            Func<Transaction, IEnumerable<Transaction>> sharing) : base(loaded, categoryNames, hiddenCategories, sharing) =>
            _fullCategoryNames = fullCategoryNames;

        /// <inheritdoc cref="RegisterRows.LoadAsync"/>
        public static new async Task<SearchRows> LoadAsync(AppDbContext db, IEnumerable<Transaction> rows, Func<Transaction, IEnumerable<Transaction>> sharing)
        {
            var loaded = await LoadCommonAsync(db, rows);
            var categories = await db.Set<Category>().AsNoTracking().ToDictionaryAsync(c => c.Id);
            var groupNames = await db.Set<CategoryGroup>().ToDictionaryAsync(g => g.Id, g => g.Name);
            // A category as the register's Category box names it: "Group: Parent: Name"; a payment category keeps its own name.
            string FullName(Category c) => c.Kind != CategoryKind.Normal ? c.Name
                : string.Join(": ", new[] { groupNames.GetValueOrDefault(c.GroupId), c.ParentId is Guid p ? categories.GetValueOrDefault(p)?.Name : null, c.Name }
                    .Where(s => !string.IsNullOrEmpty(s)));
            return new SearchRows(loaded, categories.ToDictionary(c => c.Key, c => c.Value.Name), categories.Values.Where(c => c.IsHidden).Select(c => c.Id).ToHashSet(),
                categories.ToDictionary(c => c.Key, c => FullName(c.Value)), sharing);
        }

        private string? FullCategoryName(Guid? id) => id is Guid key ? _fullCategoryNames.GetValueOrDefault(key) : null;

        /// <summary>
        /// What the search reads: the payee, the other account of a transfer, the row's own account, the memo, and the
        /// full names of its category, its split lines' categories and a transfer's category.
        /// </summary>
        public IEnumerable<string> SearchText(Transaction t)
        {
            var other = t.TransferAccountId is Guid otherId ? _accounts.GetValueOrDefault(otherId)?.Name : null;
            var texts = new List<string?>
            {
                PayeeName(t.PayeeId), other, _accounts[t.AccountId].Name, t.Memo,
                FullCategoryName(t.CategoryId), FullCategoryName(TransferCategory(t)?.CategoryId),
            };
            texts.AddRange(_linesByParent[t.Id].Select(l => FullCategoryName(l.CategoryId)));
            return texts.Where(s => !string.IsNullOrEmpty(s))!;
        }
    }
}
