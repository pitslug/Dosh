using Budgeting.Api.Accounts;
using Budgeting.Api.Budget;
using Budgeting.Api.Categories;
using Budgeting.Api.Data;
using Budgeting.Api.Payees;
using Budgeting.Api.Scheduled;
using Budgeting.Api.Transactions;
using Budgeting.Engine.Reports;
using Microsoft.EntityFrameworkCore;
using E = Budgeting.Engine.BudgetMaths;

namespace Budgeting.Api.Reports;

/// <summary>
/// The four reports (docs/SPEC.md 4.28). They read and change nothing else: no budget figure reads them. Whether a row is income or
/// spending is judged only by <see cref="ReportLines"/>, over every entry of the budget; a balance at a date comes only from
/// <see cref="AccountBalances.AsAt"/>. Every filter is judged before the engine is asked, so the engine throws only on a stored
/// row it refuses, which fails the report as it fails the budget read.
/// </summary>
public sealed class ReportService(AppDbContext db, TimeProvider clock)
{
    public const string UncategorisedName = "Uncategorised";
    public const string NoPayeeName = "No payee";
    public const string TransferSuffix = " (transfer)";

    /// <summary>The largest items Spending draws on their own; the rest are one bar.</summary>
    public const int Largest = 15;

    /// <summary>The most rows a focus's transactions list; its count and total cover every line chosen.</summary>
    public const int TransactionsCap = 200;

    public async Task<ProfitLossReport> ProfitLossAsync(IQueryCollection query)
    {
        var dates = await ReportQuery.DatesAsync(query, clock.Today(), db);
        var accounts = await AccountsAsync();
        var chosen = ReportQuery.Accounts(query, accounts, _ => true);
        var ledger = await LedgerAsync(accounts, dates, chosen);
        var months = new MonthColumns(dates);

        var incomeRows = ledger.Lines.Where(l => l.Kind == ReportLineKind.Income)
            .GroupBy(l => l.Payee)
            .Select(g => (Key: g.Key.Key, Name: ledger.PayeeName(g.Key), Months: months.Sum(g)))
            .OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Key, StringComparer.Ordinal)
            .Select(r => months.Totals(r.Months, t => new IncomeRow(r.Key, r.Name, t.Months, t.TotalCents, t.AverageCents)))
            .ToList();
        var income = months.Totals(months.Add(incomeRows.Select(r => r.Months)), t => new IncomeSection(incomeRows, t.Months, t.TotalCents, t.AverageCents));

        var spendingByCategory = ledger.Lines.Where(l => l.Kind == ReportLineKind.Spending)
            .GroupBy(l => l.CategoryId!.Value)
            .ToDictionary(g => g.Key, g => months.Sum(g));
        var shown = new HashSet<Guid>();
        SpendingRow Leaf(Category c)
        {
            shown.Add(c.Id);
            return months.Totals(spendingByCategory[c.Id], t => new SpendingRow(c.Id.ToString("D"), c.Name, t.Months, t.TotalCents, t.AverageCents, null));
        }

        var groups = new List<SpendingGroup>();
        foreach (var group in ledger.Groups)
        {
            var rows = new List<SpendingRow>();
            foreach (var top in ledger.TopLevel(group.Id))
            {
                var children = ledger.Items(top.Id);
                if (children.Count == 0)
                {
                    if (spendingByCategory.ContainsKey(top.Id)) rows.Add(Leaf(top));
                    continue;
                }
                var items = children.Where(c => spendingByCategory.ContainsKey(c.Id)).Select(Leaf).ToList();
                if (items.Count > 0)
                    rows.Add(months.Totals(months.Add(items.Select(i => i.Months)),
                        t => new SpendingRow(top.Id.ToString("D"), top.Name, t.Months, t.TotalCents, t.AverageCents, items)));
            }
            if (rows.Count > 0)
                groups.Add(months.Totals(months.Add(rows.Select(r => r.Months)), t => new SpendingGroup(group.Id, group.Name, rows, t.Months, t.TotalCents, t.AverageCents)));
        }
        var uncategorised = spendingByCategory.TryGetValue(E.BudgetCalculator.UncategorisedId, out var bucket)
            ? months.Totals(bucket, t => new UncategorisedRow(ReportLine.UncategorisedKey, t.Months, t.TotalCents, t.AverageCents))
            : null;
        var spendingMonths = months.Add(groups.Select(g => g.Months).Concat(uncategorised is null ? [] : [uncategorised.Months]));

        // Every spending line must be reached by the walk: a category the shape cannot show (a line item under a line item, which
        // only hand-made data holds) fails the report as a refused stored row fails the budget read, never drops its money.
        var missed = spendingByCategory.Keys.Where(id => id != E.BudgetCalculator.UncategorisedId && !shown.Contains(id))
            .OrderBy(id => id.ToString("D"), StringComparer.Ordinal).ToList();
        var everyLine = months.Sum(ledger.Lines.Where(l => l.Kind == ReportLineKind.Spending));
        if (missed.Count > 0 || !everyLine.SequenceEqual(spendingMonths))
            throw BudgetComputation.CouldNotWorkOut(new ArgumentException(missed.Count > 0
                ? $"Category {missed[0]} holds spending but is not a top-level category or a line item of one, so Profit and loss cannot show it."
                : "Profit and loss does not add up to its spending lines."));
        var spending = months.Totals(spendingMonths, t => new SpendingSection(groups, uncategorised, t.Months, t.TotalCents, t.AverageCents));

        var net = months.Totals(months.Subtract(income.Months, spending.Months), t => t);
        return new ProfitLossReport(dates.From, dates.To, Ids(chosen), dates.Cut, months.Columns, income, spending, net);
    }

    public async Task<SpendingReport> SpendingAsync(IQueryCollection query)
    {
        var byPayee = ReportQuery.ByPayee(query);
        var focusKey = ReportQuery.Text(query, "focus");
        var month = ReportQuery.Month(query);
        var dates = await ReportQuery.DatesAsync(query, clock.Today(), db);
        var accounts = await AccountsAsync();
        var chosen = ReportQuery.Accounts(query, accounts, _ => true);
        var ledger = await LedgerAsync(accounts, dates, chosen);
        var months = new MonthColumns(dates);

        var spending = ledger.Lines.Where(l => l.Kind == ReportLineKind.Spending).ToList();
        var items = (byPayee
                ? spending.GroupBy(l => l.Payee).Select(g => (Key: g.Key.Key, Name: ledger.PayeeName(g.Key), Lines: (IEnumerable<ReportLine>)g))
                : spending.GroupBy(l => l.CategoryId!.Value).Select(g => (Key: g.First().CategoryKey!, Name: ledger.LeafName(g.Key), Lines: (IEnumerable<ReportLine>)g)))
            .Select(x => (x.Key, x.Name, x.Lines, Total: x.Lines.Aggregate(0L, (sum, l) => checked(sum + l.Amount.Cents))))
            .OrderByDescending(x => x.Total).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Key, StringComparer.Ordinal)
            .ToList();

        var above = items.Where(i => i.Total > 0).ToList();
        var aboveTotal = above.Aggregate(0L, (sum, i) => checked(sum + i.Total));
        var answerItems = items.Select(i => new SpendingItem(i.Key, i.Name, i.Total, i.Total > 0 ? Rounding.HalfAwayFromZero((Int128)i.Total * 10_000, aboveTotal) : 0)).ToList();
        var rest = above.Skip(Largest).ToList();

        SpendingFocus? focus = null;
        if (focusKey is not null && items.FirstOrDefault(i => i.Key == focusKey) is { Key: not null } chosenItem)
        {
            var cells = months.Sum(chosenItem.Lines);
            focus = new SpendingFocus(chosenItem.Key, chosenItem.Name,
                months.Columns.Select((c, i) => new FocusMonth(c.Month, c.Whole, cells[i])).ToList(), months.Average(cells),
                ledger.Transactions(chosenItem.Lines, months, month));
        }

        return new SpendingReport(dates.From, dates.To, Ids(chosen), dates.Cut, answerItems,
            items.Aggregate(0L, (sum, i) => checked(sum + i.Total)), rest.Aggregate(0L, (sum, i) => checked(sum + i.Total)), rest.Count, focus);
    }

    public async Task<NetWorthReport> NetWorthAsync(IQueryCollection query)
    {
        var dates = await ReportQuery.DatesAsync(query, clock.Today(), db);
        var accounts = await AccountsAsync();
        var chosen = ReportQuery.Accounts(query, accounts, _ => true);
        var balances = await AccountBalances.AsAt.LoadAsync(db, chosen);
        var months = new MonthColumns(dates);
        var openingDate = dates.From.AddDays(-1);
        var ends = months.Columns.Select((_, i) => months.End(i)).ToList();

        static ReportSide SideOf(Account a) => a.Group is AccountGroup.Cash or AccountGroup.Tracking ? ReportSide.Assets : ReportSide.Debts;
        long Signed(Account a, DateOnly date) => SideOf(a) == ReportSide.Assets ? balances.Cents(a.Id, date) : checked(-balances.Cents(a.Id, date));

        var rows = chosen.Select(a => new NetWorthAccount(a.Id, a.Name, a.Group, a.IsClosed, SideOf(a), Signed(a, openingDate),
            ends.Select(end => Signed(a, end)).ToArray())).ToList();

        (long Assets, long Debts) Sections(Func<NetWorthAccount, long> figure) =>
            (rows.Where(r => r.Side == ReportSide.Assets).Aggregate(0L, (s, r) => checked(s + figure(r))),
             rows.Where(r => r.Side == ReportSide.Debts).Aggregate(0L, (s, r) => checked(s + figure(r))));

        var (openAssets, openDebts) = Sections(r => r.OpeningCents);
        var opening = new NetWorthOpening(openingDate, openAssets, openDebts, checked(openAssets - openDebts));
        var monthRows = months.Columns.Select((c, i) =>
        {
            var (assets, debts) = Sections(r => r.Months[i]);
            return new NetWorthMonth(c.Month, assets, debts, checked(assets - debts));
        }).ToList();
        return new NetWorthReport(dates.From, dates.To, Ids(chosen), dates.Cut, opening, monthRows, rows, Parts(rows),
            checked(monthRows[^1].NetCents - opening.NetCents));
    }

    public async Task<BalancesReport> BalancesAsync(IQueryCollection query)
    {
        var dates = await ReportQuery.DatesAsync(query, clock.Today(), db);
        var accounts = await AccountsAsync();
        var chosen = ReportQuery.Accounts(query, accounts, a => !a.IsClosed && a.Group is AccountGroup.Cash or AccountGroup.Credit);
        var balances = await AccountBalances.AsAt.LoadAsync(db, chosen);

        List<BalancePoint> Points(IEnumerable<DateOnly> days, Func<DateOnly, long> at)
        {
            var before = dates.From.AddDays(-1);
            var points = new List<BalancePoint> { new(before, at(before)) };
            foreach (var day in days)
                if (at(day) is var cents && cents != points[^1].Cents) points.Add(new BalancePoint(day, cents));
            if (points[^1].Date != dates.To) points.Add(new BalancePoint(dates.To, at(dates.To)));
            return points;
        }

        var lines = chosen.Select(a => new BalanceAccount(a.Id, a.Name, a.Group,
            Points(balances.DaysWithEntries(a.Id, dates.From, dates.To), day => balances.Cents(a.Id, day)))).ToList();
        var everyDay = chosen.SelectMany(a => balances.DaysWithEntries(a.Id, dates.From, dates.To)).Distinct().Order();
        var combined = new BalanceLine(Points(everyDay, day => chosen.Aggregate(0L, (sum, a) => checked(sum + balances.Cents(a.Id, day)))));
        return new BalancesReport(dates.From, dates.To, Ids(chosen), dates.Cut, lines, combined);
    }

    /// <summary>
    /// The parts Net worth's table folds (docs/SPEC.md 4.28, "Folding Net worth's table"), in order, each only when it holds an
    /// account: the figures are its accounts' rows added up, already signed as their side shows them.
    /// </summary>
    private static List<NetWorthPart> Parts(IReadOnlyList<NetWorthAccount> rows)
    {
        static NetWorthPartKind PartOf(NetWorthAccount a) =>
            a.IsClosed ? NetWorthPartKind.Closed
            : a.Side == ReportSide.Debts ? NetWorthPartKind.Open
            : a.Group == AccountGroup.Tracking ? NetWorthPartKind.Tracking : NetWorthPartKind.Cash;

        (ReportSide Side, NetWorthPartKind Part)[] order =
        [
            (ReportSide.Assets, NetWorthPartKind.Cash), (ReportSide.Assets, NetWorthPartKind.Tracking), (ReportSide.Assets, NetWorthPartKind.Closed),
            (ReportSide.Debts, NetWorthPartKind.Open), (ReportSide.Debts, NetWorthPartKind.Closed),
        ];
        var parts = new List<NetWorthPart>();
        foreach (var (side, part) in order)
        {
            var mine = rows.Where(r => r.Side == side && PartOf(r) == part).ToList();
            if (mine.Count == 0) continue;
            var months = new long[mine[0].Months.Length];
            foreach (var r in mine)
                for (var i = 0; i < months.Length; i++) months[i] = checked(months[i] + r.Months[i]);
            parts.Add(new NetWorthPart(side, part, mine.Select(r => r.AccountId).ToList(),
                mine.Aggregate(0L, (sum, r) => checked(sum + r.OpeningCents)), months));
        }
        return parts;
    }

    private static List<Guid> Ids(IEnumerable<Account> accounts) => accounts.Select(a => a.Id).ToList();

    /// <summary>
    /// Every account of the budget in the side panel's order: open accounts by group (Cash, Credit, Loan, Tracking), each group by
    /// sort order, then name with case ignored, then id; then closed accounts in the same order.
    /// </summary>
    private async Task<List<Account>> AccountsAsync() =>
        (await db.Set<Account>().AsNoTracking().ToListAsync())
            .OrderBy(a => a.IsClosed).ThenBy(a => a.IsClosed ? 0 : GroupRank(a.Group)).ThenBy(a => a.SortOrder)
            .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ThenBy(a => a.Id)
            .ToList();

    private static int GroupRank(AccountGroup group) => group switch
    {
        AccountGroup.Cash => 0,
        AccountGroup.Credit => 1,
        AccountGroup.Loan => 2,
        _ => 3,
    };

    /// <summary>
    /// The lines of the range on the chosen accounts, judged over every entry of the budget. The transactions are read once,
    /// untracked, in one query of the columns the engine and the names need; the categories, groups and payees once each.
    /// </summary>
    private async Task<Ledger> LedgerAsync(IReadOnlyList<Account> accounts, ReportDates dates, IReadOnlyList<Account> chosen)
    {
        var rows = await db.Set<Transaction>().AsNoTracking()
            .Select(t => new Transaction
            {
                Id = t.Id, AccountId = t.AccountId, Date = t.Date, AmountCents = t.AmountCents, PayeeId = t.PayeeId, CategoryId = t.CategoryId,
                IsIncome = t.IsIncome, IsStartingBalance = t.IsStartingBalance, IsBalancing = t.IsBalancing,
                TransferAccountId = t.TransferAccountId, TransferPairId = t.TransferPairId, SplitParentId = t.SplitParentId,
                Memo = t.Memo,
            })
            .ToListAsync();
        var categories = await db.Set<Category>().AsNoTracking().ToListAsync();
        var groups = await db.Set<CategoryGroup>().AsNoTracking().ToListAsync();
        var payees = await db.Set<Payee>().AsNoTracking().Select(p => new { p.Id, p.Name }).ToDictionaryAsync(p => p.Id, p => p.Name);

        // Every entry the budget calculation gets (split lines and unsplit rows, both legs of a transfer); a split line carries
        // its parent's payee. Built once, never reordered or filtered: a line names its entry by index into this list.
        var payeeOf = rows.Where(t => t.SplitParentId is null).ToDictionary(t => t.Id, t => t.PayeeId);
        var splitParents = rows.Where(t => t.SplitParentId is not null).Select(t => t.SplitParentId!.Value).ToHashSet();
        var children = categories.Where(c => c.ParentId is not null).ToLookup(c => c.ParentId!.Value);
        var entryRows = rows.Where(t => !splitParents.Contains(t.Id)).ToList();
        var inputs = new ReportInputs(
            accounts.Select(BudgetSnapshot.EngineAccount).ToList(),
            categories.Select(c => new E.Category(c.Id, BudgetSnapshot.KindOf(c.Kind), !children[c.Id].Any())).ToList(),
            entryRows
                .Select(t => new ReportEntry(TransferLegs.EntryOf(t), t.SplitParentId is Guid parent ? payeeOf.GetValueOrDefault(parent) : t.PayeeId, t.IsBalancing))
                .ToList());

        IReadOnlyList<ReportLine> lines;
        try
        {
            lines = ReportLines.Build(inputs, dates.From, dates.To, chosen.Select(a => a.Id));
        }
        catch (Exception e) when (BudgetComputation.IsStoredDataRefusal(e))
        {
            throw BudgetComputation.CouldNotWorkOut(e);
        }
        return new Ledger(lines, entryRows, accounts, categories, groups, payees, children);
    }

    /// <summary>
    /// The lines, the stored row behind each entry (index for index with <see cref="ReportInputs.Entries"/>), and the names they
    /// are listed under.
    /// </summary>
    private sealed class Ledger(
        IReadOnlyList<ReportLine> lines, IReadOnlyList<Transaction> entryRows, IReadOnlyList<Account> accounts, IReadOnlyList<Category> categories, IReadOnlyList<CategoryGroup> groups,
        IReadOnlyDictionary<Guid, string> payees, ILookup<Guid, Category> children)
    {
        private readonly Dictionary<Guid, string> _accountNames = accounts.ToDictionary(a => a.Id, a => a.Name);
        private readonly Dictionary<Guid, Category> _categories = categories.ToDictionary(c => c.Id);

        public IReadOnlyList<ReportLine> Lines { get; } = lines;

        /// <summary>Groups as the budget page orders them: sort order, then name with case ignored, then id.</summary>
        public IEnumerable<CategoryGroup> Groups =>
            groups.OrderBy(g => g.SortOrder).ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase).ThenBy(g => g.Id);

        public IReadOnlyList<Category> TopLevel(Guid groupId) => Ordered(categories.Where(c => c.GroupId == groupId && c.ParentId is null));

        public IReadOnlyList<Category> Items(Guid parentId) => Ordered(children[parentId]);

        private static List<Category> Ordered(IEnumerable<Category> list) =>
            list.OrderBy(c => c.SortOrder).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.Id).ToList();

        /// <summary>
        /// A payee as the reports list it (docs/SPEC.md 4.28, "The payee"): its name; a transfer leg with no payee under the other
        /// account's name and " (transfer)"; anything else under "No payee".
        /// </summary>
        public string PayeeName(ReportPayee payee) => payee.Kind switch
        {
            ReportPayeeKind.Payee => payees.GetValueOrDefault(payee.Id, ""),
            ReportPayeeKind.Transfer => _accountNames.GetValueOrDefault(payee.Id, "") + TransferSuffix,
            _ => NoPayeeName,
        };

        /// <summary>
        /// An item's spending lines as rows (docs/SPEC.md 4.28, "The chosen item's transactions"): within the column whose month is
        /// <paramref name="month"/> when it names one, otherwise every line; newest first, ties by the row a register shows and then
        /// the stored line's own id (compared in memory), at most <see cref="TransactionsCap"/> listed while the count and total
        /// cover every line. Each line's stored row is found by its entry index; nothing is read.
        /// </summary>
        public SpendingTransactions Transactions(IEnumerable<ReportLine> itemLines, MonthColumns months, string? month)
        {
            var column = month is null ? -1 : months.IndexOf(month);
            var chosen = column < 0 ? itemLines.ToList() : itemLines.Where(l => months.ColumnOf(l.Date) == column).ToList();
            var total = chosen.Aggregate(0L, (sum, l) => checked(sum + l.Amount.Cents));
            var rows = chosen
                .Select(l => (Line: l, Row: entryRows[l.EntryIndex]))
                .OrderByDescending(x => x.Line.Date).ThenBy(x => x.Row.SplitParentId ?? x.Row.Id).ThenBy(x => x.Row.Id)
                .Take(TransactionsCap)
                .Select(x => new SpendingTransaction(x.Row.SplitParentId ?? x.Row.Id, x.Line.AccountId, _accountNames.GetValueOrDefault(x.Line.AccountId, ""),
                    x.Line.Date, PayeeName(x.Line.Payee), LeafName(x.Line.CategoryId!.Value), x.Row.Memo, x.Line.Amount.Cents))
                .ToList();
            return new SpendingTransactions(column < 0 ? null : months.Columns[column].Month, chosen.Count, total, rows);
        }

        /// <summary>A leaf as Spending names it: a line item as "Parent: Item" (the register's full name without the group).</summary>
        public string LeafName(Guid categoryId)
        {
            if (categoryId == E.BudgetCalculator.UncategorisedId) return UncategorisedName;
            var category = _categories[categoryId];
            return category.ParentId is Guid parent && _categories.TryGetValue(parent, out var p) ? $"{p.Name}: {category.Name}" : category.Name;
        }
    }

    /// <summary>The calendar months of a range, as columns: which are whole, each line's column, and the figures of a row.</summary>
    private sealed class MonthColumns
    {
        private readonly DateOnly _first;
        private readonly DateOnly _to;

        public MonthColumns(ReportDates dates)
        {
            _first = new DateOnly(dates.From.Year, dates.From.Month, 1);
            _to = dates.To;
            var columns = new List<ReportMonth>();
            for (var start = _first; start <= dates.To; start = start.AddMonths(1))
                columns.Add(new ReportMonth(start.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture),
                    start >= dates.From && start.AddMonths(1).AddDays(-1) <= dates.To));
            Columns = columns;
        }

        public IReadOnlyList<ReportMonth> Columns { get; }

        /// <summary>The last day a month column covers: the month's last day, or the range's end for the last column.</summary>
        public DateOnly End(int column)
        {
            var end = _first.AddMonths(column + 1).AddDays(-1);
            return end < _to ? end : _to;
        }

        public int ColumnOf(DateOnly date) => (date.Year - _first.Year) * 12 + date.Month - _first.Month;

        /// <summary>The column whose month is <paramref name="month"/> (<c>yyyy-MM</c>), or -1 when it is not a column.</summary>
        public int IndexOf(string month)
        {
            for (var i = 0; i < Columns.Count; i++)
                if (string.Equals(Columns[i].Month, month, StringComparison.Ordinal)) return i;
            return -1;
        }

        public long[] Sum(IEnumerable<ReportLine> lines)
        {
            var cells = new long[Columns.Count];
            foreach (var line in lines)
            {
                var column = ColumnOf(line.Date);
                cells[column] = checked(cells[column] + line.Amount.Cents);
            }
            return cells;
        }

        public long[] Add(IEnumerable<long[]> rows)
        {
            var cells = new long[Columns.Count];
            foreach (var row in rows)
                for (var i = 0; i < cells.Length; i++) cells[i] = checked(cells[i] + row[i]);
            return cells;
        }

        public long[] Subtract(long[] a, long[] b) => a.Select((x, i) => checked(x - b[i])).ToArray();

        /// <summary>The total of the whole-month columns over their number, rounded half away from zero; null when none is whole.</summary>
        public long? Average(long[] cells)
        {
            var whole = Enumerable.Range(0, cells.Length).Where(i => Columns[i].Whole).ToList();
            return whole.Count == 0 ? null : Rounding.HalfAwayFromZero(whole.Aggregate(Int128.Zero, (s, i) => s + cells[i]), whole.Count);
        }

        public T Totals<T>(long[] cells, Func<ReportTotals, T> make) =>
            make(new ReportTotals(cells, cells.Aggregate(0L, (s, c) => checked(s + c)), Average(cells)));
    }
}

/// <summary>Integer division rounded half away from zero, for averages and shares (no floating point).</summary>
public static class Rounding
{
    /// <exception cref="OverflowException">The result does not fit in a long.</exception>
    public static long HalfAwayFromZero(Int128 numerator, long denominator)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(denominator);
        var quotient = Int128.DivRem(numerator, denominator);
        var result = quotient.Quotient;
        if (Int128.Abs(quotient.Remainder) * 2 >= denominator) result += Int128.Sign(numerator);
        return checked((long)result);
    }
}
