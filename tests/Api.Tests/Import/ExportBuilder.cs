using Budgeting.Api.Accounts;
using Budgeting.Api.Budget;
using Budgeting.Api.Categories;
using Budgeting.Api.Import;
using Budgeting.Api.Import.Ynab;
using Budgeting.Api.Payees;
using Budgeting.Api.Scheduled;
using Budgeting.Api.Transactions;

namespace Budgeting.Api.Tests.Import;

/// <summary>
/// Builds an invented export the way the source's API shapes one: amounts in milliunits, transactions flat with their
/// split lines in a separate list, a transfer as two rows pointing at each other through transfer payees. Every name,
/// id and figure is made up. Each account's balance is the sum of its rows unless set.
/// </summary>
public sealed class ExportBuilder
{
    public const string DefaultPlanId = "0b5e7c1a-3f2d-4e8b-9a61-2c4d6e8f0a1b";

    private int _next;
    private readonly Dictionary<string, long?> _balanceOverride = new();

    public string PlanId { get; set; } = DefaultPlanId;
    public int? DecimalDigits { get; set; } = 2;
    public List<YnabAccount> Accounts { get; } = [];
    public List<YnabPayee> Payees { get; } = [];
    public List<YnabCategoryGroup> Groups { get; } = [];
    public List<YnabCategory> Categories { get; } = [];
    public List<YnabMonth> Months { get; } = [];
    public List<YnabTransaction> Transactions { get; } = [];
    public List<YnabSubtransaction> Subtransactions { get; } = [];
    public List<YnabScheduledTransaction> Scheduled { get; } = [];

    private string NextId(string prefix) => $"{prefix}-{++_next:D4}";

    public string Account(string name, string type = "checking", bool onBudget = true, bool closed = false, string? lastReconciledAt = null, string? id = null)
    {
        id ??= NextId("acct");
        Accounts.Add(new YnabAccount
        {
            Id = id, Name = name, Type = type, OnBudget = onBudget, Closed = closed, Balance = 0, LastReconciledAt = lastReconciledAt, Deleted = false,
        });
        Payees.Add(new YnabPayee { Id = "tp-" + id, Name = "Transfer : " + name, TransferAccountId = id, Deleted = false });
        return id;
    }

    /// <summary>Sets an account's balance in cents, to make the export disagree with its rows.</summary>
    public void Balance(string accountId, long cents) => _balanceOverride[accountId] = cents * 10;

    private readonly Dictionary<string, (long? Cleared, long? Uncleared)> _partsOverride = new();

    /// <summary>Sets an account's cleared and uncleared balances in cents.</summary>
    public void BalanceParts(string accountId, long? clearedCents, long? unclearedCents) =>
        _partsOverride[accountId] = (clearedCents * 10, unclearedCents * 10);

    public string Payee(string name)
    {
        var found = Payees.FirstOrDefault(p => p.Name == name && p.TransferAccountId is null);
        if (found is not null) return found.Id!;
        var id = NextId("payee");
        Payees.Add(new YnabPayee { Id = id, Name = name, Deleted = false });
        return id;
    }

    public string Group(string name, bool isInternal = false, bool hidden = false, string? id = null)
    {
        id ??= NextId("grp");
        Groups.Add(new YnabCategoryGroup { Id = id, Name = name, Internal = isInternal, Hidden = hidden, Deleted = false });
        return id;
    }

    public string Category(string groupId, string name, bool isInternal = false, bool hidden = false, string? goalType = null, long? goalTargetCents = null,
        int? cadence = null, int? frequency = null, bool? wholeAmount = null, string? goalDate = null, long? balanceCents = null, string? id = null)
    {
        id ??= NextId("cat");
        Categories.Add(new YnabCategory
        {
            Id = id, CategoryGroupId = groupId, Name = name, Internal = isInternal, Hidden = hidden, Deleted = false,
            GoalType = goalType, GoalTarget = goalTargetCents * 10, GoalCadence = cadence, GoalCadenceFrequency = frequency,
            GoalNeedsWholeAmount = wholeAmount, GoalTargetDate = goalDate, Balance = balanceCents * 10, Budgeted = 0, Activity = 0,
        });
        return id;
    }

    private (string Inflow, string Uncategorised)? _internals;

    /// <summary>
    /// The internal group and its inflow and uncategorised categories, as the source has them. Every export has them
    /// unless built with <c>withInternals: false</c>; asking again returns the same ones.
    /// </summary>
    public (string Inflow, string Uncategorised) Internals()
    {
        if (_internals is { } known) return known;
        var group = Group("Internal Master Category", isInternal: true);
        _internals = (Category(group, "Inflow: Ready to Assign", isInternal: true), Category(group, "Uncategorized", isInternal: true));
        return _internals.Value;
    }

    public ExportBuilder(bool withInternals = true)
    {
        if (withInternals) Internals();
    }

    public string Tx(string accountId, long cents, string date = "2026-11-05", string? payee = null, string? categoryId = null,
        string cleared = "cleared", bool approved = true, string? memo = null, string? id = null, long? milliunits = null)
    {
        id ??= NextId("tx");
        Transactions.Add(new YnabTransaction
        {
            Id = id, AccountId = accountId, Amount = milliunits ?? cents * 10, Date = date, PayeeId = payee is null ? null : Payee(payee),
            CategoryId = categoryId, Cleared = cleared, Approved = approved, Memo = memo, Deleted = false,
        });
        return id;
    }

    /// <summary>A transfer of <paramref name="cents"/> from the first account's point of view, as two rows pointing at each other.</summary>
    public (string From, string To) Transfer(string fromAccount, string toAccount, long cents, string date = "2026-11-06", string? categoryId = null,
        string fromCleared = "cleared", string toCleared = "uncleared", bool fromApproved = true, bool toApproved = true,
        string? fromMemo = null, string? toMemo = null, string? toCategoryId = null)
    {
        var a = NextId("tx");
        var b = NextId("tx");
        Transactions.Add(new YnabTransaction
        {
            Id = a, AccountId = fromAccount, Amount = cents * 10, Date = date, PayeeId = "tp-" + toAccount, CategoryId = categoryId,
            TransferAccountId = toAccount, TransferTransactionId = b, Cleared = fromCleared, Approved = fromApproved, Memo = fromMemo, Deleted = false,
        });
        Transactions.Add(new YnabTransaction
        {
            Id = b, AccountId = toAccount, Amount = -cents * 10, Date = date, PayeeId = "tp-" + fromAccount, CategoryId = toCategoryId,
            TransferAccountId = fromAccount, TransferTransactionId = a, Cleared = toCleared, Approved = toApproved, Memo = toMemo, Deleted = false,
        });
        return (a, b);
    }

    /// <summary>A split: the parent row and one line per (category, cents, memo, transfer account).</summary>
    public string Split(string accountId, long cents, string date, string? payee, params (string? Category, long Cents, string? TransferAccount)[] lines)
    {
        var id = Tx(accountId, cents, date, payee);
        foreach (var (category, lineCents, transfer) in lines)
            Subtransactions.Add(new YnabSubtransaction
            {
                Id = NextId("sub"), TransactionId = id, Amount = lineCents * 10, CategoryId = category, TransferAccountId = transfer, Deleted = false,
            });
        return id;
    }

    public void Month(string month, params (string Category, long BudgetedCents)[] categories) =>
        Months.Add(new YnabMonth
        {
            Month = month, Deleted = false,
            Categories = categories.Select(c => new YnabCategory { Id = c.Category, Budgeted = c.BudgetedCents * 10, Deleted = false }).ToList(),
        });

    public string ScheduledTx(string accountId, long cents, string frequency, string next, string? payee = null)
    {
        var id = NextId("sched");
        Scheduled.Add(new YnabScheduledTransaction
        {
            Id = id, AccountId = accountId, Amount = cents * 10, Frequency = frequency, DateFirst = next, DateNext = next,
            PayeeId = payee is null ? null : Payee(payee), Deleted = false,
        });
        return id;
    }

    /// <summary>Changes one field of a transaction, as an edit in the source would.</summary>
    public void Set(string transactionId, string property, object? value) =>
        typeof(YnabTransaction).GetProperty(property)!.SetValue(Transactions.Single(t => t.Id == transactionId), value);

    /// <summary>
    /// A household with every kind of account and row: starting balances, income, a reconciled purchase, a split, a
    /// transfer, card spending, a card payment, a loan repayment with its payment category, a removed category, a
    /// tracking account and one month's allocations.
    /// </summary>
    public static ExportBuilder Household()
    {
        var x = new ExportBuilder();
        var cash = x.Account("Everyday", id: "acct-everyday", lastReconciledAt: "2026-11-04T01:00:00Z");
        var savings = x.Account("Savings", "savings", id: "acct-savings");
        var card = x.Account("Visa", "creditCard", id: "acct-visa");
        var loan = x.Account("Car Loan", "autoLoan", id: "acct-loan");
        var house = x.Account("House", "otherAsset", onBudget: false, id: "acct-house");
        var (inflow, _) = x.Internals();
        var payments = x.Group("Credit Card Payments", isInternal: true);
        x.Category(payments, "Visa", isInternal: true, id: "cat-visa-payment");
        var carLoan = x.Category(payments, "Car Loan", isInternal: true, id: "cat-loan-payment");
        var spending = x.Group("Spending");
        var groceries = x.Category(spending, "Groceries", goalType: "NEED", goalTargetCents: 60_000, cadence: 1, frequency: 1, wholeAmount: false, id: "cat-groceries");
        var fun = x.Category(spending, "Fun", id: "cat-fun");

        x.Tx(cash, 500_000, "2026-01-01", payee: StartingBalancePayeeName, categoryId: inflow, cleared: "reconciled", id: "tx-cash-start");
        x.Tx(loan, -2_000_000, "2026-01-01", payee: StartingBalancePayeeName, cleared: "reconciled", id: "tx-loan-start");
        x.Tx(house, 60_000_000, "2026-01-01", payee: StartingBalancePayeeName, id: "tx-house-start");
        x.Tx(cash, 300_000, "2026-11-01", payee: "Employer", categoryId: inflow, id: "tx-pay");
        x.Tx(cash, -4_200, "2026-11-03", payee: "Grocer", categoryId: groceries, cleared: "reconciled", id: "tx-groceries");
        x.Tx(cash, -1_500, "2026-11-08", payee: "Corner Shop", categoryId: "cat-gone", id: "tx-removed-category");
        x.Tx(card, -2_000, "2026-11-09", payee: "Cinema", categoryId: fun, id: "tx-cinema");
        x.Tx(cash, -3_300, "2026-11-10", payee: "Bakery", categoryId: groceries, memo: "bread", id: "tx-bakery");
        x.Split(cash, -9_000, "2026-11-07", "Big Shop", (groceries, -6_000, null), (fun, -3_000, null));
        x.Transfer(cash, savings, -50_000, "2026-11-06");
        x.Transfer(cash, card, -1_000, "2026-11-11");
        x.Transfer(loan, cash, 60_000, "2026-11-12", toCategoryId: carLoan, fromCleared: "cleared", toCleared: "cleared");
        x.Month("2026-11-01", (groceries, 30_000), (fun, 5_000));
        return x;
    }

    public const string StartingBalancePayeeName = "Starting Balance";

    public YnabPlan Build() => new()
    {
        Id = PlanId,
        Name = "Invented household",
        CurrencyFormat = new YnabCurrencyFormat { IsoCode = "AUD", DecimalDigits = DecimalDigits },
        Accounts = Accounts.Select(a => new YnabAccount
        {
            Id = a.Id, Name = a.Name, Type = a.Type, OnBudget = a.OnBudget, Closed = a.Closed, LastReconciledAt = a.LastReconciledAt, Deleted = a.Deleted,
            Balance = _balanceOverride.TryGetValue(a.Id!, out var b) ? b
                : Transactions.Where(t => t.AccountId == a.Id && t.Deleted != true).Sum(t => t.Amount ?? 0),
            ClearedBalance = _partsOverride.TryGetValue(a.Id!, out var p) ? p.Cleared : null,
            UnclearedBalance = _partsOverride.TryGetValue(a.Id!, out var q) ? q.Uncleared : null,
        }).ToList(),
        Payees = Payees.ToList(),
        CategoryGroups = Groups.ToList(),
        Categories = Categories.ToList(),
        Months = Months.ToList(),
        Transactions = Transactions.ToList(),
        Subtransactions = Subtransactions.ToList(),
        ScheduledTransactions = Scheduled.ToList(),
    };
}

public static class PlannerKit
{
    public static readonly DateOnly Today = new(2026, 11, 20);

    /// <summary>An empty budget, as a first import sees it.</summary>
    public static ImportSnapshot Empty(Guid? budgetId = null) => new()
    {
        BudgetId = budgetId ?? Guid.Parse("00000000-0000-0000-0000-0000000000b1"),
        Budget = new BudgetSnapshot
        {
            Today = Today,
            Weekday = DayOfWeek.Friday,
            Accounts = [],
            Groups = [],
            Categories = [],
            Allocations = [],
            Transactions = [],
            NeedRows = [],
            ScheduledItems = [],
        },
        PayeeNames = [],
        Tombstones = [],
    };

    public static ImportPlan Plan(ExportBuilder export, bool replaceAllocations = false, ImportSnapshot? snapshot = null,
        IReadOnlyList<PaymentCategoryChoice>? choices = null) =>
        ImportPlanner.Plan(export.Build(), snapshot ?? Empty(), new ImportOptions(replaceAllocations, choices));

    public static string Stopped(ExportBuilder export) =>
        Assert.Throws<ImportStoppedException>(() => Plan(export)).Message;

    /// <summary>The row the plan creates for a source transaction, as the main row or the other side of a transfer.</summary>
    public static PlannedRow Created(ImportPlan plan, string sourceId) =>
        plan.Creates.Select(c => c.Row).Single(r => r.ImportId == ImportPlanner.ImportIdPrefix + sourceId
            || r.Transfer?.ImportId == ImportPlanner.ImportIdPrefix + sourceId);

    public static bool Lands(ImportPlan plan, string sourceId) =>
        plan.Creates.Any(c => c.Row.ImportId == ImportPlanner.ImportIdPrefix + sourceId || c.Row.Transfer?.ImportId == ImportPlanner.ImportIdPrefix + sourceId);

    public static IEnumerable<string> Codes(ImportPlan plan, string? sourceId = null) =>
        plan.Items.Where(i => sourceId is null || i.SourceId == sourceId).Select(i => i.Code);

    /// <summary>
    /// Checks every row the plan creates against <see cref="TransactionShape.Check"/> in import mode, both legs of a
    /// transfer included, with the accounts and categories the plan creates standing in as they will be written.
    /// </summary>
    public static void AssertEveryRowPassesTheShapeRules(ImportPlan plan)
    {
        var accounts = new Dictionary<string, ShapeAccount>();
        var categories = new Dictionary<string, ShapeCategory>();
        foreach (var a in plan.Accounts)
        {
            accounts[AccountRef.New(a.SourceId).Key] = new ShapeAccount(Guid.NewGuid(), a.Name, a.Group, false);
            if (PaymentCategories.KindFor(a.Group) is CategoryKind kind)
                categories[CategoryRef.PaymentOf(a.SourceId).Key] = new ShapeCategory(Guid.NewGuid(), a.Name, kind, false);
        }
        foreach (var c in plan.Categories) categories[CategoryRef.New(c.SourceId).Key] = new ShapeCategory(Guid.NewGuid(), c.Name, CategoryKind.Normal, false);
        var accountsById = accounts.Values.ToDictionary(a => a.Id);
        var categoriesById = categories.Values.ToDictionary(c => c.Id);
        Guid? Cat(CategoryRef? r) => r is null ? null : categories[r.Key].Id;

        foreach (var row in plan.Creates.Select(c => c.Row))
        {
            var account = accounts[row.Account.Key];
            var other = row.Transfer is { } side ? accounts[side.Account.Key] : null;
            var splits = row.Splits?.Select(l => new SplitInput(Cat(l.Category), l.AmountCents, l.Memo)).ToList();
            var main = new ShapeDraft(account.Id, other?.Id, row.AmountCents, Cat(row.Category), row.IsIncome, row.State, splits, row.IsStartingBalance)
            {
                OtherLeg = other is null ? OtherLeg.None : OtherLeg.JudgedOnItsOwn,
            };
            Assert.True(TransactionShape.Check(main, ShapeMode.Import, accountsById, categoriesById) is null, $"Refused: {row.SourceId}");
            Assert.False(account.Group == AccountGroup.Tracking && other is null, $"A plain row on a tracking account: {row.SourceId}");
            if (row.Transfer is { } s)
            {
                var leg = new ShapeDraft(other!.Id, account.Id, -row.AmountCents, Cat(row.Category), row.IsIncome, s.State, null) { OtherLeg = OtherLeg.JudgedOnItsOwn };
                Assert.True(TransactionShape.Check(leg, ShapeMode.Import, accountsById, categoriesById) is null, $"Other side refused: {row.SourceId}");
            }
        }
    }
}
