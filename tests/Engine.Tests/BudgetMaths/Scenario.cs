using Budgeting.Engine.BudgetMaths;

namespace Budgeting.Engine.Tests.BudgetMaths;

/// <summary>
/// Builds budget inputs with a fixed cast of accounts and categories, runs the calculation,
/// and checks the conservation identity on every calculated month.
/// Ids are fixed so card ordering by id is predictable: CardA sorts before CardB.
/// </summary>
internal sealed class Scenario
{
    public static readonly Guid Cash = Id(0x01);
    public static readonly Guid Savings = Id(0x02);
    public static readonly Guid CardA = Id(0x11);
    public static readonly Guid CardB = Id(0x12);
    public static readonly Guid Mortgage = Id(0x21);
    public static readonly Guid House = Id(0x31);

    public static readonly Guid Groceries = Id(0x101);
    public static readonly Guid Fuel = Id(0x102);
    public static readonly Guid Utilities = Id(0x103); // a parent with line items
    public static readonly Guid Power = Id(0x104);     // line item under Utilities
    public static readonly Guid CardAPayment = Id(0x201);
    public static readonly Guid CardBPayment = Id(0x202);
    public static readonly Guid MortgagePayment = Id(0x203);

    public static readonly YearMonth Nov = new(2026, 11);
    public static readonly YearMonth Dec = new(2026, 12);
    public static readonly YearMonth Jan = new(2027, 1);
    public static readonly YearMonth Feb = new(2027, 2);

    public static readonly DateOnly Nov1 = new(2026, 11, 1);
    public static readonly DateOnly Nov15 = new(2026, 11, 15);
    public static readonly DateOnly Dec10 = new(2026, 12, 10);
    public static readonly DateOnly Dec20 = new(2026, 12, 20);
    public static readonly DateOnly Jan10 = new(2027, 1, 10);
    public static readonly DateOnly Feb1 = new(2027, 2, 1);

    public List<Account> Accounts { get; } = new()
    {
        new Account(Cash, AccountKind.Cash),
        new Account(Savings, AccountKind.Cash),
        new Account(CardA, AccountKind.CreditCard, CardAPayment),
        new Account(CardB, AccountKind.CreditCard, CardBPayment),
        new Account(Mortgage, AccountKind.Loan, MortgagePayment),
        new Account(House, AccountKind.Tracking),
    };

    public List<Category> Categories { get; } = new()
    {
        new Category(Groceries, CategoryKind.Normal),
        new Category(Fuel, CategoryKind.Normal),
        new Category(Utilities, CategoryKind.Normal, IsLeaf: false),
        new Category(Power, CategoryKind.Normal),
        new Category(CardAPayment, CategoryKind.CardPayment),
        new Category(CardBPayment, CategoryKind.CardPayment),
        new Category(MortgagePayment, CategoryKind.LoanPayment),
    };

    public List<Allocation> Allocations { get; } = new();
    public List<LedgerEntry> Entries { get; } = new();

    public static Guid Id(int n) => new($"00000000-0000-0000-0000-{n:x12}");

    public static Money D(long dollars, long cents = 0) => Money.FromCents(dollars * 100 + cents);

    public Scenario StartingBalance(Guid account, DateOnly date, long dollars)
    {
        Entries.Add(new LedgerEntry(date, account, D(dollars), IsStartingBalance: true));
        return this;
    }

    public Scenario Income(Guid account, DateOnly date, long dollars)
    {
        Entries.Add(new LedgerEntry(date, account, D(dollars), IsIncome: true));
        return this;
    }

    public Scenario Allocate(YearMonth month, Guid category, long dollars)
    {
        Allocations.Add(new Allocation(month, category, D(dollars)));
        return this;
    }

    /// <summary>Money out of an account (a purchase), categorised or not.</summary>
    public Scenario Spend(Guid account, DateOnly date, long dollars, Guid? category)
    {
        Entries.Add(new LedgerEntry(date, account, -D(dollars), category));
        return this;
    }

    /// <summary>Money back into an account (a refund), categorised.</summary>
    public Scenario Refund(Guid account, DateOnly date, long dollars, Guid? category)
    {
        Entries.Add(new LedgerEntry(date, account, D(dollars), category));
        return this;
    }

    /// <summary>A transfer: two legs, one on each account, sharing one pair id as a stored transfer's legs do.</summary>
    public Scenario Transfer(Guid from, Guid to, DateOnly date, long dollars, Guid? category = null, bool isIncome = false)
    {
        var pair = Guid.NewGuid();
        Entries.Add(new LedgerEntry(date, from, -D(dollars), category, to, isIncome, TransferPairId: pair));
        Entries.Add(new LedgerEntry(date, to, D(dollars), category, from, isIncome, TransferPairId: pair));
        return this;
    }

    public BudgetInputs Inputs() => new(Accounts.ToList(), Categories.ToList(), Allocations.ToList(), Entries.ToList());

    /// <summary>Runs the calculation and checks conservation for every month.</summary>
    public BudgetResult Run(YearMonth from, YearMonth to)
    {
        var inputs = Inputs();
        var result = BudgetCalculator.Calculate(inputs, from, to);
        Conservation.AssertHolds(inputs, result);
        return result;
    }
}
