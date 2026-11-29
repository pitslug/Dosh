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
/// <param name="Month">The month as a yyyymm number.</param>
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
    int Month,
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

/// <summary>The result of a budget calculation: one entry per requested month, in order.</summary>
public sealed record BudgetResult(IReadOnlyList<BudgetMonth> Months)
{
    /// <summary>The figures for one month (yyyymm).</summary>
    /// <exception cref="KeyNotFoundException">The month was not in the requested range.</exception>
    public BudgetMonth Month(int month) =>
        Months.FirstOrDefault(m => m.Month == month)
        ?? throw new KeyNotFoundException($"Month {month} was not calculated.");
}
