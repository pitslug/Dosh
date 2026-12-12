using Budgeting.Engine.BudgetMaths;
using Budgeting.Engine.Reports;
using static Budgeting.Engine.Tests.BudgetMaths.Scenario;

namespace Budgeting.Engine.Tests.Reports;

/// <summary>
/// Builds report inputs over the budget scenario's accounts and categories (plus a loan with no payment category and a second
/// loan), runs <see cref="ReportLines"/> and checks conservation (<see cref="ReportConservation"/>) over the range asked and over
/// every entry's dates, with every account chosen, whatever accounts the test itself chooses. Every <see cref="ReportLines"/>
/// scenario test goes through <see cref="Lines"/>.
/// </summary>
internal sealed class ReportScenario
{
    /// <summary>A loan the engine sees with no payment category.</summary>
    public static readonly Guid CarLoan = Id(0x22);

    /// <summary>A second loan with a payment category of its own.</summary>
    public static readonly Guid Investment = Id(0x23);
    public static readonly Guid InvestmentPayment = Id(0x204);

    public static readonly Guid Grocer = Id(0x401);
    public static readonly Guid Employer = Id(0x402);
    public static readonly Guid Bank = Id(0x403);

    public static readonly DateOnly Nov30 = new(2026, 11, 30);
    public static readonly DateOnly Oct31 = new(2026, 10, 31);
    public static readonly DateOnly Dec1 = new(2026, 12, 1);

    public List<Account> Accounts { get; } = new BudgetMaths.Scenario().Accounts
        .Append(new Account(CarLoan, AccountKind.Loan))
        .Append(new Account(Investment, AccountKind.Loan, InvestmentPayment))
        .ToList();

    public List<Category> Categories { get; } = new BudgetMaths.Scenario().Categories
        .Append(new Category(InvestmentPayment, CategoryKind.LoanPayment))
        .ToList();

    public List<ReportEntry> Entries { get; } = new();

    public int Add(LedgerEntry entry, Guid? payee = null, bool balancing = false)
    {
        Entries.Add(new ReportEntry(entry, payee, balancing));
        return Entries.Count - 1;
    }

    /// <summary>Money out of an account, categorised or not.</summary>
    public int Spend(Guid account, DateOnly date, long dollars, Guid? category, Guid? payee = null) =>
        Add(new LedgerEntry(date, account, -D(dollars), category), payee);

    /// <summary>Money back into an account, categorised or not.</summary>
    public int Refund(Guid account, DateOnly date, long dollars, Guid? category, Guid? payee = null) =>
        Add(new LedgerEntry(date, account, D(dollars), category), payee);

    public int Income(Guid account, DateOnly date, long dollars, Guid? payee = null) =>
        Add(new LedgerEntry(date, account, D(dollars), IsIncome: true), payee);

    public int StartingBalance(Guid account, DateOnly date, long dollars, Guid? category = null) =>
        Add(new LedgerEntry(date, account, D(dollars), category, IsStartingBalance: true));

    /// <summary>
    /// A reconcile's balancing row. On cash the reconcile writes it as income; a person may later give it a category (losing the
    /// income flag), or take the flag off with no category (spec 4.4).
    /// </summary>
    public int Balancing(Guid account, DateOnly date, Money amount, bool isIncome = false, Guid? category = null) =>
        Add(new LedgerEntry(date, account, amount, category, IsIncome: isIncome), balancing: true);

    /// <inheritdoc cref="Balancing(Guid, DateOnly, Money, bool, Guid?)"/>
    public int Balancing(Guid account, DateOnly date, long dollars, bool isIncome = false, Guid? category = null) =>
        Balancing(account, date, D(dollars), isIncome, category);

    /// <summary>
    /// A whole transfer of <paramref name="dollars"/> from one account to another: two legs sharing a pair id, with any category
    /// or income on the cash leg only, as the server stores it (the leg on a Cash account; neither when both or none are).
    /// Returns the two legs' indexes.
    /// </summary>
    public (int From, int To) Transfer(Guid from, Guid to, DateOnly date, long dollars, Guid? category = null, bool isIncome = false)
    {
        var pair = Guid.NewGuid();
        var fromIsCash = KindOf(from) == AccountKind.Cash;
        var toIsCash = KindOf(to) == AccountKind.Cash;
        var onFrom = fromIsCash && !toIsCash;
        var onTo = toIsCash && !fromIsCash;
        var a = Add(new LedgerEntry(date, from, -D(dollars), onFrom ? category : null, to, onFrom && isIncome, TransferPairId: pair));
        var b = Add(new LedgerEntry(date, to, D(dollars), onTo ? category : null, from, onTo && isIncome, TransferPairId: pair));
        return (a, b);
    }

    /// <summary>A transfer leg whose other side is missing: a pair id no other entry carries.</summary>
    public int Lone(Guid account, Guid other, DateOnly date, long signedDollars, Guid? category = null, bool isIncome = false) =>
        Add(new LedgerEntry(date, account, D(signedDollars), category, other, isIncome, TransferPairId: Guid.NewGuid()));

    public ReportInputs Inputs() => new(Accounts.ToList(), Categories.ToList(), Entries.ToList());

    /// <summary>
    /// The lines from <paramref name="from"/> to <paramref name="to"/> on the chosen accounts (every account when null; an empty
    /// list chooses none), after checking conservation with every account chosen over that range and over all the entries' dates.
    /// </summary>
    public IReadOnlyList<ReportLine> Lines(DateOnly from, DateOnly to, IReadOnlyCollection<Guid>? accounts = null)
    {
        var inputs = Inputs();
        ReportConservation.AssertHolds(inputs, from, to);
        if (inputs.Entries.Count > 0)
            ReportConservation.AssertHolds(inputs, inputs.Entries.Min(e => e.Entry.Date), inputs.Entries.Max(e => e.Entry.Date));
        return ReportLines.Build(inputs, from, to, accounts ?? inputs.Accounts.Select(a => a.Id).ToList());
    }

    /// <summary>The lines of November on the chosen accounts (every account when none are named).</summary>
    public IReadOnlyList<ReportLine> November(params Guid[] accounts) => Lines(Nov1, Nov30, accounts.Length == 0 ? null : accounts);

    private AccountKind KindOf(Guid account) => Accounts.Single(a => a.Id == account).Kind;
}
