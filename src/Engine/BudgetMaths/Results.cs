namespace Budgeting.Engine.BudgetMaths;

/// <summary>One category's figures for one month.</summary>
/// <param name="CategoryId">The category, or <see cref="BudgetCalculator.UncategorisedId"/> for the Uncategorised bucket.</param>
/// <param name="Carry">Positive balance brought forward from the previous month. A negative balance never carries.</param>
/// <param name="Allocated">Money allocated in this month.</param>
/// <param name="Activity">
/// Everything else that changed the balance this month: cash and card spending, and for a payment category
/// the money moved in from spending categories and the card payments. Available = Carry + Allocated + Activity.
/// </param>
/// <param name="Available">The balance at the end of the month. May be negative.</param>
/// <param name="CashOverspent">The part of a negative balance that reduces next month's Unallocated.</param>
/// <param name="CreditOverspent">The part of a negative balance that is unfunded card spending; it becomes card debt.</param>
/// <param name="MovedToPayments">
/// Net money this category sent to card payment categories because of card spending (negative for a refund).
/// For information only: it is already inside <see cref="Activity"/> through the card spending itself.
/// </param>
/// <param name="MovedFromCategories">
/// For a payment category, net money moved in from spending categories this month. Included in <see cref="Activity"/>.
/// </param>
public sealed record CategoryMonth(
    Guid CategoryId,
    Money Carry,
    Money Allocated,
    Money Activity,
    Money Available,
    Money CashOverspent,
    Money CreditOverspent,
    Money MovedToPayments,
    Money MovedFromCategories)
{
    /// <summary>Adds every figure of two rows, keeping the id given. Used to roll leaves up into parents.</summary>
    public CategoryMonth Plus(CategoryMonth other, Guid id) => new(
        id,
        Carry + other.Carry,
        Allocated + other.Allocated,
        Activity + other.Activity,
        Available + other.Available,
        CashOverspent + other.CashOverspent,
        CreditOverspent + other.CreditOverspent,
        MovedToPayments + other.MovedToPayments,
        MovedFromCategories + other.MovedFromCategories);

    /// <summary>A row of zeros for the given category.</summary>
    public static CategoryMonth Empty(Guid id) =>
        new(id, Money.Zero, Money.Zero, Money.Zero, Money.Zero, Money.Zero, Money.Zero, Money.Zero, Money.Zero);
}

/// <summary>The whole budget for one month.</summary>
/// <param name="Month">The month.</param>
/// <param name="Income">Income landing in this month.</param>
/// <param name="Allocated">Total allocated to every category in this month.</param>
/// <param name="CashOverspent">Total cash overspending in this month; it reduces Unallocated from next month.</param>
/// <param name="Unallocated">Money held that no month up to and including this one has allocated, less what later months have drawn.</param>
/// <param name="FutureDraw">
/// What later months have already taken from money held this month. <c>Unallocated + FutureDraw</c> is the cash
/// that this month and earlier months have not allocated.
/// </param>
/// <param name="Categories">
/// Every leaf category, the payment categories and the Uncategorised bucket, in ascending id order.
/// </param>
public sealed record BudgetMonth(
    YearMonth Month,
    Money Income,
    Money Allocated,
    Money CashOverspent,
    Money Unallocated,
    Money FutureDraw,
    IReadOnlyList<CategoryMonth> Categories)
{
    /// <summary>The figures for one category in this month.</summary>
    /// <exception cref="KeyNotFoundException">The category is not in this month's figures.</exception>
    public CategoryMonth Category(Guid categoryId) =>
        Categories.FirstOrDefault(c => c.CategoryId == categoryId)
        ?? throw new KeyNotFoundException($"Category {categoryId} is not in month {Month}.");
}

/// <summary>
/// The result of a budget calculation: one entry per requested month, in order. The calculator's months share their rows
/// across a stretch of months with no data (<see cref="MonthList"/>), so a long range costs little until it is read.
/// </summary>
public sealed record BudgetResult(IReadOnlyList<BudgetMonth> Months)
{
    /// <summary>
    /// The preparation the calculator worked from, when it made this result: the source of a category's dated activity
    /// (<see cref="Needs.NeedHistory.DatedActivityOf"/>). Null for a result made by hand.
    /// </summary>
    internal BudgetCalculator.PreparedBudget? Prepared { get; init; }

    /// <summary>The figures for one month.</summary>
    /// <exception cref="KeyNotFoundException">The month was not in the requested range.</exception>
    public BudgetMonth Month(YearMonth month) =>
        (Months is MonthList list ? list.Find(month) : Months.FirstOrDefault(m => m.Month == month))
        ?? throw new KeyNotFoundException($"Month {month} was not calculated.");

    /// <summary>
    /// The months from <paramref name="from"/> to <paramref name="to"/> that were calculated, as runs of consecutive months whose
    /// figures are the same but for the month: each run's first month in the range and its last. A stretch of months with no
    /// data is one run, so a walk over the runs costs what the data months cost, however far the range reaches; every other
    /// month is a run of its own.
    /// </summary>
    public IEnumerable<(BudgetMonth First, YearMonth Last)> Runs(YearMonth from, YearMonth to)
    {
        if (from > to) yield break;
        if (Months is MonthList list)
        {
            foreach (var block in list.Blocks)
            {
                var start = block.First.Month;
                var end = start.AddMonths(block.Length - 1);
                if (end < from || start > to) continue;
                yield return (start < from ? list.Find(from)! : block.First, end > to ? to : end);
            }
        }
        else
        {
            foreach (var m in Months)
                if (m.Month >= from && m.Month <= to) yield return (m, m.Month);
        }
    }
}

/// <summary>
/// Consecutive months held as blocks: a block is months whose figures are all the same but for the month itself (a stretch of
/// months with no data, or one data month), kept once as its first month. A month is made when it is read, sharing its block's
/// rows (a walk that needs only the figures reads <see cref="BudgetResult.Runs"/> instead, and makes none).
/// </summary>
internal sealed class MonthList : IReadOnlyList<BudgetMonth>
{
    /// <summary><paramref name="Length"/> months from place <paramref name="StartIndex"/>, each <paramref name="First"/> but for its month.</summary>
    internal readonly record struct Block(int StartIndex, int Length, BudgetMonth First);

    private readonly Block[] _blocks;
    private readonly int[] _starts;

    /// <param name="blocks">Blocks of consecutive months, in order, each starting where the one before ends.</param>
    internal MonthList(IReadOnlyList<Block> blocks)
    {
        _blocks = blocks.ToArray();
        _starts = _blocks.Select(b => b.StartIndex).ToArray();
        Count = _blocks.Length == 0 ? 0 : _blocks[^1].StartIndex + _blocks[^1].Length;
    }

    internal IReadOnlyList<Block> Blocks => _blocks;

    /// <summary>The place of each block's first month, ascending: shared by histories built from these blocks.</summary>
    internal int[] Starts => _starts;

    public int Count { get; }

    public BudgetMonth this[int index]
    {
        get
        {
            if ((uint)index >= (uint)Count) throw new ArgumentOutOfRangeException(nameof(index));
            return Make(_blocks[BlockOf(_starts, index)], index);
        }
    }

    private BudgetMonth Make(Block block, int index)
    {
        var offset = index - block.StartIndex;
        return offset == 0 ? block.First : block.First with { Month = block.First.Month.AddMonths(offset) };
    }

    /// <summary>The month's figures, or null for a month outside the list.</summary>
    internal BudgetMonth? Find(YearMonth month)
    {
        if (Count == 0) return null;
        var index = month - _blocks[0].First.Month;
        return index >= 0 && index < Count ? this[index] : null;
    }

    /// <summary>Which block, of blocks starting at <paramref name="starts"/>, holds the month at <paramref name="index"/>.</summary>
    internal static int BlockOf(int[] starts, int index)
    {
        var found = Array.BinarySearch(starts, index);
        return found >= 0 ? found : ~found - 1;
    }

    public IEnumerator<BudgetMonth> GetEnumerator()
    {
        foreach (var block in _blocks)
            for (var offset = 0; offset < block.Length; offset++)
                yield return Make(block, block.StartIndex + offset);
    }

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}
