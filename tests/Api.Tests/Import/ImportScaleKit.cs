using System.Data.Common;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking.Internal;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Budgeting.Api.Tests.Import;

/// <summary>
/// An invented household export of any size, shaped like a real first import (taken from the measurement on branch
/// import-perf-probe): 23 accounts (cash, cards, two loans, closed ones, tracking), about 70 categories in nine groups,
/// <c>size</c> source rows over five years with transfers, splits, repeated payees, unapproved rows and monthly
/// allocations. Every name, id and figure is made up; the same size always gives the same export.
/// </summary>
internal static class ImportScaleKit
{
    internal static ExportBuilder Household(int size, bool withClosed = true)
    {
        var random = new Random(20261201);
        var x = new ExportBuilder();
        var (inflow, _) = x.Internals();

        string[] cashNames = ["Everyday", "Bills", "Savings A", "Savings B", "Offset", "Wallet", "Joint", "Holiday", "Emergency", "Kids", "Side Work"];
        var cash = cashNames.Select(n => x.Account(n, n.StartsWith("Savings", StringComparison.Ordinal) ? "savings" : "checking",
            id: n == "Everyday" ? "acct-everyday" : null)).ToList();
        var closed = withClosed
            ? new[] { "Old Everyday", "Old Savings", "Old Joint" }.Select(n => x.Account(n, "checking", closed: true)).ToList()
            : [];
        var cards = new[] { x.Account("Card A", "creditCard"), x.Account("Card B", "creditCard") }.ToList();
        var closedCard = withClosed ? x.Account("Card C", "creditCard", closed: true) : null;
        var carLoan = x.Account("Car Loan", "autoLoan");
        var homeLoan = x.Account("Home Loan", "mortgage");
        var tracking = new[] { x.Account("House", "otherAsset", onBudget: false), x.Account("Super", "otherAsset", onBudget: false),
            x.Account("Shares", "otherAsset", onBudget: false), x.Account("Brokerage", "checking", onBudget: false) }.ToList();

        var payments = x.Group("Credit Card Payments", isInternal: true);
        foreach (var name in new[] { "Card A", "Card B" }.Concat(withClosed ? ["Card C"] : Array.Empty<string>()))
            x.Category(payments, name, isInternal: true);
        var carPayment = x.Category(payments, "Car Loan", isInternal: true);
        var homePayment = x.Category(payments, "Home Loan", isInternal: true);

        var categories = new List<string>();
        for (var g = 1; g <= 8; g++)
        {
            var group = x.Group($"Group {g}");
            for (var c = 1; c <= 8; c++)
                categories.Add(x.Category(group, $"Category {g}.{c}", id: $"cat-g{g}-c{c}",
                    goalType: c % 3 == 0 ? "MF" : null, goalTargetCents: c % 3 == 0 ? 20_000 + c * 1_000 : null));
        }

        var payees = Enumerable.Range(1, 350).Select(i => $"Invented Payee {i:D3}").ToArray();
        string Payee() => payees[(int)(payees.Length * Math.Pow(random.NextDouble(), 3))];
        string Category() => categories[(int)(categories.Count * Math.Pow(random.NextDouble(), 1.5))];

        var first = new DateOnly(2021, 12, 1);
        var last = new DateOnly(2026, 11, 19);
        var closeDay = new DateOnly(2024, 6, 30);
        var span = last.DayNumber - first.DayNumber;
        DateOnly AnyDay(DateOnly until) => first.AddDays(1 + random.Next(until.DayNumber - first.DayNumber - 1));
        (string Cleared, bool Approved) State(DateOnly d) =>
            d > last.AddDays(-12) ? ("uncleared", random.NextDouble() < 0.6) : d > last.AddDays(-30) ? ("cleared", true) : ("reconciled", true);

        foreach (var a in cash.Concat(closed))
            x.Tx(a, 100_000 + random.Next(500_000), Day(first), payee: ExportBuilder.StartingBalancePayeeName, categoryId: inflow, cleared: "reconciled");
        x.Tx(carLoan, -3_000_000, Day(first), payee: ExportBuilder.StartingBalancePayeeName, cleared: "reconciled");
        x.Tx(homeLoan, -60_000_000, Day(first), payee: ExportBuilder.StartingBalancePayeeName, cleared: "reconciled");
        foreach (var t in tracking)
            x.Tx(t, 1_000_000 + random.Next(50_000_000), Day(first), payee: ExportBuilder.StartingBalancePayeeName);

        while (x.Transactions.Count < size)
        {
            var r = random.NextDouble();
            var useClosed = withClosed && random.NextDouble() < 0.1;
            var day = useClosed ? AnyDay(closeDay) : first.AddDays(1 + random.Next(span));
            var (cleared, approved) = State(day);
            var account = useClosed ? closed[random.Next(closed.Count)] : random.NextDouble() < 0.5 ? cash[0] : cash[random.Next(cash.Count)];
            if (r < 0.55)
                x.Tx(account, -(500 + random.Next(30_000)), Day(day), payee: Payee(), categoryId: Category(), cleared: cleared, approved: approved,
                    memo: random.NextDouble() < 0.2 ? "invented memo" : null);
            else if (r < 0.70)
            {
                var card = useClosed && closedCard is not null ? closedCard : cards[random.Next(cards.Count)];
                x.Tx(card, -(500 + random.Next(20_000)), Day(day), payee: Payee(), categoryId: Category(), cleared: cleared, approved: approved);
            }
            else if (r < 0.78)
                x.Tx(useClosed ? account : cash[0], 200_000 + random.Next(200_000), Day(day), payee: random.NextDouble() < 0.5 ? "Employer A" : "Employer B",
                    categoryId: inflow, cleared: cleared, approved: approved);
            else if (r < 0.82)
            {
                var a = -(1_000 + random.Next(9_000));
                var b = -(1_000 + random.Next(9_000));
                x.Split(account, a + b, Day(day), Payee(), (Category(), a, null), (Category(), b, null));
            }
            else
            {
                var kind = random.Next(4);
                if (kind == 0)
                {
                    var to = cash[random.Next(cash.Count)];
                    if (to == account) to = account == cash[0] ? cash[1] : cash[0];
                    x.Transfer(account, to, -(5_000 + random.Next(100_000)), Day(day));
                }
                else if (kind == 1) x.Transfer(account, cards[random.Next(cards.Count)], -(5_000 + random.Next(50_000)), Day(day));
                else if (kind == 2)
                {
                    var loan = random.Next(2) == 0 ? carLoan : homeLoan;
                    x.Transfer(loan, cash[0], 60_000, Day(day), toCategoryId: loan == carLoan ? carPayment : homePayment, fromCleared: "cleared", toCleared: "cleared");
                }
                else x.Transfer(cash[0], tracking[3], -(10_000 + random.Next(100_000)), Day(day));
            }
        }

        // Closed accounts end at zero, as the source requires of an account it lets someone close.
        foreach (var a in closed.Concat(closedCard is null ? [] : [closedCard]))
        {
            var balance = x.Transactions.Where(t => t.AccountId == a).Sum(t => t.Amount ?? 0) / 10;
            if (balance != 0) x.Transfer(cash[0], a, balance, Day(closeDay), fromCleared: "reconciled", toCleared: "reconciled");
        }

        // Five years of allocations: about fifty categories a month.
        for (var m = new DateOnly(2021, 12, 1); m <= new DateOnly(2026, 11, 1); m = m.AddMonths(1))
            x.Month(Day(m), categories.Where((_, i) => (i + m.Month) % 4 != 0).Select(c => (c, (long)(1_000 + random.Next(50_000)))).ToArray());
        return x;
    }

    internal static string Day(DateOnly d) => d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>
/// Counts, while <see cref="Armed"/>, every database command and every full <c>DetectChanges</c> (a scan of every tracked
/// entity) on any context the app makes. A context is subscribed when it creates its first command.
/// </summary>
internal sealed class ApplyCostCounter : DbCommandInterceptor
{
    private readonly ConditionalWeakTable<DbContext, object> _seen = new();
    private int _commands;
    private int _detects;
    private int _queries;
    private int _scans;
    private int _reads;

    public bool Armed { get; set; }

    /// <summary>
    /// Walks over every tracked entity (counted by <see cref="CountingStateManager"/>, which <see cref="ImportApp"/> installs
    /// with this counter): an enumeration of <c>DbSet.Local</c> or of <c>ChangeTracker.Entries</c>, and also the walks a
    /// change detection and a save make, a fixed number per save. With detection manual, a walk per written row is what
    /// would make the apply quadratic; the fixed per-save walks do not grow with the rows.
    /// </summary>
    public int Scans => _scans;

    internal void CountScan()
    {
        if (Armed) Interlocked.Increment(ref _scans);
    }
    public int Commands => _commands;
    public int Detects => _detects;

    /// <summary>Commands other than inserts (a provider that does not batch sends one insert per row, which is linear).</summary>
    public int Queries => _queries;

    /// <summary>Reads (SELECT commands): what a lookup per row would add, whatever the provider does with writes.</summary>
    public int Reads => _reads;

    public void Reset()
    {
        Interlocked.Exchange(ref _commands, 0);
        Interlocked.Exchange(ref _detects, 0);
        Interlocked.Exchange(ref _queries, 0);
        Interlocked.Exchange(ref _scans, 0);
        Interlocked.Exchange(ref _reads, 0);
        Shapes.Clear();
    }

    public override InterceptionResult<DbCommand> CommandCreating(CommandCorrelatedEventData eventData, InterceptionResult<DbCommand> result)
    {
        if (eventData.Context is { } context && !_seen.TryGetValue(context, out _))
        {
            _seen.Add(context, new object());
            context.ChangeTracker.DetectingAllChanges += (_, _) =>
            {
                if (Armed) Interlocked.Increment(ref _detects);
            };
        }
        return result;
    }

    /// <summary>Commands counted by the first words of their text, for reading where the commands go.</summary>
    public System.Collections.Concurrent.ConcurrentDictionary<string, int> Shapes { get; } = new();

    private void Count(DbCommand command)
    {
        if (!Armed) return;
        Interlocked.Increment(ref _commands);
        var text = string.Join(' ', command.CommandText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (!text.StartsWith("INSERT", StringComparison.OrdinalIgnoreCase)) Interlocked.Increment(ref _queries);
        if (text.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase) || text.StartsWith("--", StringComparison.Ordinal)) Interlocked.Increment(ref _reads);
        Shapes.AddOrUpdate(text.Length > 90 ? text[..90] : text, 1, (_, n) => n + 1);
    }

    public override DbDataReader ReaderExecuted(DbCommand command, CommandExecutedEventData eventData, DbDataReader result)
    {
        Count(command);
        return result;
    }

    public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData, DbDataReader result,
        CancellationToken cancellationToken = default)
    {
        Count(command);
        return ValueTask.FromResult(result);
    }

    public override int NonQueryExecuted(DbCommand command, CommandExecutedEventData eventData, int result)
    {
        Count(command);
        return result;
    }

    public override ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData, int result,
        CancellationToken cancellationToken = default)
    {
        Count(command);
        return ValueTask.FromResult(result);
    }

    public override object? ScalarExecuted(DbCommand command, CommandExecutedEventData eventData, object? result)
    {
        Count(command);
        return result;
    }

    public override ValueTask<object?> ScalarExecutedAsync(DbCommand command, CommandExecutedEventData eventData, object? result,
        CancellationToken cancellationToken = default)
    {
        Count(command);
        return ValueTask.FromResult(result);
    }
}

#pragma warning disable EF1001 // A test-only subclass of EF Core's state manager, to count walks over the tracked entities.
/// <summary>
/// EF Core's state manager, counting every walk over the tracked entities: enumerating <c>DbSet.Local</c>
/// (<see cref="GetNonDeletedEntities{TEntity}"/>), reading <c>ChangeTracker.Entries</c>, and the walks of change detection and
/// of a save (<see cref="Entries"/>, <see cref="GetEntriesForState"/>), which come a fixed number of times per save. Reports
/// to the <see cref="ApplyCostCounter"/> among the context's interceptors.
/// </summary>
internal sealed class CountingStateManager(StateManagerDependencies dependencies) : StateManager(dependencies)
{
    private ApplyCostCounter? _counter;
    private bool _looked;

    private void Walked()
    {
        if (!_looked)
        {
            _counter = Context.GetService<IDbContextOptions>().FindExtension<CoreOptionsExtension>()?.Interceptors?.OfType<ApplyCostCounter>().FirstOrDefault();
            _looked = true;
        }
        _counter?.CountScan();
    }

    public override IEnumerable<TEntity> GetNonDeletedEntities<TEntity>()
    {
        Walked();
        return base.GetNonDeletedEntities<TEntity>();
    }

    public override IEnumerable<InternalEntityEntry> Entries
    {
        get
        {
            Walked();
            return base.Entries;
        }
    }

    public override IEnumerable<InternalEntityEntry> GetEntriesForState(bool added = false, bool modified = false, bool deleted = false, bool unchanged = false, bool returnSharedIdentity = false)
    {
        Walked();
        return base.GetEntriesForState(added, modified, deleted, unchanged, returnSharedIdentity);
    }
}
#pragma warning restore EF1001
