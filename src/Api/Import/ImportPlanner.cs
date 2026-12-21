using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Budgeting.Api.Accounts;
using Budgeting.Api.Budget;
using Budgeting.Api.Categories;
using Budgeting.Api.Import.Ynab;
using Budgeting.Api.Infrastructure;
using Budgeting.Api.Payees;
using Budgeting.Api.Transactions;
using Budgeting.Engine;
using Budgeting.Engine.Needs;
using E = Budgeting.Engine.BudgetMaths;

namespace Budgeting.Api.Import;

/// <summary>
/// Turns an export and a snapshot of the budget into an <see cref="ImportPlan"/> (SPEC 4.11, "Shape: fetch, plan, apply").
/// Pure: no database, no HTTP, no clock (today is the snapshot's). The export is checked against itself first; then every
/// account, category, transaction and allocation is decided, each row through <see cref="TransactionShape.Check"/> in
/// import mode, landing in the smallest valid shape when the rules refuse it as the source had it.
/// </summary>
public static class ImportPlanner
{
    /// <summary>The importer's version; part of the plan hash.</summary>
    public const string Version = "1";

    public const string ImportIdPrefix = "ynab:";
    public const string RemovedGroupSourceId = "removed-in-ynab";
    public const string RemovedGroupName = "Removed in YNAB";
    public const string HiddenGroupSourceId = "hidden-in-ynab";
    public const string HiddenGroupName = "Hidden in YNAB";
    public const string StartingBalancePayee = "Starting Balance";
    public const long MaxCents = 1_000_000_000_000;

    public static readonly string[] InflowNames = ["Inflow: Ready to Assign", "Inflow: To be Budgeted", "Ready to Assign", "To be Budgeted"];
    public static readonly string[] UncategorisedNames = ["Uncategorized", "Uncategorised"];

    /// <summary>The one answer to a payment category choice the report did not offer (400, nothing planned).</summary>
    public const string ChoiceRefused = "Choose payment categories from the preview's lists. Preview again.";

    /// <summary>The refusal's problem code: the client recovers on it by previewing again with no choices, keeping the token.</summary>
    public const string ChoiceRefusedCode = "payment-choice-refused";

    public static ImportPlan Plan(YnabPlan export, ImportSnapshot snapshot, ImportOptions options) =>
        new Run(export, snapshot, options).Plan();

    private static readonly Regex IdShape = new(@"\A[A-Za-z0-9_-]{1,100}\z", RegexOptions.CultureInvariant);

    public static bool IsValidId(string? id) => id is not null && IdShape.IsMatch(id);

    /// <summary>A fixed id for something the plan creates, used only inside the plan's in-memory checks and projection.</summary>
    internal static Guid MemoryId(string key) => new(SHA256.HashData(Encoding.UTF8.GetBytes("import-memory|" + key))[..16]);

    private enum MapKind { Category, Income, None }

    private sealed record CatMap(MapKind Kind, CategoryRef? Ref);

    /// <summary>Said after a loan's does-not-add-up line: YNAB adds loan interest to the balance without listing it.</summary>
    internal const string LoanInterestNote = " YNAB adds a loan's interest to its balance without listing it as a transaction, so on a loan the gap is usually that interest.";

    private sealed class Acct
    {
        public required string Src { get; init; }
        public required YnabAccount Y { get; init; }
        public required AccountGroup Group { get; init; }
        public required Account? Here { get; init; }
        public required string Name { get; init; }
        public required long BalanceCents { get; init; }

        /// <summary>What its live transactions in the export add up to (parent rows only), and how many of them there are.</summary>
        public long SumCents { get; set; }
        public int RowCount { get; set; }
        public int Unapproved { get; set; }
        public bool AddsUp => SumCents == BalanceCents;
        public AccountRef Ref => Here is null ? AccountRef.New(Src) : AccountRef.Existing(Here.Id);
        public Guid Mem => Here?.Id ?? MemoryId(Ref.Key);
        public bool ClosedHere => Here?.IsClosed == true;
        public bool IsTracking => Group == AccountGroup.Tracking;
        public CategoryRef? PaymentRef { get; set; }

        /// <summary>The source category the owner chose as this new account's payment category, or null.</summary>
        public YnabCategory? Chosen { get; set; }
    }

    private sealed class NewCat
    {
        public required string Src { get; init; }
        public required GroupRef Group { get; init; }
        public required string Name { get; init; }
        public required int SortOrder { get; init; }
        public required bool Hidden { get; init; }
        public YnabCategory? Y { get; init; }

        /// <summary>Listed only by the run that creates the category, so an unchanged re-run lists nothing.</summary>
        public ReportItem? Note { get; init; }
    }

    private sealed class Want
    {
        public required string SourceId { get; init; }
        public required Acct A { get; init; }
        public required string ImportId { get; init; }
        public required DateOnly Date { get; init; }
        public required long Amount { get; init; }
        public string? Payee { get; init; }
        public CategoryRef? Cat { get; init; }
        public bool Income { get; init; }
        public string Memo { get; init; } = "";
        public TransactionState State { get; init; }
        public bool NeedsApproval { get; init; }
        public List<PlannedLine>? Lines { get; init; }
        public bool StartingBalance { get; init; }
        public Want? Other { get; set; }
        public List<ReportItem> Notes { get; } = [];
        public bool Done { get; set; }
        public bool IsTransfer => Other is not null;
        public string Key => KeyOf(A.Ref, ImportId);
    }

    private static string KeyOf(AccountRef account, string importId) => account.Key + "|" + importId;

    private sealed class Causes
    {
        public int EditedHere, ReconciledHere, DeletedHere, SkippedClosed, PairsNotCreated;
    }

    private sealed class Run(YnabPlan x, ImportSnapshot s, ImportOptions o)
    {
        private readonly BudgetSnapshot _b = s.Budget;

        /// <summary>The category each kept source id answers to (a merge's aliases, docs/SPEC.md 4.9 "Merging a category").</summary>
        private readonly Dictionary<string, Guid> _aliasOf = s.CategoryAliases.ToDictionary(a => a.ExternalId, a => a.CategoryId, StringComparer.Ordinal);
        private ImportPlan _plan = null!;
        private bool _first;

        private readonly Dictionary<string, Acct> _accts = new(StringComparer.Ordinal);
        private readonly Dictionary<string, CatMap> _catMap = new(StringComparer.Ordinal);
        private readonly Dictionary<string, NewCat> _newCats = new(StringComparer.Ordinal);
        private readonly Dictionary<string, PlannedGroup> _newGroups = new(StringComparer.Ordinal);
        private readonly Dictionary<Guid, ShapeAccount> _shapeAccounts = new();
        private readonly Dictionary<Guid, ShapeCategory> _shapeCats = new();
        private readonly Dictionary<string, YnabPayee> _payees = new(StringComparer.Ordinal);
        private readonly Dictionary<string, YnabTransaction> _txById = new(StringComparer.Ordinal);
        private readonly Dictionary<string, YnabSubtransaction> _subById = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<YnabSubtransaction>> _subsOf = new(StringComparer.Ordinal);
        private readonly List<YnabTransaction> _txs = [];
        private readonly HashSet<string> _startingBalances = new(StringComparer.Ordinal);
        private readonly List<Want> _wants = [];
        private readonly Dictionary<string, Want> _wantsByKey = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Causes> _causes = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _trackingNotLanded = new(StringComparer.Ordinal);
        private readonly List<(YnabCategory Category, YnabCategoryGroup? Group)> _treatedAsUncategorised = [];
        private readonly Dictionary<string, string> _choiceByCategory = new(StringComparer.Ordinal);

        // The budget as it stands.
        private readonly Dictionary<string, Transaction> _hereByKey = new(StringComparer.Ordinal);
        private ILookup<Guid, Transaction> _linesOf = null!;
        private ILookup<Guid, Transaction> _byPair = null!;
        private readonly HashSet<string> _tombs = new(StringComparer.Ordinal);
        private Dictionary<string, Guid> _payeeByName = null!;
        private readonly HashSet<Guid> _claimed = [];

        public ImportPlan Plan()
        {
            Validate();
            _first = ImportTarget.Check(s.ImportSource, s.ImportSourceId, s.IsEmpty, x.Id!);
            _plan = new ImportPlan { BudgetId = s.BudgetId, SourcePlanId = x.Id!, ReplaceAllocations = o.ReplaceAllocations, FirstImport = _first };

            IndexHere();
            MapAccounts();
            MapCategories();
            IndexTransactions();
            MeasureAccounts();
            BuildWants();
            NoteMissingPayees();
            CheckHalfTheIds();
            foreach (var want in _wants.Where(w => !w.Done).ToList())
                if (!want.Done) Land(want);
            PlanGone();
            ListTreatedAsUncategorised();
            PlanAllocations();
            PlanCategories();
            PlanAccounts();
            ListTrackingActivity();
            ListScheduled();
            Project();
            _plan.PlanHash = PlanHashing.Compute(_plan);
            return _plan;
        }

        // ---------------------------------------------------------------- checking the export

        private static void Stop(string message) => throw new ImportStoppedException(message);

        private static long Cents(long? milliunits, string what)
        {
            if (milliunits is not long m) { Stop($"The import was stopped: {what} has no amount."); return 0; }
            if (m % 10 != 0) Stop($"The import was stopped: {what} is not a whole number of cents.");
            var cents = m / 10;
            if (cents > MaxCents || cents < -MaxCents) Stop($"The import was stopped: {what} is beyond the largest amount the app can hold.");
            return cents;
        }

        private static void CheckAmount(long? milliunits, string what)
        {
            if (milliunits is not null) Cents(milliunits, what);
        }

        private static DateOnly Date(string? text, string what)
        {
            if (!DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                Stop($"The import was stopped: {what} does not have a valid date.");
            if (date < DateBounds.Min || date > DateBounds.Max)
                Stop($"The import was stopped: {what} has a date outside {DateBounds.Min:yyyy-MM-dd} to {DateBounds.Max:yyyy-MM-dd}.");
            return date;
        }

        private static void CheckOptionalDate(string? text, string what)
        {
            if (text is not null) Date(text, what);
        }

        private static DateTimeOffset? Moment(string? text, string what)
        {
            if (text is null) return null;
            if (!DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at))
                Stop($"The import was stopped: {what} does not have a valid date.");
            var day = DateOnly.FromDateTime(at.UtcDateTime);
            if (day < DateBounds.Min || day > DateBounds.Max) Stop($"The import was stopped: {what} has a date outside the dates the app accepts.");
            return at.ToUniversalTime();
        }

        private static void CheckIds(string kind, IEnumerable<string?> ids)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var id in ids)
            {
                if (!IsValidId(id)) Stop($"The import was stopped: a {kind} has an id that is not in the expected form.");
                if (!seen.Add(id!)) Stop($"The import was stopped: two {kind}s share the id {id}.");
            }
        }

        private static void CheckRef(string? id, string what)
        {
            if (id is not null && !IsValidId(id)) Stop($"The import was stopped: {what} refers to an id that is not in the expected form.");
        }

        private void Validate()
        {
            if (!IsValidId(x.Id)) Stop("The import was stopped: the budget's id is not in the expected form.");
            if (x.CurrencyFormat?.DecimalDigits != 2) Stop("The import was stopped: the budget's currency does not use two decimal places.");

            CheckIds("account", (x.Accounts ?? []).Select(a => a.Id));
            CheckIds("payee", (x.Payees ?? []).Select(p => p.Id));
            CheckIds("category group", (x.CategoryGroups ?? []).Select(g => g.Id));
            CheckIds("category", (x.Categories ?? []).Select(c => c.Id));
            CheckIds("transaction", (x.Transactions ?? []).Select(t => t.Id));
            CheckIds("split line", (x.Subtransactions ?? []).Select(t => t.Id));
            CheckIds("scheduled transaction", (x.ScheduledTransactions ?? []).Select(t => t.Id));

            foreach (var a in Live(x.Accounts, a => a.Deleted))
            {
                var what = $"account {a.Id}";
                Cents(a.Balance, what + "'s balance");
                CheckAmount(a.ClearedBalance, what + "'s cleared balance");
                CheckAmount(a.UnclearedBalance, what + "'s uncleared balance");
                Moment(a.LastReconciledAt, what + "'s last reconciliation");
                if (string.IsNullOrWhiteSpace(a.Name)) Stop($"The import was stopped: {what} has no name.");
                if (a.OnBudget is null || a.Closed is null) Stop($"The import was stopped: {what} is missing whether it is in the budget or closed.");
            }
            foreach (var p in Live(x.Payees, p => p.Deleted)) CheckRef(p.TransferAccountId, $"payee {p.Id}");
            foreach (var g in Live(x.CategoryGroups, g => g.Deleted))
                if (string.IsNullOrWhiteSpace(g.Name)) Stop($"The import was stopped: category group {g.Id} has no name.");
            foreach (var c in Live(x.Categories, c => c.Deleted))
            {
                var what = $"category {c.Id}";
                if (string.IsNullOrWhiteSpace(c.Name)) Stop($"The import was stopped: {what} has no name.");
                CheckRef(c.CategoryGroupId, what);
                CheckCategoryFigures(c, what);
            }
            foreach (var m in Live(x.Months, m => m.Deleted))
            {
                Date(m.Month, "a month");
                CheckAmount(m.Income, $"month {m.Month}'s income");
                CheckAmount(m.Budgeted, $"month {m.Month}'s allocations");
                CheckAmount(m.Activity, $"month {m.Month}'s activity");
                CheckAmount(m.ToBeBudgeted, $"month {m.Month}'s money left to allocate");
                foreach (var c in Live(m.Categories, c => c.Deleted))
                {
                    if (!IsValidId(c.Id)) Stop($"The import was stopped: a category in month {m.Month} has an id that is not in the expected form.");
                    CheckCategoryFigures(c, $"category {c.Id} in month {m.Month}");
                }
            }
            foreach (var t in Live(x.Transactions, t => t.Deleted))
            {
                var what = $"transaction {t.Id}";
                Date(t.Date, what);
                Cents(t.Amount, what);
                if (!IsValidId(t.AccountId)) Stop($"The import was stopped: {what} has no account.");
                foreach (var r in new[] { t.PayeeId, t.CategoryId, t.TransferAccountId, t.TransferTransactionId }) CheckRef(r, what);
                if (t.Cleared is not ("cleared" or "uncleared" or "reconciled")) Stop($"The import was stopped: {what} has an unknown cleared state.");
                if (t.Approved is null) Stop($"The import was stopped: {what} is missing whether it is approved.");
            }
            foreach (var t in Live(x.Subtransactions, t => t.Deleted))
            {
                var what = $"split line {t.Id}";
                Cents(t.Amount, what);
                if (!IsValidId(t.TransactionId)) Stop($"The import was stopped: {what} has no transaction.");
                foreach (var r in new[] { t.PayeeId, t.CategoryId, t.TransferAccountId, t.TransferTransactionId }) CheckRef(r, what);
            }
            foreach (var t in Live(x.ScheduledTransactions, t => t.Deleted))
            {
                var what = $"scheduled transaction {t.Id}";
                CheckAmount(t.Amount, what);
                CheckOptionalDate(t.DateFirst, what);
                CheckOptionalDate(t.DateNext, what);
                foreach (var r in new[] { t.AccountId, t.PayeeId, t.CategoryId, t.TransferAccountId }) CheckRef(r, what);
            }
        }

        private static void CheckCategoryFigures(YnabCategory c, string what)
        {
            CheckAmount(c.Budgeted, what + "'s allocation");
            CheckAmount(c.Activity, what + "'s activity");
            CheckAmount(c.Balance, what + "'s balance");
            CheckAmount(c.GoalTarget, what + "'s Needed amount");
            CheckOptionalDate(c.GoalTargetDate, what);
        }

        private static IEnumerable<T> Live<T>(List<T>? items, Func<T, bool?> deleted) => (items ?? []).Where(i => deleted(i) != true);

        /// <summary>
        /// What each account's transactions in the export add up to. A sum that differs from the source's balance is not a stop
        /// (owner, 1 December 2026): a loan's balance there can include interest its transactions do not, so the account comes
        /// across as its transactions stand and is listed (<see cref="ListUnbalanced"/>). The one stop left is an account that
        /// is not tracking, has a balance, and has no transactions in the export at all: that export really is incomplete.
        /// </summary>
        private void MeasureAccounts()
        {
            foreach (var t in _txs)
            {
                var a = _accts[t.AccountId!];
                a.SumCents += t.Amount!.Value / 10;
                a.RowCount++;
                if (t.Approved != true) a.Unapproved++;
            }
            // The words are the owner's own figures shown to the owner; a stop's message is never logged.
            foreach (var a in _accts.Values.OrderBy(a => a.Src, StringComparer.Ordinal))
                if (!a.IsTracking && a.RowCount == 0 && a.BalanceCents != 0)
                    Stop($"The import was stopped: {a.Name} has a balance of {CentsText.Format(a.BalanceCents)} in YNAB but the export holds none of its "
                        + "transactions, so the export is incomplete. Nothing was imported.");
        }

        /// <summary>
        /// On a re-run with at least one transaction in the export, the export must look like the same budget:
        /// (a) when imported accounts here still hold imported rows, at least one of them must be in the export (reissued
        /// account ids, or a different budget); (b) at least half of the imported rows on the accounts that are in the export
        /// must be in it, matched by account and import id (reissued transaction ids). Rows on accounts left out of the
        /// export do not count: nothing in such an account is ever deleted, and an old account deleted at the source may
        /// hold most of the history.
        /// </summary>
        private void CheckHalfTheIds()
        {
            if (_first || _txs.Count == 0) return;
            var imported = _hereByKey.Values.Where(t => t.ImportId!.StartsWith(ImportIdPrefix, StringComparison.Ordinal)).ToList();

            // Only an imported account still holding imported rows is evidence: one emptied and deleted at the source is not.
            var holding = imported.Select(t => t.AccountId).ToHashSet();
            holding.IntersectWith(_b.Accounts.Where(a => a.ExternalId is not null).Select(a => a.Id));
            if (holding.Count > 0 && !_accts.Values.Any(a => a.Here is not null && holding.Contains(a.Here.Id)))
                Stop("The import was stopped: none of the accounts imported here is in the export, so it does not look like the same budget.");

            var exported = _wants.Select(w => w.Key).ToHashSet(StringComparer.Ordinal);
            foreach (var t in _txs) exported.Add(KeyOf(_accts[t.AccountId!].Ref, ImportIdPrefix + t.Id));
            var inExport = _accts.Values.Where(a => a.Here is not null).Select(a => a.Here!.Id).ToHashSet();
            var here = imported.Where(t => inExport.Contains(t.AccountId)).ToList();
            var found = here.Count(t => exported.Contains(KeyOf(AccountRef.Existing(t.AccountId), t.ImportId!)));
            if (here.Count > 0 && found * 2 < here.Count)
                Stop($"The import was stopped: the export has only {found} of the {here.Count} transactions already imported here, so it does not look like the same budget.");
        }

        // ---------------------------------------------------------------- the budget as it stands

        private void IndexHere()
        {
            foreach (var t in _b.Transactions.Where(t => t.SplitParentId is null && t.ImportId is not null))
                _hereByKey[KeyOf(AccountRef.Existing(t.AccountId), t.ImportId!)] = t;
            _linesOf = _b.Transactions.Where(t => t.SplitParentId is not null).ToLookup(t => t.SplitParentId!.Value);
            _byPair = _b.Transactions.Where(t => t.SplitParentId is null && t.TransferPairId is not null).ToLookup(t => t.TransferPairId!.Value);
            foreach (var t in s.Tombstones) _tombs.Add(KeyOf(AccountRef.Existing(t.AccountId), t.ImportId));
            _payeeByName = s.PayeeNames.ToDictionary(n => n.NormalisedName, n => n.PayeeId, StringComparer.Ordinal);
            // Shapes are judged as if an account closed here were open: what a closed account may take is decided only when
            // landing (new and changed rows skipped, unchanged ones left), never by degrading what the source has.
            foreach (var a in _b.Accounts) _shapeAccounts[a.Id] = ShapeAccount.From(a) with { IsClosed = false };
            foreach (var c in _b.Categories) _shapeCats[c.Id] = ShapeCategory.From(c, !_b.IsLeaf(c.Id));
        }

        /// <summary>
        /// The row's other transfer leg here, found as every reader finds it (<see cref="TransferLegs.PartnerOf"/>): null for a
        /// plain row and for a lone leg, whatever other rows share its pair id.
        /// </summary>
        private Transaction? PairOf(Transaction row) =>
            row.TransferPairId is Guid pair ? TransferLegs.PartnerOf(row, _byPair[pair]) : null;

        private List<Transaction> LinesOf(Transaction row) => _linesOf[row.Id].ToList();

        private bool Untouched(Transaction row) =>
            row.ImportHash is not null
            && ImportHashing.Compute(row, LinesOf(row)) == row.ImportHash;

        private static bool IsReconciled(Transaction row) => row.State == TransactionState.Reconciled;

        private List<HeldRow> Held(params Transaction?[] rows)
        {
            var held = new List<HeldRow>();
            foreach (var row in rows.OfType<Transaction>())
            {
                held.Add(new HeldRow(row.Id, row.Revision));
                held.AddRange(LinesOf(row).Select(l => new HeldRow(l.Id, l.Revision)));
            }
            return held;
        }

        private Causes CausesOf(Acct a) => _causes.TryGetValue(a.Src, out var c) ? c : _causes[a.Src] = new Causes();

        // ---------------------------------------------------------------- accounts

        private static AccountGroup? KindOf(YnabAccount a) => a.Type switch
        {
            "mortgage" or "autoLoan" or "studentLoan" or "personalLoan" or "medicalDebt" or "otherDebt" => AccountGroup.Loan,
            "otherAsset" or "otherLiability" => AccountGroup.Tracking,
            "checking" or "savings" or "cash" => a.OnBudget == true ? AccountGroup.Cash : AccountGroup.Tracking,
            "creditCard" or "lineOfCredit" => a.OnBudget == true ? AccountGroup.Credit : AccountGroup.Tracking,
            _ => null,
        };

        /// <summary>Untrusted text cut to letters, digits and spaces and to a length, for a stop's message.</summary>
        private static string SafeText(string? value, int max)
        {
            var kept = new string((value ?? "").Where(ch => char.IsAsciiLetterOrDigit(ch) || ch == ' ').ToArray()).Trim();
            return kept.Length == 0 ? "no kind given" : kept.Length <= max ? kept : kept[..max] + "…";
        }

        private void MapAccounts()
        {
            var live = Live(x.Accounts, a => a.Deleted).ToList();
            foreach (var y in live)
            {
                var known = KindOf(y);
                // An unknown kind kept off the budget cannot affect the budget, so it comes across as a tracking account.
                if (known is null && y.OnBudget == true)
                    Stop($"The import was stopped: the account {y.Name} is of a kind the app does not know ({SafeText(y.Type, 40)}).");
                var group = known ?? AccountGroup.Tracking;
                var here = _b.Accounts.FirstOrDefault(a => a.ExternalId == y.Id);
                if (known is null && here is null)
                    Item("account-kind-unknown",
                        $"{Shorten(y.Name!, FieldLimits.Name)} is a kind of account the app does not know and is kept off the budget in YNAB, "
                        + "so it was brought across as a tracking account.", y.Id);
                var acct = new Acct
                {
                    Src = y.Id!,
                    Y = y,
                    Group = here?.Group ?? group,
                    Here = here,
                    Name = Cut(y.Name!, FieldLimits.Name, "account name", y.Id),
                    BalanceCents = y.Balance!.Value / 10,
                };
                _accts[acct.Src] = acct;

                if (here is null)
                {
                    _shapeAccounts[acct.Mem] = new ShapeAccount(acct.Mem, acct.Name, acct.Group, false);
                    if (PaymentCategories.KindFor(acct.Group) is CategoryKind kind)
                    {
                        acct.PaymentRef = CategoryRef.PaymentOf(acct.Src);
                        var mem = MemoryId(acct.PaymentRef.Key);
                        _shapeCats[mem] = new ShapeCategory(mem, acct.Name, kind, false);
                    }
                }
                else
                {
                    if (here.PaymentCategoryId is Guid pay) acct.PaymentRef = CategoryRef.Existing(pay);
                    if (here.Group != group)
                        Item("account-kind-differs", $"{here.Name} is a different kind of account in YNAB now. It was left as it is here.", y.Id);
                    // Information only: valuations are made only when an account is created, so a drift is said, never written.
                    if (here.Group == AccountGroup.Tracking
                        && AccountBalances.Latest(s.Valuations.Where(v => v.AccountId == here.Id)) is { } latest
                        && latest.AmountCents != acct.BalanceCents)
                        Item("tracking-valuation-differs",
                            $"{here.Name} is worth {CentsText.Format(acct.BalanceCents)} in YNAB but its latest valuation here is "
                            + $"{CentsText.Format(latest.AmountCents)}. Nothing was changed; add a valuation here if you want them to agree.", y.Id);
                    if (y.Closed == true && !here.IsClosed)
                        Item("account-closed-in-source", $"{here.Name} is closed in YNAB. It was left open here; close it here if you want to.", y.Id);
                }
            }

            var inExport = live.Select(a => a.Id!).ToHashSet(StringComparer.Ordinal);
            foreach (var here in _b.Accounts.Where(a => a.ExternalId is not null && !inExport.Contains(a.ExternalId)))
            {
                _plan.AccountsLeftAlone++;
                Item("account-not-in-export", $"{here.Name} is not in the export (deleted or left out in YNAB). Nothing in it was changed.", here.ExternalId);
            }
        }

        private void PlanAccounts()
        {
            foreach (var a in _accts.Values.Where(a => a.Here is null).OrderBy(a => a.Src, StringComparer.Ordinal))
            {
                var closeAfter = false;
                if (a.Y.Closed == true)
                {
                    // Closed at the balance it will have here: what its rows add up to (a tracking account: its valuation), never
                    // the source's figure, so an account is never closed with money in it.
                    var here = a.IsTracking ? a.BalanceCents : PlannedSumOn(a);
                    if (here == 0) closeAfter = true;
                    else Item("account-left-open", here == a.BalanceCents
                        ? $"{a.Name} is closed in YNAB but its balance is {CentsText.Format(here)}, so it was left open."
                        : $"{a.Name} is closed in YNAB but its balance here is {CentsText.Format(here)}, where YNAB shows {CentsText.Format(a.BalanceCents)}, so it was left open.", a.Src);
                }
                if (a.Group == AccountGroup.Loan)
                    Item("loan-without-terms", $"{a.Name} was brought across as a loan with no terms. Enter its rate and repayment. "
                        + (a.Chosen is { } chosen
                            ? $"Its repayments came across in its payment category, from {chosen.Name?.Trim()} in YNAB."
                            : "Its repayments came across in the categories YNAB had for them, and the loan's own payment category here starts empty.")
                        + " When you enter its terms, set the next repayment date to the next one due: repayments already made are not matched to earlier dates.", a.Src);

                PlannedReconciliation? reconciliation = null;
                if (!a.IsTracking)
                {
                    var reconciled = ReconciledRowsOn(a);
                    if (reconciled.Count > 0)
                    {
                        var at = Moment(a.Y.LastReconciledAt, $"account {a.Src}'s last reconciliation")
                            ?? new DateTimeOffset(reconciled.Max(r => r.Date).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
                        reconciliation = new PlannedReconciliation(at, reconciled.Sum(r => r.Amount));
                    }
                }
                _plan.Accounts.Add(new PlannedAccount(a.Src, a.Name, a.Group, a.IsTracking ? TrackingKind.Other : null, closeAfter,
                    a.IsTracking ? a.BalanceCents : null, reconciliation, a.Chosen?.Id));
            }
        }

        /// <summary>What the rows the plan writes on a new account add up to, either leg of a transfer included.</summary>
        private long PlannedSumOn(Acct a)
        {
            var sum = 0L;
            foreach (var row in _plan.Creates.Select(c => c.Row).Concat(_plan.Updates.Select(u => u.Row)))
            {
                if (row.Account.Key == a.Ref.Key) sum += row.AmountCents;
                if (row.Transfer is { } side && side.Account.Key == a.Ref.Key) sum -= row.AmountCents;
            }
            return sum;
        }

        /// <summary>The rows the plan creates on a new account that land reconciled, either leg of a transfer included.</summary>
        private List<(DateOnly Date, long Amount)> ReconciledRowsOn(Acct a)
        {
            var rows = new List<(DateOnly, long)>();
            foreach (var row in _plan.Creates.Select(c => c.Row))
            {
                if (row.Account.Key == a.Ref.Key && row.State == TransactionState.Reconciled) rows.Add((row.Date, row.AmountCents));
                if (row.Transfer is { } side && side.Account.Key == a.Ref.Key && side.State == TransactionState.Reconciled) rows.Add((row.Date, -row.AmountCents));
            }
            return rows;
        }

        // ---------------------------------------------------------------- categories

        /// <summary>
        /// The source group that holds card and loan payment categories, matched as data (trimmed, any case); never shown as the app's own words.
        /// </summary>
        public const string PaymentGroupName = "Credit Card Payments";

        private static bool SameName(string? a, string? b) => string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// SPEC 4.11, "Groups and categories". A group's own-use flag is set on every group in real exports and is never read.
        /// Among categories whose own flag is set: the uncategorised one by name (optional), and the inflow one as the one that
        /// remains. A payment category sits in the payment group and is named as exactly one card or loan. Every other category
        /// is ordinary and always comes across, in its own group, hidden as the source has it.
        /// </summary>
        private void MapCategories()
        {
            var groupList = Live(x.CategoryGroups, g => g.Deleted).ToList();
            var groups = groupList.ToDictionary(g => g.Id!, StringComparer.Ordinal);
            var groupBase = (_b.Groups.Count == 0 ? -1 : _b.Groups.Max(g => g.SortOrder)) + 1;
            var groupIndex = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var g in groupList) groupIndex[g.Id!] = groupIndex.Count;
            YnabCategoryGroup? GroupOf(YnabCategory c) => c.CategoryGroupId is null ? null : groups.GetValueOrDefault(c.CategoryGroupId);

            var live = Live(x.Categories, c => c.Deleted).ToList();
            var hasTransactions = Live(x.Transactions, t => t.Deleted).Any();

            // The source's own categories: the uncategorised one by name, the inflow one as what remains. A payment category is
            // recognised by its group and name whatever its flag, so it never counts among them.
            bool IsPayment(YnabCategory c) => GroupOf(c) is { } g && SameName(g.Name, PaymentGroupName)
                && _accts.Values.Any(a => a.Group is AccountGroup.Credit or AccountGroup.Loan && SameName(a.Y.Name, c.Name));
            var own = live.Where(c => c.Internal == true && !IsPayment(c)).ToList();
            var uncategorised = own.Where(c => UncategorisedNames.Any(n => SameName(n, c.Name))).ToList();
            var rest = own.Except(uncategorised).ToList();
            YnabCategory? inflow = null;
            if (rest.Count == 1) inflow = rest[0];
            else if (rest.Count > 1)
            {
                var named = rest.Where(c => InflowNames.Any(n => SameName(n, c.Name))).ToList();
                if (named.Count == 1) inflow = named[0];
                else
                    Stop($"The import was stopped: YNAB marks more than one category as its own ({string.Join("; ", rest.Select(c => Facts(c, GroupOf(c))))}), "
                        + "so the category it uses for income cannot be told apart. Nothing was imported.");
            }
            if (inflow is null && hasTransactions)
                Stop("The import was stopped: the category YNAB uses for income could not be found, so income cannot be told from spending. Nothing was imported.");
            foreach (var c in uncategorised) _catMap[c.Id!] = new CatMap(MapKind.None, null);
            if (inflow is not null) _catMap[inflow.Id!] = new CatMap(MapKind.Income, null);
            // Any other self-flagged category is the source's own and of unknown purpose: treated as uncategorised, not created.
            foreach (var c in rest.Where(c => c != inflow).OrderBy(c => c.Id, StringComparer.Ordinal))
            {
                _catMap[c.Id!] = new CatMap(MapKind.None, null);
                _treatedAsUncategorised.Add((c, GroupOf(c)));
            }

            ReadChoices();
            var orderInGroup = new Dictionary<string, int>(StringComparer.Ordinal);
            var pairings = new List<(YnabCategory Category, Acct Account, bool Chosen)>();
            foreach (var c in live)
            {
                if (_catMap.ContainsKey(c.Id!)) continue;
                var g = GroupOf(c);
                ReportItem? note = null;
                if (g is not null && SameName(g.Name, PaymentGroupName))
                {
                    if (PaymentAccountFor(c, g) is { } account)
                    {
                        _catMap[c.Id!] = account.PaymentRef is { } pay
                            ? new CatMap(MapKind.Category, pay)
                            : throw new ImportStoppedException(
                                $"The import was stopped: the payment category {Facts(c, g)} matches the account {account.Name}, which has no payment category here.");
                        pairings.Add((c, account, false));
                        continue;
                    }
                    note = new ReportItem("account-payment-category-without-account",
                        $"The category {c.Name?.Trim()} in the group {g.Name} matched no card or loan by name, so it was brought across as an ordinary category. "
                        + "Its card may have been closed or deleted in YNAB.", c.Id);
                }

                // Every other category is an ordinary one, whatever its flags.
                var here = CategoryHere(c.Id!);
                if (here is not null)
                {
                    _catMap[c.Id!] = new CatMap(MapKind.Category, CategoryRef.Existing(here.Id));
                    continue;
                }

                // From here the category would be created as an ordinary one, so it may be chosen as a new card's or loan's
                // payment category instead: then it maps there, as a match by name does, and no group is resolved for it.
                var groupName = g is null ? (c.Hidden == true ? HiddenGroupName : RemovedGroupName)
                    : _b.Groups.FirstOrDefault(e => e.ExternalId == g.Id)?.Name ?? Shorten(g.Name!, FieldLimits.Name);
                // Hidden as it will be here: as the source hides it, or because its group is gone (as when it is created below).
                _plan.PaymentCandidates.Add(new PaymentCandidate(c.Id!, Shorten(c.Name!, FieldLimits.Name), groupName, c.Hidden == true || g?.Hidden == true || g is null));
                if (_choiceByCategory.TryGetValue(c.Id!, out var chosenId) && _accts.TryGetValue(chosenId, out var chosenFor)
                    && chosenFor is { Here: null, PaymentRef: { } chosenPay })
                {
                    _catMap[c.Id!] = new CatMap(MapKind.Category, chosenPay);
                    chosenFor.Chosen = c;
                    pairings.Add((c, chosenFor, true));
                    continue;
                }

                var groupRef = g is not null ? GroupFor(g, groupBase + groupIndex[g.Id!])
                    : c.Hidden == true ? SyntheticGroup(HiddenGroupSourceId, HiddenGroupName, 1)
                    : SyntheticGroup(RemovedGroupSourceId, RemovedGroupName, 0);
                if (g is null && c.Hidden != true)
                    note = new ReportItem("category-group-gone",
                        $"The group of {c.Name?.Trim()} is gone in YNAB, so it was brought across hidden in the group {RemovedGroupName}.", c.Id);
                var order = orderInGroup.TryGetValue(groupRef.Key, out var n) ? n : BaseOrderIn(groupRef);
                orderInGroup[groupRef.Key] = order + 1;
                AddNewCategory(new NewCat
                {
                    Src = c.Id!,
                    Group = groupRef,
                    Name = Cut(c.Name!, FieldLimits.Name, "category name", c.Id),
                    SortOrder = order,
                    // A category whose group is gone is hidden, as a removed one always was.
                    Hidden = c.Hidden == true || g?.Hidden == true || g is null,
                    Y = c,
                    Note = note,
                });
            }
            // A category id that transactions use but the export does not list becomes a hidden "Removed category". Like any
            // category that would be created, it is offered as a new card's or loan's payment category, under the name it
            // would have; chosen, it maps there and is not created. Its number is kept either way, so the names offered stay
            // the names made.
            var listed = live.Select(c => c.Id!).ToHashSet(StringComparer.Ordinal);
            var missing = Live(x.Transactions, t => t.Deleted).Select(t => t.CategoryId)
                .Concat(Live(x.Subtransactions, t => t.Deleted).Select(t => t.CategoryId))
                .OfType<string>()
                .Where(id => !_catMap.ContainsKey(id) && !listed.Contains(id))
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .ToList();
            // Above the highest number any category in the budget already has in such a name, not a count: one moved out of the
            // group, or renamed, must never let a later run make a second category of a name still in use. A BigInteger, so no
            // number a person gave, however long, can overflow the next or be left out of the next run's highest.
            var number = _b.Categories.Select(c => RemovedNumber(c.Name)).DefaultIfEmpty(System.Numerics.BigInteger.Zero).Max();
            foreach (var id in missing)
            {
                var here = CategoryHere(id);
                if (here is not null)
                {
                    _catMap[id] = new CatMap(MapKind.Category, CategoryRef.Existing(here.Id));
                    continue;
                }
                number++;
                var name = RemovedCategoryPrefix + number.ToString(System.Globalization.CultureInfo.InvariantCulture);
                _plan.PaymentCandidates.Add(new PaymentCandidate(id, name, RemovedGroupName, true));
                if (_choiceByCategory.TryGetValue(id, out var chosenId) && _accts.TryGetValue(chosenId, out var chosenFor)
                    && chosenFor is { Here: null, PaymentRef: { } chosenPay })
                {
                    _catMap[id] = new CatMap(MapKind.Category, chosenPay);
                    chosenFor.Chosen = new YnabCategory { Id = id, Name = name };
                    pairings.Add((chosenFor.Chosen, chosenFor, true));
                    continue;
                }
                var groupRef = SyntheticGroup(RemovedGroupSourceId, RemovedGroupName, 0);
                var order = orderInGroup.TryGetValue(groupRef.Key, out var n) ? n : BaseOrderIn(groupRef);
                orderInGroup[groupRef.Key] = order + 1;
                AddNewCategory(new NewCat
                {
                    Src = id,
                    Group = groupRef,
                    Name = name,
                    SortOrder = order,
                    Hidden = true,
                });
            }
            OfferChoices(pairings);
            ListPayments(pairings);
        }

        private const string RemovedCategoryPrefix = "Removed category ";

        /// <summary>
        /// The category here for a source category id: the one whose <c>ExternalId</c> it is, or the one it was merged into, which
        /// keeps it as an alias (docs/SPEC.md 4.9 "Merging a category"). Null when neither, so a re-run never creates a merged
        /// category again.
        /// </summary>
        private Category? CategoryHere(string sourceId) =>
            _b.Categories.FirstOrDefault(e => e.ExternalId == sourceId)
            ?? (_aliasOf.TryGetValue(sourceId, out var id) ? _b.Categories.FirstOrDefault(e => e.Id == id) : null);

        /// <summary>
        /// N for a name "Removed category N" (N any whole number, however many digits), otherwise 0. No cap, so a number the
        /// importer made is always counted on the next run and a name is never made twice.
        /// </summary>
        private static System.Numerics.BigInteger RemovedNumber(string name) =>
            name.StartsWith(RemovedCategoryPrefix, StringComparison.Ordinal)
            && System.Numerics.BigInteger.TryParse(name.AsSpan(RemovedCategoryPrefix.Length), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n)
                ? n : System.Numerics.BigInteger.Zero;

        /// <summary>
        /// The card or loan a category in the payment group pays: the one account of its name (trimmed, any case), or, when
        /// several share the name, the only one of them open in the source. Several open ones stop the plan.
        /// </summary>
        private Acct? PaymentAccountFor(YnabCategory c, YnabCategoryGroup g)
        {
            var matches = _accts.Values.Where(a => a.Group is AccountGroup.Credit or AccountGroup.Loan && SameName(a.Y.Name, c.Name))
                .OrderBy(a => a.Src, StringComparer.Ordinal).ToList();
            if (matches.Count <= 1) return matches.FirstOrDefault();
            var open = matches.Where(a => a.Y.Closed != true).ToList();
            if (open.Count == 1)
            {
                if (open[0].Here is null)
                    Item("account-payment-category-open-one-taken",
                        $"The category {c.Name?.Trim()} in the group {g.Name} is named like {matches.Count} accounts. It was taken as the payment category "
                        + $"for {open[0].Name}, the only one of them still open in YNAB.", c.Id);
                return open[0];
            }
            Stop($"The import was stopped: the payment category {Facts(c, g)} matches more than one account by name "
                + $"({matches.Count} accounts named {matches[0].Name}, {open.Count} of them open), so it cannot be told apart.");
            return null;
        }

        private static ApiProblem ChoiceProblem() => ApiProblem.BadInput(ChoiceRefused, ChoiceRefusedCode);

        /// <summary>The owner's choices as sent: ids of the importer's shape, no account and no category twice. Checked again against the report's lists after the category loop.</summary>
        private void ReadChoices()
        {
            var accounts = new HashSet<string>(StringComparer.Ordinal);
            foreach (var choice in o.PaymentCategories ?? [])
            {
                if (choice is null || !IsValidId(choice.AccountId) || !IsValidId(choice.CategoryId)) throw ChoiceProblem();
                if (!accounts.Add(choice.AccountId!) || !_choiceByCategory.TryAdd(choice.CategoryId!, choice.AccountId!)) throw ChoiceProblem();
            }
        }

        /// <summary>
        /// Which new cards and loans may take a chosen payment category (none a category matched by name), in export order;
        /// every choice sent must be one of them paired with one of the offered categories. Nothing to choose offers nothing.
        /// </summary>
        private void OfferChoices(List<(YnabCategory Category, Acct Account, bool Chosen)> pairings)
        {
            var byName = pairings.Where(p => !p.Chosen).Select(p => p.Account.Src).ToHashSet(StringComparer.Ordinal);
            var offered = Live(x.Accounts, a => a.Deleted).Select(y => _accts[y.Id!])
                .Where(a => a.Here is null && a.Group is AccountGroup.Credit or AccountGroup.Loan && !byName.Contains(a.Src))
                .ToList();
            var offeredIds = offered.Select(a => a.Src).ToHashSet(StringComparer.Ordinal);
            var candidates = _plan.PaymentCandidates.Select(c => c.CategoryId).ToHashSet(StringComparer.Ordinal);
            foreach (var (categoryId, accountId) in _choiceByCategory)
                if (!InEffect(accountId, categoryId) && (!offeredIds.Contains(accountId) || !candidates.Contains(categoryId) || _accts[accountId].Chosen?.Id != categoryId))
                    throw ChoiceProblem();

            foreach (var a in offered)
                _plan.PaymentChoices.Add(new PaymentChoiceLine(a.Src, a.Name, a.Group == AccountGroup.Loan ? "loan" : "card", a.Chosen?.Id));
            if (offered.Count == 0) _plan.PaymentCandidates.Clear();

            // A chosen category's Needed is never set: on a loan's payment category it would stop the repayment bill being made.
            foreach (var a in offered.Where(a => a.Chosen?.GoalType is not null))
                Item("needed-on-payment-category",
                    $"{a.Chosen!.Name?.Trim()} had {TargetWords(a.Chosen)} in YNAB. It is {a.Name}'s payment category here, so it has no Needed; "
                    + "for a loan, the repayment becomes the Needed when you enter its terms.", a.Chosen.Id);
        }

        /// <summary>
        /// A choice already in effect: the account is here and its payment category came from that source category. Sent again
        /// after an Apply whose answer was lost, it is accepted and changes nothing.
        /// </summary>
        private bool InEffect(string accountId, string categoryId) =>
            _accts.TryGetValue(accountId, out var a) && a.Here?.PaymentCategoryId is Guid pay
            && CategoryHere(categoryId)?.Id == pay;

        /// <summary>Said once, by the run that creates the accounts: every pairing made (by name or chosen by the owner), and every card nothing matched.</summary>
        private void ListPayments(List<(YnabCategory Category, Acct Account, bool Chosen)> pairings)
        {
            var created = pairings.Where(p => p.Account.Here is null).OrderBy(p => p.Category.Id, StringComparer.Ordinal).ToList();
            if (created.Count > 0)
            {
                static string For(Acct a) => $"the {(a.Group == AccountGroup.Loan ? "loan" : "card")} {a.Name}";
                var one = created[0];
                Item("account-payment-category-matched",
                    created.Count == 1
                        ? one.Chosen
                            ? $"You chose the category {one.Category.Name?.Trim()} in YNAB as the payment category for {For(one.Account)}."
                            : $"The category {one.Category.Name?.Trim()} in YNAB was taken as the payment category for {For(one.Account)}."
                        : "These categories in YNAB were taken as payment categories: "
                            + string.Join("; ", created.Select(p => $"{p.Category.Name?.Trim()} for {For(p.Account)}{(p.Chosen ? " (you chose it)" : "")}")) + ".",
                    string.Join(",", created.Select(p => p.Category.Id)));
            }
            var paired = pairings.Select(p => p.Account.Src).ToHashSet(StringComparer.Ordinal);
            foreach (var a in _accts.Values.Where(a => a.Here is null && a.Group == AccountGroup.Credit && !paired.Contains(a.Src)).OrderBy(a => a.Src, StringComparer.Ordinal))
                Item("account-payment-category-unmatched",
                    $"No category in YNAB matched the card {a.Name} by name, so its payment category here starts with no allocations.", a.Src);
        }

        private void AddNewCategory(NewCat cat)
        {
            _newCats[cat.Src] = cat;
            var r = CategoryRef.New(cat.Src);
            _catMap[cat.Src] = new CatMap(MapKind.Category, r);
            var mem = MemoryId(r.Key);
            _shapeCats[mem] = new ShapeCategory(mem, cat.Name, CategoryKind.Normal, false);
        }

        private GroupRef GroupFor(YnabCategoryGroup g, int sortOrder)
        {
            var here = _b.Groups.FirstOrDefault(e => e.ExternalId == g.Id);
            if (here is not null) return new GroupRef(here.Id, null);
            if (!_newGroups.ContainsKey(g.Id!))
                _newGroups[g.Id!] = new PlannedGroup(g.Id!, Cut(g.Name!, FieldLimits.Name, "category group name", g.Id), sortOrder);
            return new GroupRef(null, g.Id);
        }

        /// <summary>A group the import makes up ("Removed in YNAB", "Hidden in YNAB"), with a fixed source id so a re-run finds it.</summary>
        private GroupRef SyntheticGroup(string sourceId, string name, int offset)
        {
            var here = _b.Groups.FirstOrDefault(e => e.ExternalId == sourceId);
            if (here is not null) return new GroupRef(here.Id, null);
            if (!_newGroups.ContainsKey(sourceId))
            {
                var order = (_b.Groups.Count == 0 ? -1 : _b.Groups.Max(g => g.SortOrder)) + 1 + (x.CategoryGroups?.Count ?? 0) + offset;
                _newGroups[sourceId] = new PlannedGroup(sourceId, name, order);
            }
            return new GroupRef(null, sourceId);
        }

        private int BaseOrderIn(GroupRef group)
        {
            if (group.Id is not Guid id) return 0;
            var inGroup = _b.Categories.Where(c => c.GroupId == id && c.ParentId is null).ToList();
            return inGroup.Count == 0 ? 0 : inGroup.Max(c => c.SortOrder) + 1;
        }

        /// <summary>A category as a stop names it: its name, its group, whether the source marks it as its own, and whether it is hidden.</summary>
        private static string Facts(YnabCategory c, YnabCategoryGroup? g)
        {
            var where = g is null ? "in no group the export lists" : $"in the group {g.Name}";
            var marked = c.Internal == true ? "marks" : "does not mark";
            return $"{c.Name} ({where}; YNAB {marked} the category as its own; the category is {(c.Hidden == true ? "hidden" : "not hidden")})";
        }

        private (CategoryRef? Ref, bool Income) MapCategory(string? id)
        {
            if (id is null || !_catMap.TryGetValue(id, out var map)) return (null, false);
            return map.Kind switch
            {
                MapKind.Category => (map.Ref, false),
                MapKind.Income => (null, true),
                _ => (null, false),
            };
        }

        private Guid MemOf(CategoryRef r) => r.Id ?? MemoryId(r.Key);

        private void PlanCategories()
        {
            var needed = new HashSet<string>(StringComparer.Ordinal);
            if (_first) needed.UnionWith(_newCats.Keys);
            else
            {
                foreach (var row in WrittenRows())
                {
                    if (row.Category?.SourceId is string id) needed.Add(id);
                    foreach (var line in row.Splits ?? []) if (line.Category?.SourceId is string lineId) needed.Add(lineId);
                }
                foreach (var a in _plan.AllocationSets) if (a.Category.SourceId is string id) needed.Add(id);
            }

            var groupsNeeded = new HashSet<string>(StringComparer.Ordinal);
            if (_first) groupsNeeded.UnionWith(_newGroups.Keys.Where(k => k != RemovedGroupSourceId));
            foreach (var cat in _newCats.Values.Where(c => needed.Contains(c.Src)).OrderBy(c => c.Src, StringComparer.Ordinal))
            {
                if (cat.Group.SourceId is string g) groupsNeeded.Add(g);
                PlannedNeed? need = null;
                if (cat.Y is { } y) need = NeedFor(y, cat.Name);
                _plan.Categories.Add(new PlannedCategory(cat.Src, cat.Group, cat.Name, cat.SortOrder, cat.Hidden, need));
                if (cat.Note is { } note) _plan.Items.Add(note);
            }
            foreach (var g in _newGroups.Values.Where(g => groupsNeeded.Contains(g.SourceId)).OrderBy(g => g.SourceId, StringComparer.Ordinal))
                _plan.Groups.Add(g);
            if (!_first)
                foreach (var cat in _newCats.Values.Where(c => !needed.Contains(c.Src) && c.Y is not null))
                    Item("category-not-created", $"{cat.Name} is not here. Nothing brought across uses it, so it was not created.", cat.Src);
        }

        /// <summary>The Needed a source target becomes, or null with the target listed in plain words.</summary>
        private PlannedNeed? NeedFor(YnabCategory c, string name)
        {
            if (c.GoalType is null) return null;
            if (MapNeed(c) is { } need) return need;
            Item("needed-not-brought", $"{name} had {TargetWords(c)} in YNAB. Nothing here matches it, so it has no Needed; set one by hand.", c.Id);
            return null;
        }

        /// <summary>The Needed a source target maps to, or null when nothing here matches it.</summary>
        private static PlannedNeed? MapNeed(YnabCategory c)
        {
            if (c.GoalTarget is not long t || t / 10 < 0) return null;
            var amount = t / 10;
            if (c.GoalType == "MF") return new PlannedNeed(NeedKind.Monthly, amount, NeedMode.SetAside);
            if (c.GoalType == "NEED" && c.GoalCadenceFrequency == 1 && c.GoalNeedsWholeAmount is bool whole)
            {
                var mode = whole ? NeedMode.SetAside : NeedMode.TopUp;
                if (c.GoalCadence == 1) return new PlannedNeed(NeedKind.Monthly, amount, mode);
                if (c.GoalCadence == 2) return new PlannedNeed(NeedKind.Weekly, amount, mode);
            }
            return null;
        }

        /// <summary>A source target in the app's own words, with its amount and date: "a monthly amount of $600.00".</summary>
        private static string TargetWords(YnabCategory c)
        {
            var description = MapNeed(c) is { } need
                ? need.Kind switch
                {
                    NeedKind.Weekly => "a weekly amount",
                    NeedKind.Fortnightly => "a fortnightly amount",
                    NeedKind.Monthly => "a monthly amount",
                    _ => throw new InvalidOperationException($"The importer planned a need of kind {need.Kind}."),
                }
                : c.GoalType switch
                {
                    "TB" => "a balance to reach",
                    "TBD" => "a balance to reach by a date",
                    "MF" => "a monthly amount",
                    "NEED" => "an amount needed on a repeating schedule",
                    "DEBT" => "a debt repayment amount",
                    _ => "a savings aim",
                };
            var amountText = c.GoalTarget is long a ? " of " + CentsText.Format(a / 10) : "";
            var dateText = c.GoalTargetDate is string d ? " by " + d : "";
            return description + amountText + dateText;
        }

        // ---------------------------------------------------------------- transactions: what the source has

        private void IndexTransactions()
        {
            foreach (var p in Live(x.Payees, p => p.Deleted)) _payees[p.Id!] = p;
            var strays = new List<YnabTransaction>();
            foreach (var t in Live(x.Transactions, t => t.Deleted))
            {
                if (!_accts.ContainsKey(t.AccountId!))
                {
                    strays.Add(t);
                    continue;
                }
                _txById[t.Id!] = t;
                _txs.Add(t);
            }
            // They cannot land anywhere, and no account's completeness counts them: said once per run, with the accounts named.
            if (strays.Count > 0)
            {
                var accounts = strays.Select(t => t.AccountId!).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
                Item("row-account-not-in-export",
                    $"{strays.Count} transaction{(strays.Count == 1 ? "" : "s")} cannot be brought across: {(accounts.Count == 1 ? "its account is" : "their accounts are")} not in the export.",
                    string.Join(",", accounts));
            }
            foreach (var sub in Live(x.Subtransactions, t => t.Deleted).Where(t => _txById.ContainsKey(t.TransactionId!)))
            {
                _subById[sub.Id!] = sub;
                if (!_subsOf.TryGetValue(sub.TransactionId!, out var list)) _subsOf[sub.TransactionId!] = list = [];
                list.Add(sub);
            }
            _txs.Sort((a, b) => string.CompareOrdinal(a.Date, b.Date) is var byDate and not 0 ? byDate : string.CompareOrdinal(a.Id, b.Id));

            foreach (var group in _txs.Where(IsStartingBalanceCandidate).GroupBy(t => t.AccountId!))
                _startingBalances.Add(group.First().Id!);
        }

        /// <summary>A row whose payee the export does not have lands with no payee; it is listed when the row is written.</summary>
        private void NoteMissingPayees()
        {
            foreach (var want in _wantsByKey.Values.Distinct())
                if (_txById.TryGetValue(want.SourceId, out var t) && t.PayeeId is string p && !_payees.ContainsKey(p))
                    want.Notes.Add(new ReportItem("payee-not-in-export", $"{Describe(t)} names a payee that is not in the export, so it has no payee here.", t.Id));
        }

        private bool IsStartingBalanceCandidate(YnabTransaction t) =>
            t.TransferAccountId is null && !_subsOf.ContainsKey(t.Id!)
            && t.PayeeId is string p && _payees.TryGetValue(p, out var payee) && payee.Name == StartingBalancePayee && payee.TransferAccountId is null;

        private string? PayeeOf(string? payeeId) =>
            payeeId is not null && _payees.TryGetValue(payeeId, out var p) && p.TransferAccountId is null && !string.IsNullOrWhiteSpace(p.Name)
                ? Cut(p.Name, FieldLimits.Name, "payee name", p.Id)
                : null;

        private string MemoOf(string? memo, string sourceId) => Cut(memo ?? "", FieldLimits.Memo, "memo", sourceId);

        private static TransactionState StateNamed(string? cleared) => cleared switch
        {
            "cleared" => TransactionState.Cleared,
            "reconciled" => TransactionState.Reconciled,
            _ => TransactionState.Uncleared,
        };

        /// <summary>
        /// Not approved: Uncleared and waiting. Approved: the state of the same name, if it has a category or takes none
        /// (<see cref="TransactionRules.PlainRowTakesNoCategory"/>, which the caller folds into <paramref name="hasCategory"/>;
        /// nothing lands on a tracking account).
        /// </summary>
        private (TransactionState State, bool NeedsApproval, ReportItem? Note) StateFor(YnabTransaction t, bool hasCategory)
        {
            if (t.Approved != true) return (TransactionState.Uncleared, true, null);
            if (!hasCategory)
                return (TransactionState.Uncleared, true,
                    new ReportItem("approved-without-category", $"{Describe(t)} has no category, so it waits for one here, uncleared.", t.Id));
            return (StateNamed(t.Cleared), false, null);
        }

        private string Describe(YnabTransaction t) =>
            $"The transaction of {CentsText.Format(t.Amount!.Value / 10)} on {t.Date} in {_accts[t.AccountId!].Name}";

        private void BuildWants()
        {
            var handled = new HashSet<string>(StringComparer.Ordinal);
            foreach (var t in _txs)
            {
                if (!handled.Add(t.Id!)) continue;
                var a = _accts[t.AccountId!];
                if (_startingBalances.Contains(t.Id!)) AddStartingBalance(t, a);
                else if (t.TransferAccountId is not null)
                {
                    var (other, reason) = OtherSideOf(t);
                    if (other is null) AddPlainDegraded(t, reason!.Value.Code, reason.Value.Text);
                    else
                    {
                        handled.Add(other.Id!);
                        AddTransfer(t, other);
                    }
                }
                else if (_subsOf.ContainsKey(t.Id!)) AddSplit(t, a);
                else AddPlain(t, a);
            }
        }

        private (YnabTransaction? Other, (string Code, string Text)? Reason) OtherSideOf(YnabTransaction t)
        {
            var ttid = t.TransferTransactionId;
            if (ttid is not null && _subById.ContainsKey(ttid))
                return (null, ("split-line-other-side", "it is the other side of one line of a split, which cannot be a transfer here"));
            if (!_accts.ContainsKey(t.TransferAccountId!))
                return (null, ("transfer-account-not-in-export", "the other account of this transfer is not in the export"));
            if (ttid is null || !_txById.TryGetValue(ttid, out var o))
                return (null, ("transfer-other-side-missing", "the other side of this transfer is not in the export"));
            if (o.TransferTransactionId != t.Id || o.AccountId != t.TransferAccountId || o.TransferAccountId != t.AccountId
                || o.AccountId == t.AccountId || o.Amount != -t.Amount || o.Date != t.Date)
                return (null, ("transfer-sides-disagree", "the two sides of this transfer do not agree"));
            if (_subsOf.ContainsKey(t.Id!) || _subsOf.ContainsKey(o.Id!))
                return (null, ("split-transfer", "a transfer cannot be split here"));
            return (o, null);
        }

        private void NotLandedOnTracking(Acct a) => _trackingNotLanded[a.Src] = _trackingNotLanded.GetValueOrDefault(a.Src) + 1;

        private Want? DegradedFrom(YnabTransaction t, string code, string reason)
        {
            var a = _accts[t.AccountId!];
            if (a.IsTracking)
            {
                NotLandedOnTracking(a);
                return null;
            }
            var want = new Want
            {
                SourceId = t.Id!,
                A = a,
                ImportId = ImportIdPrefix + t.Id,
                Date = Date(t.Date, t.Id!),
                Amount = t.Amount!.Value / 10,
                Payee = PayeeOf(t.PayeeId),
                Memo = MemoOf(t.Memo, t.Id!),
                State = TransactionState.Uncleared,
                NeedsApproval = true,
            };
            want.Notes.Add(new ReportItem(code, $"{Describe(t)} was brought across as a plain row with no category, waiting for approval: {reason}.", t.Id));
            return want;
        }

        private void AddPlainDegraded(YnabTransaction t, string code, string reason)
        {
            if (DegradedFrom(t, code, reason) is { } want) AddWant(want);
        }

        private void AddWant(Want want)
        {
            _wants.Add(want);
            _wantsByKey[want.Key] = want;
        }

        private static string ShapeCode(ShapeRule rule) => "rule-" + rule.ToString();

        private static string ShapeWords(ShapeRefusal refusal) => refusal.Detail.TrimEnd('.').Replace("categoryId", "category", StringComparison.Ordinal).Replace("amountCents", "amount", StringComparison.Ordinal);

        private ShapeRefusal? Check(ShapeDraft draft) => TransactionShape.Check(draft, ShapeMode.Import, _shapeAccounts, _shapeCats);

        private void AddStartingBalance(YnabTransaction t, Acct a)
        {
            if (a.IsTracking)
            {
                NotLandedOnTracking(a);
                return;
            }
            var (state, needsApproval, note) = StateFor(t, hasCategory: true);
            var want = new Want
            {
                SourceId = t.Id!, A = a, ImportId = ImportIdPrefix + t.Id, Date = Date(t.Date, t.Id!), Amount = t.Amount!.Value / 10,
                Memo = MemoOf(t.Memo, t.Id!), State = state, NeedsApproval = needsApproval, StartingBalance = true,
            };
            if (note is not null) want.Notes.Add(note);
            AddWant(want);
        }

        private void AddPlain(YnabTransaction t, Acct a)
        {
            if (a.IsTracking)
            {
                NotLandedOnTracking(a);
                return;
            }
            var (cat, income) = MapCategory(t.CategoryId);
            // A plain row on a loan takes no category (PlainRowTakesNoCategory), so it lands as the source has it, with no note.
            var hasCategory = TransactionRules.PlainRowTakesNoCategory(a.Group) || TransactionRules.HasCategory(CatId(cat), income, false, false);
            var (state, needsApproval, note) = StateFor(t, hasCategory);
            var amount = t.Amount!.Value / 10;
            var refusal = Check(new ShapeDraft(a.Mem, null, amount, cat is null ? null : MemOf(cat), income, state, null) { OtherLeg = OtherLeg.None });
            if (refusal is not null)
            {
                AddPlainDegraded(t, ShapeCode(refusal.Rule), ShapeWords(refusal));
                return;
            }
            var want = new Want
            {
                SourceId = t.Id!, A = a, ImportId = ImportIdPrefix + t.Id, Date = Date(t.Date, t.Id!), Amount = amount, Payee = PayeeOf(t.PayeeId),
                Cat = cat, Income = income, Memo = MemoOf(t.Memo, t.Id!), State = state, NeedsApproval = needsApproval,
            };
            if (note is not null) want.Notes.Add(note);
            AddWant(want);
        }

        private void AddSplit(YnabTransaction t, Acct a)
        {
            if (a.IsTracking)
            {
                NotLandedOnTracking(a);
                return;
            }
            var subs = _subsOf[t.Id!];
            if (subs.Any(sub => sub.TransferAccountId is not null))
            {
                AddPlainDegraded(t, "split-transfer-line", "one of its split lines is a transfer, which a split cannot hold here");
                return;
            }
            var lines = new List<PlannedLine>();
            foreach (var sub in subs)
            {
                var (cat, income) = MapCategory(sub.CategoryId);
                if (income)
                {
                    AddPlainDegraded(t, "split-income-line", "one of its split lines is income, which a split cannot hold here");
                    return;
                }
                lines.Add(new PlannedLine(cat, sub.Amount!.Value / 10, MemoOf(sub.Memo, sub.Id!)));
            }
            var (state, needsApproval, note) = StateFor(t, hasCategory: true);
            var amount = t.Amount!.Value / 10;
            var draftLines = lines.Select(l => new SplitInput(l.Category is null ? null : MemOf(l.Category), l.AmountCents, l.Memo)).ToList();
            if (Check(new ShapeDraft(a.Mem, null, amount, null, false, state, draftLines) { OtherLeg = OtherLeg.None }) is { } refusal)
            {
                AddPlainDegraded(t, ShapeCode(refusal.Rule), ShapeWords(refusal));
                return;
            }
            var want = new Want
            {
                SourceId = t.Id!, A = a, ImportId = ImportIdPrefix + t.Id, Date = Date(t.Date, t.Id!), Amount = amount, Payee = PayeeOf(t.PayeeId),
                Memo = MemoOf(t.Memo, t.Id!), State = state, NeedsApproval = needsApproval, Lines = lines,
            };
            if (note is not null) want.Notes.Add(note);
            AddWant(want);
        }

        private void AddTransfer(YnabTransaction t, YnabTransaction o)
        {
            var at = _accts[t.AccountId!];
            var ao = _accts[o.AccountId!];
            if (at.IsTracking && ao.IsTracking)
            {
                NotLandedOnTracking(at);
                NotLandedOnTracking(ao);
                return;
            }

            // The category of a transfer sits on the side that carries a budget effect, when one does.
            var categoryId = TransactionRules.LegCarriesBudgetEffect(at.Group, ao.Group) ? t.CategoryId ?? o.CategoryId
                : TransactionRules.LegCarriesBudgetEffect(ao.Group, at.Group) ? o.CategoryId ?? t.CategoryId
                : t.CategoryId ?? o.CategoryId;
            var (cat, income) = MapCategory(categoryId);
            var catMem = cat is null ? (Guid?)null : MemOf(cat);
            var withoutEffect = TransactionRules.IsTransferWithoutBudgetEffect(at.Group, ao.Group);
            var hasCategory = TransactionRules.HasCategory(catMem, income, false, withoutEffect);
            var (stateT, approvalT, noteT) = StateFor(t, hasCategory);
            var (stateO, approvalO, noteO) = StateFor(o, hasCategory);
            var amount = t.Amount!.Value / 10;

            // Each side is checked on its own state, as the importer's write checks it.
            var refusal = Check(new ShapeDraft(at.Mem, ao.Mem, amount, catMem, income, stateT, null) { OtherLeg = OtherLeg.JudgedOnItsOwn })
                ?? Check(new ShapeDraft(ao.Mem, at.Mem, -amount, catMem, income, stateO, null) { OtherLeg = OtherLeg.JudgedOnItsOwn });
            if (refusal is not null)
            {
                AddPlainDegraded(t, ShapeCode(refusal.Rule), ShapeWords(refusal));
                AddPlainDegraded(o, ShapeCode(refusal.Rule), ShapeWords(refusal));
                return;
            }

            var date = Date(t.Date, t.Id!);
            var wt = new Want
            {
                SourceId = t.Id!, A = at, ImportId = ImportIdPrefix + t.Id, Date = date, Amount = amount, Cat = cat, Income = income,
                Memo = MemoOf(t.Memo, t.Id!), State = stateT, NeedsApproval = approvalT,
            };
            var wo = new Want
            {
                SourceId = o.Id!, A = ao, ImportId = ImportIdPrefix + o.Id, Date = date, Amount = -amount, Cat = cat, Income = income,
                Memo = MemoOf(o.Memo, o.Id!), State = stateO, NeedsApproval = approvalO,
            };
            if (noteT is not null) wt.Notes.Add(noteT);
            if (noteO is not null) wt.Notes.Add(noteO);
            wt.Other = wo;
            wo.Other = wt;
            AddWant(wt);
            _wantsByKey[wo.Key] = wo;
        }

        // ---------------------------------------------------------------- transactions: what to write

        /// <summary>
        /// A source payee name as the plan names it (SPEC 4.12): the payee here that answers to it, by id, or a new payee
        /// with that name. Only the names in the snapshot are read, so the plan hash changes if they do.
        /// </summary>
        private PayeeRef? PayeeRefOf(string? name) =>
            name is null ? null
            // A stored key from before cleaning (Payee.LegacyKey) is found by the same source text, so a re-run makes no twin.
            : Payee.LookupKeys(name).Select(k => _payeeByName.TryGetValue(k, out var found) ? found : (Guid?)null).FirstOrDefault(f => f is not null) is Guid id ? PayeeRef.Existing(id)
            : PayeeRef.New(name);

        private PlannedRow PlainRow(Want w) => new(
            w.SourceId, w.A.Ref, w.ImportId, w.Date, w.Amount, PayeeRefOf(w.Payee), w.Cat, w.Income, w.Memo, w.State, w.NeedsApproval,
            w.Lines, null, w.StartingBalance);

        private static PlannedRow TransferRow(Want main)
        {
            var o = main.Other!;
            return new PlannedRow(main.SourceId, main.A.Ref, main.ImportId, main.Date, main.Amount, null, main.Cat, main.Income, main.Memo,
                main.State, main.NeedsApproval, null, new PlannedSide(o.A.Ref, o.ImportId, o.State, o.NeedsApproval, o.Memo), false);
        }

        private Want? DegradeSide(Want side, string code, string reason)
        {
            var t = _txById[side.SourceId];
            return DegradedFrom(t, code, reason);
        }

        private void Land(Want w)
        {
            w.Done = true;
            if (w.Other is not null)
            {
                w.Other.Done = true;
                LandTransfer(w);
            }
            else LandPlain(w);
        }

        private Transaction? HereFor(Want w) => w.A.Here is null ? null : _hereByKey.GetValueOrDefault(w.Key);

        private bool Tombstoned(Want w) => w.A.Here is not null && _tombs.Contains(w.Key);

        private void Create(PlannedRow row, Want w)
        {
            _plan.Creates.Add(new RowCreate(row));
            _plan.Items.AddRange(w.Notes);
            if (w.Other is not null) _plan.Items.AddRange(w.Other.Notes);
        }

        private void Update(Transaction row, PlannedRow planned, PlannedRow? former, bool releases, List<HeldRow> held, Want w)
        {
            _plan.Updates.Add(new RowUpdate(row.Id, planned, former, releases, held));
            _plan.Items.AddRange(w.Notes);
            if (w.Other is not null) _plan.Items.AddRange(w.Other.Notes);
        }

        /// <param name="code">A code of its own for a reason that is not a change here; such a row is not counted as changed here.</param>
        private void LeaveAlone(Transaction row, Acct a, IReadOnlyCollection<string> differs, string? because = null, string? code = null)
        {
            _plan.RowsLeftAlone++;
            var reconciled = IsReconciled(row);
            var causes = CausesOf(a);
            if (code is null && reconciled) causes.ReconciledHere++;
            else if (code is null) causes.EditedHere++;
            var why = because ?? (reconciled ? "it is reconciled here" : "it was changed here");
            var what = differs.Count == 0 ? "" : $" YNAB differs in: {string.Join(", ", differs)}.";
            _plan.Items.Add(new ReportItem(code ?? (reconciled && because is null ? "left-reconciled-here" : "left-edited-here"),
                $"The transaction of {CentsText.Format(row.AmountCents)} on {row.Date:yyyy-MM-dd} in {a.Name} was left as it is: {why}.{what}",
                row.ImportId?[ImportIdPrefix.Length..]));
        }

        private void SkipClosed(Want w)
        {
            CausesOf(w.A).SkippedClosed++;
            _plan.Items.Add(new ReportItem("skipped-account-closed-here",
                $"The transaction of {CentsText.Format(w.Amount)} on {w.Date:yyyy-MM-dd} in {w.A.Name} was skipped: the account is closed here.", w.SourceId));
        }

        private void Claim(Transaction? row)
        {
            if (row is null) return;
            _claimed.Add(row.Id);
            if (PairOf(row) is { } pair) _claimed.Add(pair.Id);
        }

        private void LandPlain(Want w)
        {
            if (w.A.Here is null)
            {
                Create(PlainRow(w), w);
                return;
            }
            if (Tombstoned(w))
            {
                CausesOf(w.A).DeletedHere++;
                return;
            }
            var ex = HereFor(w);
            if (w.A.ClosedHere)
            {
                Claim(ex);
                if (ex is not null && ex.TransferPairId is null && DiffPlain(ex, w) is var diff
                    && (diff.Count == 0 || LeftWaitingByAnOlderRule(ex, w, diff))) return;
                SkipClosed(w);
                return;
            }
            if (ex is null)
            {
                Create(PlainRow(w), w);
                return;
            }
            Claim(ex);
            if (ex.IsStartingBalance != w.StartingBalance || ex.IsBalancing)
            {
                LeaveAlone(ex, w.A, [], "it cannot become or stop being a starting balance");
                return;
            }

            if (ex.TransferPairId is null)
            {
                var diff = DiffPlain(ex, w);
                if (diff.Count == 0) return;
                if (IsReconciled(ex) || !Untouched(ex))
                {
                    LeaveAlone(ex, w.A, diff);
                    return;
                }
                Update(ex, PlainRow(w), null, false, Held(ex), w);
                return;
            }

            // A transfer here that the source now has as a plain row: the link goes, and the former other leg is written as
            // the source has it, or removed if the source no longer has it. Whether the export justifies it is the one rule's.
            var former = PairOf(ex);
            if (former?.ImportId is null)
            {
                LeaveAlone(ex, w.A, ["transfer"], "it is a transfer here that the import cannot undo");
                return;
            }
            var formerWant = _wantsByKey.GetValueOrDefault(KeyOf(AccountRef.Existing(former.AccountId), former.ImportId));
            if (formerWant is not null && (formerWant.IsTransfer || formerWant.Done))
            {
                LeaveAlone(ex, w.A, ["transfer"], "its other side is now part of another transfer");
                return;
            }
            var (refused, of) = PlanUnlink(ex, former, w, formerWant);
            switch (refused)
            {
                case Refusal.None:
                    return;
                case Refusal.DoesNotAddUp:
                    LeaveAlone(ex, w.A, ["transfer"], $"it is a transfer, and {of!.Name}'s transactions in YNAB do not add up to its balance there", "left-account-does-not-add-up");
                    return;
                case Refusal.Reconciled or Refusal.Edited:
                    LeaveAlone(ex, w.A, ["transfer"]);
                    return;
                default:
                    LeaveAlone(ex, w.A, ["transfer"], "it is a transfer here that the import cannot undo");
                    return;
            }
        }

        /// <summary>
        /// A plain row on an account closed here that is Uncleared and waiting for approval, with no category or income, on an
        /// account whose plain rows take none (<see cref="TransactionRules.PlainRowTakesNoCategory"/>), whose source row is approved and
        /// which differs from it only in its state and approval. That is the shape an import before 1 December 2026 left plain
        /// loan rows in, though this cannot tell how the row came to be so. Nothing is written to a closed account, so such a
        /// row is neither written nor listed: listing it would repeat on every run.
        /// </summary>
        private static bool LeftWaitingByAnOlderRule(Transaction ex, Want w, List<string> diff) =>
            diff.All(d => d is "state" or "approval")
            && ex is { State: TransactionState.Uncleared, NeedsApproval: true, CategoryId: null, IsIncome: false }
            && !w.NeedsApproval
            && TransactionRules.PlainRowTakesNoCategory(w.A.Group);

        /// <summary>Why the export does not justify removing or unlinking a row here; <see cref="None"/> when it does.</summary>
        private enum Refusal { None, RowAccountNotInExport, PairAccountNotInExport, ClosedHere, DoesNotAddUp, Reconciled, Edited }

        /// <summary>
        /// The one rule for every path that removes or unlinks a row here because the source lacks it or no longer has it as
        /// it is here (SPEC 4.11): the row's account, and its transfer pair's account, are in the export, not closed here and
        /// add up in this export (an export in which an account does not add up may simply have lost rows); and the row and
        /// its pair are untouched here and not reconciled. Returns the first refusal and the account it is about.
        /// </summary>
        private (Refusal Why, Acct? Of) MayRemove(Transaction row, Transaction? pair)
        {
            var a = _accts.Values.FirstOrDefault(x => x.Here?.Id == row.AccountId);
            if (a is null) return (Refusal.RowAccountNotInExport, null);
            var p = pair is null ? null : _accts.Values.FirstOrDefault(x => x.Here?.Id == pair.AccountId);
            if (pair is not null && p is null) return (Refusal.PairAccountNotInExport, a);
            if (a.ClosedHere) return (Refusal.ClosedHere, a);
            if (p?.ClosedHere == true) return (Refusal.ClosedHere, p);
            if (!a.AddsUp) return (Refusal.DoesNotAddUp, a);
            if (p is { AddsUp: false }) return (Refusal.DoesNotAddUp, p);
            var rows = new[] { row, pair }.OfType<Transaction>().ToList();
            if (rows.Any(IsReconciled)) return (Refusal.Reconciled, a);
            if (rows.Any(r => !Untouched(r))) return (Refusal.Edited, a);
            return (Refusal.None, a);
        }

        /// <summary>The only place a delete is planned: a row (and its transfer pair) the source no longer has, if the rule allows.</summary>
        private (Refusal Why, Acct? Of) PlanDelete(Transaction row, Transaction? pair)
        {
            var verdict = MayRemove(row, pair);
            if (verdict.Why == Refusal.None) _plan.Deletes.Add(new RowDelete(row.Id, row.ImportId!, Held(row, pair)));
            return verdict;
        }

        /// <summary>
        /// The only place a transfer here is unlinked: the row written as the source's plain row, and its former other leg
        /// written as the source has it or, when the source no longer has it, removed; if the rule allows.
        /// </summary>
        private (Refusal Why, Acct? Of) PlanUnlink(Transaction ex, Transaction former, Want w, Want? formerWant)
        {
            var verdict = MayRemove(ex, former);
            if (verdict.Why != Refusal.None) return verdict;
            PlannedRow? formerRow = null;
            if (formerWant is not null)
            {
                formerWant.Done = true;
                formerRow = PlainRow(formerWant);
                _plan.Items.AddRange(formerWant.Notes);
            }
            Update(ex, PlainRow(w), formerRow, true, Held(ex, former), w);
            return verdict;
        }

        private void LandTransfer(Want w)
        {
            var o = w.Other!;
            var ex0 = HereFor(w);
            var ex1 = HereFor(o);
            // Paired by the one rule (TransferLegs.PartnerOf, over the snapshot's rows): rows that share a pair id without mirroring
            // each other are lone legs, never this pair, so they fall to CannotBeLeg below and land as plain rows with a note.
            var paired = ex0 is not null && ex1 is not null && ex0.TransferPairId is Guid pair
                && ReferenceEquals(TransferLegs.PartnerOf(ex0, _byPair[pair]), ex1);

            if (w.A.ClosedHere || o.A.ClosedHere)
            {
                Claim(ex0);
                Claim(ex1);
                if (paired && DiffPair(ex0!, ex1!, w).Count == 0) return;
                foreach (var side in new[] { w, o })
                {
                    if (side.A.ClosedHere) SkipClosed(side);
                    else if (!side.A.IsTracking && DegradeSide(side, "other-side-account-closed-here", "the other account of this transfer is closed here") is { } plain)
                    {
                        _wantsByKey[plain.Key] = plain;
                        plain.Done = true;
                        LandPlain(plain);
                    }
                }
                return;
            }

            if (Tombstoned(w) || Tombstoned(o))
            {
                Claim(ex0);
                Claim(ex1);
                foreach (var side in new[] { w, o }.Where(side => !side.A.IsTracking)) CausesOf(side.A).PairsNotCreated++;
                return;
            }

            if (ex0 is null && ex1 is null)
            {
                Create(TransferRow(w), w);
                return;
            }

            if (paired)
            {
                Claim(ex0);
                var diff = DiffPair(ex0!, ex1!, w);
                if (diff.Count == 0) return;
                if (IsReconciled(ex0!) || IsReconciled(ex1!) || !Untouched(ex0!) || !Untouched(ex1!))
                {
                    LeaveAlone(IsReconciled(ex1!) && !IsReconciled(ex0!) ? ex1! : ex0!, IsReconciled(ex1!) && !IsReconciled(ex0!) ? o.A : w.A, diff);
                    return;
                }
                Update(ex0!, TransferRow(w), null, false, Held(ex0, ex1), w);
                return;
            }

            // One or both sides exist as rows that are not this pair. A side already in another transfer, or a system row,
            // cannot become a leg: both sides land as plain rows instead.
            static bool CannotBeLeg(Transaction? r) => r is not null && (r.TransferPairId is not null || r.IsStartingBalance || r.IsBalancing);
            if (CannotBeLeg(ex0) || CannotBeLeg(ex1))
            {
                foreach (var side in new[] { w, o })
                {
                    if (DegradeSide(side, "other-side-in-another-transfer", "one side of this transfer is already part of another transfer here") is { } plain)
                    {
                        _wantsByKey[plain.Key] = plain;
                        plain.Done = true;
                        LandPlain(plain);
                    }
                }
                return;
            }

            var main = ex0 is not null ? w : o;
            var exMain = ex0 ?? ex1!;
            var exOther = ex0 is not null ? ex1 : null;
            Claim(exMain);
            Claim(exOther);
            if (IsReconciled(exMain) || !Untouched(exMain) || (exOther is not null && (IsReconciled(exOther) || !Untouched(exOther))))
            {
                var stuck = IsReconciled(exMain) || !Untouched(exMain) ? exMain : exOther!;
                LeaveAlone(stuck, ReferenceEquals(stuck, exMain) ? main.A : main.Other!.A, ["transfer"]);
                return;
            }
            Update(exMain, TransferRow(main), null, false, Held(exMain, exOther), w);
        }

        private Guid? CatId(CategoryRef? r) => r is null ? null : MemOf(r);

        private List<string> DiffPlain(Transaction ex, Want w)
        {
            var diff = new List<string>();
            if (ex.Date != w.Date) diff.Add("date");
            if (ex.AmountCents != w.Amount) diff.Add("amount");
            // A new payee is never the row's payee; an existing one is compared by id, so a rename or merge is no difference.
            if (PayeeRefOf(w.Payee) is var payee && (payee is null ? ex.PayeeId is not null : payee.Id is null || payee.Id != ex.PayeeId)) diff.Add("payee");
            if (ex.CategoryId != CatId(w.Cat)) diff.Add("category");
            if (ex.IsIncome != w.Income) diff.Add("income");
            if (ex.Memo != w.Memo) diff.Add("memo");
            if (!SameState(ex, w)) diff.Add("state");
            if (ex.NeedsApproval != w.NeedsApproval) diff.Add("approval");
            if (ex.TransferAccountId is not null) diff.Add("transfer");
            if (!SameLines(LinesOf(ex), w.Lines)) diff.Add("split lines");
            return diff;
        }

        /// <summary>
        /// A row reconciled here that the source has as cleared (or reconciled) agrees with it: reconciling here is not a
        /// difference in the source, so it is neither written nor listed for that alone.
        /// </summary>
        private static bool SameState(Transaction ex, Want w) =>
            ex.State == w.State || (ex.State == TransactionState.Reconciled && w.State == TransactionState.Cleared);

        private bool SameLines(List<Transaction> here, List<PlannedLine>? wanted)
        {
            static string Key(Guid? c, long a, string m) => $"{c}|{a}|{m}";
            var a = here.Select(l => Key(l.CategoryId, l.AmountCents, l.Memo)).Order(StringComparer.Ordinal);
            var b = (wanted ?? []).Select(l => Key(CatId(l.Category), l.AmountCents, l.Memo)).Order(StringComparer.Ordinal);
            return a.SequenceEqual(b);
        }

        /// <summary>What differs between a pair here and the source's pair, leg by leg.</summary>
        private List<string> DiffPair(Transaction ex0, Transaction ex1, Want w0)
        {
            var diff = new List<string>();
            foreach (var (ex, w) in new[] { (ex0, w0), (ex1, w0.Other!) })
            {
                var carries = TransactionRules.LegCarriesBudgetEffect(w.A.Group, w.Other!.A.Group);
                void Add(string field)
                {
                    if (!diff.Contains(field)) diff.Add(field);
                }
                if (ex.Date != w.Date) Add("date");
                if (ex.AmountCents != w.Amount) Add("amount");
                if (ex.CategoryId != (carries ? CatId(w.Cat) : null)) Add("category");
                if (ex.IsIncome != (carries && w.Income)) Add("income");
                if (ex.Memo != w.Memo) Add("memo");
                if (!SameState(ex, w)) Add("state");
                if (ex.NeedsApproval != w.NeedsApproval) Add("approval");
                if (ex.TransferAccountId != w.Other.A.Mem || ex.PayeeId is not null) Add("transfer");
                if (_linesOf[ex.Id].Any()) Add("split lines");
            }
            return diff;
        }

        /// <summary>
        /// Rows here the source no longer has: deleted only if untouched and not reconciled, their account is in the export,
        /// not closed here and adds up in the export (and so does a transfer's other account), and the export has at least one
        /// transaction. No tombstone. An export in which an account does not add up may have lost rows, so nothing in that
        /// account is deleted on its strength.
        /// </summary>
        private void PlanGone()
        {
            if (_txs.Count == 0) return;
            var exportAccounts = _accts.Values.Where(a => a.Here is not null).ToDictionary(a => a.Here!.Id);
            foreach (var row in _hereByKey.Values.OrderBy(r => r.Id))
            {
                if (_claimed.Contains(row.Id) || !row.ImportId!.StartsWith(ImportIdPrefix, StringComparison.Ordinal)) continue;
                if (!exportAccounts.TryGetValue(row.AccountId, out var a)) continue;
                if (_wantsByKey.ContainsKey(KeyOf(AccountRef.Existing(row.AccountId), row.ImportId))) continue;

                var pair = PairOf(row);
                if (pair is not null)
                {
                    if (_claimed.Contains(pair.Id)) continue;
                    if (pair.ImportId is string pid && _wantsByKey.ContainsKey(KeyOf(AccountRef.Existing(pair.AccountId), pid))) continue;
                }
                _claimed.Add(row.Id);
                if (pair is not null) _claimed.Add(pair.Id);

                // Whether the export justifies the delete is the one rule's; every refusal keeps the row (both legs) and says why.
                var (refused, of) = PlanDelete(row, pair);
                if (refused is Refusal.None or Refusal.RowAccountNotInExport) continue;
                _plan.RowsLeftAlone++;
                var (code, why) = refused switch
                {
                    Refusal.PairAccountNotInExport => ("gone-other-side-not-in-export", "its other account is not in the export"),
                    Refusal.ClosedHere => ("gone-account-closed-here", "the account is closed here"),
                    Refusal.DoesNotAddUp => ("gone-account-does-not-add-up", $"{of!.Name}'s transactions in YNAB do not add up to its balance there"),
                    Refusal.Reconciled => ("gone-reconciled-here", "it is reconciled here"),
                    _ => ("gone-edited-here", "it is changed here"),
                };
                Item(code, $"The {(refused == Refusal.PairAccountNotInExport ? "transfer" : "transaction")} of {CentsText.Format(row.AmountCents)} on "
                    + $"{row.Date:yyyy-MM-dd} in {a.Name} is no longer in YNAB. It was kept because {why}.", row.ImportId[ImportIdPrefix.Length..]);
            }
        }

        /// <summary>
        /// A self-flagged category treated as uncategorised is said on the first import, and on a later run only when a row
        /// it names is written, so an unchanged re-run lists nothing.
        /// </summary>
        private void ListTreatedAsUncategorised()
        {
            if (_treatedAsUncategorised.Count == 0) return;
            // Every planned row's import id carries the prefix today; the filter keeps a row from elsewhere from ever breaking this.
            var written = WrittenRows().SelectMany(r => new[] { r.ImportId, r.Transfer?.ImportId }).OfType<string>()
                .Where(id => id.StartsWith(ImportIdPrefix, StringComparison.Ordinal))
                .Select(id => id[ImportIdPrefix.Length..]).ToHashSet(StringComparer.Ordinal);
            foreach (var (c, g) in _treatedAsUncategorised)
            {
                var used = _txs.Any(t => written.Contains(t.Id!)
                    && (t.CategoryId == c.Id || (_subsOf.TryGetValue(t.Id!, out var subs) && subs.Any(sub => sub.CategoryId == c.Id))));
                if (!_first && !used) continue;
                var where = g is null ? "" : $", in the group {g.Name},";
                // Its allocations have nowhere to go, so Unallocated here ends higher than in YNAB by their total: say it.
                var allocated = Live(x.Months, m => m.Deleted).SelectMany(m => Live(m.Categories, k => k.Deleted))
                    .Where(k => k.Id == c.Id).Sum(k => (k.Budgeted ?? 0) / 10);
                var dropped = allocated == 0 ? "" : $" Its allocations, {CentsText.Format(allocated)} in all, were not brought across.";
                Item("category-treated-as-uncategorised",
                    $"YNAB marks {c.Name?.Trim()}{where} as one of its own categories. It was treated as uncategorised: its transactions wait here to be given a category.{dropped}",
                    c.Id);
            }
        }

        private IEnumerable<PlannedRow> WrittenRows()
        {
            foreach (var c in _plan.Creates) yield return c.Row;
            foreach (var u in _plan.Updates)
            {
                yield return u.Row;
                if (u.FormerOtherSide is { } f) yield return f;
            }
        }

        // ---------------------------------------------------------------- allocations

        private void PlanAllocations()
        {
            if (!_first && !o.ReplaceAllocations) return;

            // Two source categories can be one category here (both match a card by name, or both are already one category):
            // their allocations are added together, month by month, never one written over the other.
            var wanted = new Dictionary<(int Month, string Key), (CategoryRef Ref, long Cents)>();
            var sources = new Dictionary<(int Month, string Key), SortedSet<string>>();
            foreach (var m in Live(x.Months, m => m.Deleted))
            {
                var month = YearMonth.From(Date(m.Month, "a month")).Key;
                foreach (var c in Live(m.Categories, c => c.Deleted))
                {
                    if (!_catMap.TryGetValue(c.Id!, out var map) || map.Kind != MapKind.Category) continue;
                    var cents = c.Budgeted is long b ? b / 10 : 0;
                    if (cents == 0) continue;
                    if (map.Ref!.Id is Guid id && !_b.IsLeaf(id))
                    {
                        Item("allocation-on-category-with-items",
                            $"An allocation of {CentsText.Format(cents)} in {YearMonth.FromKey(month)} was not brought across: its category holds line items here.", c.Id);
                        continue;
                    }
                    var key = (month, map.Ref.Key);
                    // Each part is within the bound (checked with the export), so the running sum cannot overflow; the bound is
                    // held to the final sum below.
                    wanted[key] = (map.Ref, (wanted.TryGetValue(key, out var so) ? so.Cents : 0) + cents);
                    if (!sources.TryGetValue(key, out var set)) sources[key] = set = new SortedSet<string>(StringComparer.Ordinal);
                    set.Add(c.Id!);
                }
            }
            foreach (var ((month, _), (r, cents)) in wanted.OrderBy(w => w.Key.Month).ThenBy(w => w.Key.Key, StringComparer.Ordinal))
                if (cents > MaxCents || cents < -MaxCents)
                    Stop($"The import was stopped: the allocations for {TargetName(r)} in {YearMonth.FromKey(month)} add up to more than the largest amount the app can hold.");

            // Parts that add up to zero are no allocation: every writer removes a zero row (imports before December 2026 stored
            // some; the budget calculation ignores them). None is written; on a re-run the loop
            // below removes one stored here for that month and category (a first import's budget is empty, so holds none).
            foreach (var zero in wanted.Where(w => w.Value.Cents == 0).Select(w => w.Key).ToList()) wanted.Remove(zero);

            if (!_first)
            {
                var mapped = _catMap.Values.Where(m => m.Kind == MapKind.Category && m.Ref!.Id is not null).Select(m => m.Ref!.Id!.Value).ToHashSet();
                foreach (var here in _b.Allocations.Where(a => mapped.Contains(a.CategoryId)).OrderBy(a => a.Id))
                {
                    var key = (here.Month, CategoryRef.Existing(here.CategoryId).Key);
                    if (wanted.TryGetValue(key, out var want))
                    {
                        if (want.Cents == here.AmountCents) wanted.Remove(key);
                    }
                    else _plan.AllocationRemovals.Add(new AllocationRemoval(here.Id, here.Month, here.CategoryId));
                }
            }
            foreach (var ((month, _), (r, cents)) in wanted.OrderBy(w => w.Key.Month).ThenBy(w => w.Key.Key, StringComparer.Ordinal))
                _plan.AllocationSets.Add(new PlannedAllocation(month, r, cents));

            // Listed once per category here, by the run that writes a combined allocation; an unchanged re-run writes none.
            var combined = wanted.Keys.Where(k => sources[k].Count > 1)
                .GroupBy(k => k.Key, StringComparer.Ordinal)
                .OrderBy(g => g.Key, StringComparer.Ordinal);
            foreach (var target in combined)
            {
                var ids = target.SelectMany(k => sources[k]).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
                var names = ids.Select(SourceCategoryWords).ToList();
                var list = names.Count == 2 ? $"{names[0]} and {names[1]}" : string.Join(", ", names[..^1]) + " and " + names[^1];
                Item("allocation-categories-combined",
                    $"The allocations of {list} were added together, month by month: {(names.Count == 2 ? "both" : "all")} are {TargetName(wanted[target.First()].Ref)} here.",
                    string.Join(",", ids));
            }
        }

        /// <summary>A source category in plain words: its name and its group.</summary>
        private string SourceCategoryWords(string id)
        {
            var c = Live(x.Categories, c => c.Deleted).FirstOrDefault(c => c.Id == id);
            if (c is null) return "a category the export does not list";
            var g = Live(x.CategoryGroups, g => g.Deleted).FirstOrDefault(g => g.Id == c.CategoryGroupId);
            return g is null ? $"{c.Name} in no group the export lists" : $"{c.Name} in the group {g.Name}";
        }

        /// <summary>The name of a category here, or of one the plan creates.</summary>
        private string TargetName(CategoryRef r) =>
            r.Id is Guid id ? _b.Categories.First(c => c.Id == id).Name
            : r.SourceId is string src ? _newCats[src].Name
            : _accts[r.PaymentOfAccount!].Name;

        // ---------------------------------------------------------------- listed only

        private void ListTrackingActivity()
        {
            // Listed when the account is created; on a re-run its rows are still not brought across, and nothing new is said.
            foreach (var (src, count) in _trackingNotLanded.Where(p => _accts[p.Key].Here is null).OrderBy(p => p.Key, StringComparer.Ordinal))
                Item("tracking-activity-not-landed",
                    $"{count} transaction{(count == 1 ? "" : "s")} in {_accts[src].Name} were not brought across: a tracking account holds valuations, and its balance comes across as one.",
                    src);
        }

        private static string FrequencyWords(string? frequency) => frequency switch
        {
            "never" => "once",
            "daily" => "every day",
            "weekly" => "every week",
            "everyOtherWeek" => "every fortnight",
            "twiceAMonth" => "twice a month",
            "every4Weeks" => "every four weeks",
            "monthly" => "every month",
            "everyOtherMonth" => "every second month",
            "every3Months" => "every three months",
            "every4Months" => "every four months",
            "twiceAYear" => "twice a year",
            "yearly" => "every year",
            "everyOtherYear" => "every second year",
            _ => "on a repeating schedule",
        };

        private void ListScheduled()
        {
            foreach (var t in Live(x.ScheduledTransactions, t => t.Deleted).OrderBy(t => t.Id, StringComparer.Ordinal))
            {
                // Shown, not written: shortened for display and never listed as cut.
                var payeeName = t.PayeeId is string pid && _payees.TryGetValue(pid, out var p) && p.TransferAccountId is null && !string.IsNullOrWhiteSpace(p.Name)
                    ? Shorten(p.Name, FieldLimits.Name)
                    : null;
                var payee = payeeName ?? (string.IsNullOrWhiteSpace(t.Memo) ? "A repeating transaction" : Shorten(t.Memo!, FieldLimits.Memo));
                var amount = t.Amount is long a ? CentsText.Format(a / 10) : "an amount";
                var next = t.DateNext is string d ? $", next on {d}" : "";
                Item("possible-bill-or-pay", $"{payee}: {amount} {FrequencyWords(t.Frequency)}{next}. It was not brought across; add it as a need by a date or a pay if you want.", t.Id);
            }
        }

        private static string Shorten(string value, int max)
        {
            var trimmed = value.Trim();
            return trimmed.Length <= max ? trimmed : trimmed[..max].TrimEnd() + "…";
        }

        private void Item(string code, string text, string? sourceId) => _plan.Items.Add(new ReportItem(code, text, sourceId));

        private string Cut(string value, int max, string what, string? sourceId)
        {
            var trimmed = value.Trim();
            if (trimmed.Length <= max) return trimmed;
            Item(what == "memo" ? "memo-cut" : "name-cut",
                $"{(what == "memo" ? "A memo" : "The " + what + " " + trimmed[..Math.Min(40, trimmed.Length)] + "…")} was longer than {max} characters and was cut short.",
                sourceId);
            return trimmed[..max].TrimEnd();
        }

        // ---------------------------------------------------------------- the budget with the plan applied, in memory

        private void Project()
        {
            var removed = _plan.Updates.SelectMany(u => u.Held).Concat(_plan.Deletes.SelectMany(d => d.Held)).Select(h => h.Id).ToHashSet();
            var rows = _b.Transactions.Where(t => !removed.Contains(t.Id)).ToList();
            foreach (var row in WrittenRows()) rows.AddRange(Rows(row));

            var accounts = _b.Accounts.ToList();
            var categories = _b.Categories.ToList();
            foreach (var a in _plan.Accounts)
            {
                var acct = _accts[a.SourceId];
                var pay = acct.PaymentRef is null ? (Guid?)null : MemOf(acct.PaymentRef);
                accounts.Add(new Account { Id = acct.Mem, Name = a.Name, Group = a.Group, PaymentCategoryId = pay });
                if (pay is Guid p)
                    categories.Add(new Category { Id = p, Name = a.Name, Kind = PaymentCategories.KindFor(a.Group)!.Value });
            }
            foreach (var c in _plan.Categories)
                categories.Add(new Category { Id = MemOf(CategoryRef.New(c.SourceId)), Name = c.Name, Kind = CategoryKind.Normal });

            var allocations = _b.Allocations.Where(a => !_plan.AllocationRemovals.Any(r => r.AllocationId == a.Id)).ToList();
            foreach (var set in _plan.AllocationSets)
            {
                var id = MemOf(set.Category);
                allocations.RemoveAll(a => a.Month == set.Month && a.CategoryId == id);
                allocations.Add(new Allocation { Month = set.Month, CategoryId = id, AmountCents = set.AmountCents });
            }

            var projected = new BudgetSnapshot
            {
                Today = _b.Today,
                Weekday = _b.Weekday,
                Accounts = accounts,
                Groups = _b.Groups,
                Categories = categories,
                Allocations = allocations,
                Transactions = rows,
                NeedRows = _b.NeedRows,
                ScheduledItems = _b.ScheduledItems,
            };

            // Balances: every account that is not tracking, here after the plan against the source's balance.
            // On a first import every amount lands, so an account holds exactly what its source transactions add up to.
            var heres = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (var a in _accts.Values.Where(a => !a.IsTracking).OrderBy(a => a.Name, StringComparer.Ordinal))
            {
                var here = heres[a.Src] = rows.Where(t => t.AccountId == a.Mem && t.SplitParentId is null).Sum(t => t.AmountCents);
                if (_first && here != a.SumCents)
                    Stop($"The import cannot be planned: {a.Name} would hold {CentsText.Format(here)} here but its transactions in YNAB add up to {CentsText.Format(a.SumCents)}.");
                _plan.Balances.Add(new BalanceLine(a.Name, here, a.BalanceCents, here == a.BalanceCents ? [] : CausesText(a, rows)));
            }
            ListUnbalanced(heres);

            E.BudgetResult result;
            var current = projected.CurrentMonth;
            var months = rows.Select(t => YearMonth.From(t.Date)).Concat(allocations.Select(al => YearMonth.FromKey(al.Month))).ToList();
            var from = months.Count == 0 ? current : months.Min() < current ? months.Min() : current;
            var to = months.Count == 0 ? current : months.Max() > current ? months.Max() : current;
            try
            {
                result = E.BudgetCalculator.Calculate(projected.ToEngineInputs(), from, to);
            }
            catch (Exception ex)
            {
                throw new ImportCannotBePlannedException(ex.GetType().Name);
            }

            // History: said when allocations are written, not on every re-run.
            foreach (var month in result.Months.Where(m => m.Unallocated.IsNegative && _plan.AllocationSets.Count + _plan.AllocationRemovals.Count > 0))
                Item("unallocated-below-zero", $"In {month.Month}, more was allocated than there was money: Unallocated ends at {CentsText.Format(month.Unallocated.Cents)}.", null);

            var now = result.Month(current);
            // One line per category here: several source categories that are one category here are compared as their sum.
            var sourceBalances = new Dictionary<Guid, long>();
            foreach (var c in Live(x.Categories, c => c.Deleted))
            {
                if (!_catMap.TryGetValue(c.Id!, out var map) || map.Kind != MapKind.Category || c.Balance is not long balance) continue;
                var id = MemOf(map.Ref!);
                if (!categories.Any(k => k.Id == id)) continue;
                sourceBalances[id] = sourceBalances.GetValueOrDefault(id) + balance / 10;
            }
            foreach (var (id, source) in sourceBalances.Select(p => (p.Key, p.Value)).OrderBy(p => categories.First(k => k.Id == p.Key).Name, StringComparer.Ordinal).ThenBy(p => p.Key))
            {
                var here = now.Categories.FirstOrDefault(r => r.CategoryId == id)?.Available.Cents ?? 0;
                if (here != source) _plan.Available.Add(new AvailableLine(categories.First(k => k.Id == id).Name, here, source));
            }
        }

        /// <summary>
        /// Every account whose source transactions do not add up to the source's balance, while the gap still matters here: one
        /// that is not tracking, while its balance here after the plan is not the source's (a reconcile here to the source's
        /// figure settles it); a tracking account, only on the run that creates it, as its valuation is the source's figure.
        /// Listed on every such preview, since it describes the source, and kept out of the items, so an unchanged re-run
        /// still lists nothing there. Nothing is written to close a gap. The figure is the balance after the plan (the applied
        /// report's "balance here" is the balance after the apply); a preview for an account already here also names its balance
        /// as it stands when the plan changes it. One closed here at zero is not listed. Each line has a preview and an applied wording.
        /// </summary>
        private void ListUnbalanced(Dictionary<string, long> heres)
        {
            foreach (var a in _accts.Values.Where(a => !a.AddsUp).OrderBy(a => a.Name, StringComparer.Ordinal).ThenBy(a => a.Src, StringComparer.Ordinal))
            {
                // Listed on the balance after the plan, which is honest because no row is removed or unlinked on an account that
                // does not add up. An account already here also names its balance as it stands, when the plan changes it.
                var here = a.IsTracking ? a.BalanceCents : heres[a.Src];
                var standing = a.Here is null || a.IsTracking ? here
                    : _b.Transactions.Where(t => t.AccountId == a.Here.Id && t.SplitParentId is null).Sum(t => t.AmountCents);
                if (a.IsTracking ? a.Here is not null : here == a.BalanceCents) continue;
                // Closed here at zero: nothing to correct, and a reconcile would be refused on a closed account.
                if (!a.IsTracking && a.ClosedHere && here == 0) continue;
                var closing = a.Here is null && _plan.Accounts.Single(p => p.SourceId == a.Src).CloseAfter;
                var part = a.Y.ClearedBalance is long cleared && cleared / 10 == a.SumCents ? "cleared"
                    : a.Y.UnclearedBalance is long uncleared && uncleared / 10 == a.SumCents ? "uncleared"
                    : null;
                var head = $"{a.Name}'s transactions add up to {CentsText.Format(a.SumCents)}, but YNAB shows {CentsText.Format(a.BalanceCents)}: "
                    + $"{CentsText.Format(Math.Abs(a.BalanceCents - a.SumCents))} apart. ";
                var money = CentsText.Format(here);
                var (preview, applied) = a.IsTracking
                    ? ($"It is a tracking account, so its balance here is a valuation of {money}, YNAB's figure, and nothing needs correcting.",
                        $"It is a tracking account, so its balance here is a valuation of {money}, YNAB's figure, and nothing needs correcting.")
                    : closing
                        ? ($"It will be brought across as its transactions stand, at {money}, and closed; nothing needs correcting.",
                            $"It was brought across as its transactions stand, at {money}, and closed; nothing needs correcting.")
                    : a.Here is null
                        ? ($"It will be brought across as its transactions stand, so its balance here will be {money}. Reconcile it after the import to correct the difference.",
                            $"It was brought across as its transactions stand, so its balance here is {money}. Reconcile it to correct the difference.")
                        : (standing == here
                                ? $"Its balance here is {money}, worked out from its transactions. Reconcile it to correct the difference."
                                : $"Its balance here is {CentsText.Format(standing)} and will be {money}, worked out from its transactions. Reconcile it to correct the difference.",
                            $"Its balance here is {money}, worked out from its transactions. Reconcile it to correct the difference.");
                var tail = (a.Unapproved > 0 ? $" {a.Unapproved} of its transactions {(a.Unapproved == 1 ? "is" : "are")} not yet approved." : "")
                    + (part is not null ? $" They add up to its {part} balance instead." : "")
                    // YNAB works out a loan's interest itself and adds it to the balance without a transaction (its support guide on
                    // loan interest, checked 5 December 2026), so a gap on a loan is usually that interest.
                    + (a.Group == AccountGroup.Loan ? LoanInterestNote : "");
                _plan.Unbalanced.Add(new UnbalancedLine(a.Src, a.Name, a.SumCents, a.BalanceCents, a.BalanceCents - a.SumCents, a.Unapproved, part, here,
                    head + preview + tail, head + applied + tail));
            }
        }

        private List<string> CausesText(Acct a, List<Transaction> rows)
        {
            var list = new List<string>();
            if (!a.AddsUp) list.Add($"its transactions in YNAB add up to {CentsText.Format(a.SumCents)}, not its balance there");
            var c = _causes.GetValueOrDefault(a.Src) ?? new Causes();
            var added = rows.Count(t => t.AccountId == a.Mem && t.SplitParentId is null
                && (t.ImportId is null || !t.ImportId.StartsWith(ImportIdPrefix, StringComparison.Ordinal)));
            void Add(int n, string words)
            {
                if (n > 0) list.Add($"{n} {words}");
            }
            Add(c.EditedHere, c.EditedHere == 1 ? "transaction changed here" : "transactions changed here");
            Add(c.ReconciledHere, c.ReconciledHere == 1 ? "transaction reconciled here" : "transactions reconciled here");
            Add(c.DeletedHere, c.DeletedHere == 1 ? "transaction deleted here" : "transactions deleted here");
            Add(added, added == 1 ? "transaction added here" : "transactions added here");
            Add(c.SkippedClosed, c.SkippedClosed == 1 ? "transaction skipped because the account is closed here" : "transactions skipped because the account is closed here");
            Add(c.PairsNotCreated, c.PairsNotCreated == 1 ? "transfer not created because one side already exists or was deleted here"
                : "transfers not created because one side already exists or was deleted here");
            return list;
        }

        /// <summary>The rows a planned row becomes, with in-memory ids, for the projection.</summary>
        private IEnumerable<Transaction> Rows(PlannedRow row)
        {
            var account = AccountMem(row.Account);
            var main = new Transaction
            {
                Id = Guid.NewGuid(), AccountId = account, Date = row.Date, AmountCents = row.AmountCents, State = row.State,
                IsStartingBalance = row.IsStartingBalance, ImportId = row.ImportId, Memo = row.Memo,
            };
            if (row.Transfer is { } side)
            {
                var other = AccountMem(side.Account);
                var carries = TransactionRules.LegCarriesBudgetEffect(GroupOf(account), GroupOf(other));
                var pair = Guid.NewGuid();
                main.TransferAccountId = other;
                main.TransferPairId = pair;
                main.CategoryId = carries ? CatId(row.Category) : null;
                main.IsIncome = carries && row.IsIncome;
                yield return main;
                yield return new Transaction
                {
                    Id = Guid.NewGuid(), AccountId = other, Date = row.Date, AmountCents = -row.AmountCents, State = side.State,
                    TransferAccountId = account, TransferPairId = pair, ImportId = side.ImportId,
                    CategoryId = carries ? null : CatId(row.Category), IsIncome = !carries && row.IsIncome,
                };
                yield break;
            }
            main.CategoryId = CatId(row.Category);
            main.IsIncome = row.IsIncome;
            yield return main;
            foreach (var line in row.Splits ?? [])
                yield return new Transaction
                {
                    Id = Guid.NewGuid(), AccountId = account, Date = row.Date, AmountCents = line.AmountCents, State = row.State,
                    SplitParentId = main.Id, CategoryId = CatId(line.Category),
                };
        }

        private Guid AccountMem(AccountRef r) => r.Id ?? _accts[r.SourceId!].Mem;

        private AccountGroup GroupOf(Guid accountMem) => _shapeAccounts[accountMem].Group;
    }
}
