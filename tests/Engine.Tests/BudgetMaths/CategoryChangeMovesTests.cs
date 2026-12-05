using Budgeting.Engine.BudgetMaths;
using static Budgeting.Engine.Tests.BudgetMaths.Scenario;

namespace Budgeting.Engine.Tests.BudgetMaths;

/// <summary>
/// Past months' allocations follow a category change (owner, 5 December 2026; spec 2.4 "Moving the allocations too"). For every
/// month before this month, each changed transaction whose only change in that month is which categories (or income) its money
/// sits on moves, per category, an allocation equal to the spending moved: taken from the old category and given to the new one.
/// So every past month's Available and Unallocated stay as they were. Every budget case runs through <see cref="Scenario.Run"/>,
/// which checks conservation, before and after.
/// </summary>
public class CategoryChangeMovesTests
{
    private static readonly Guid Dining = Id(0x105);

    private static Scenario Cast()
    {
        var s = new Scenario();
        s.Categories.Add(new Category(Dining, CategoryKind.Normal));
        return s;
    }

    private static IReadOnlyList<AllocationShift> Moves(Scenario s, params ChangedTransaction[] changes) =>
        CategoryChangeMoves.For(s.Accounts, s.Categories, changes, Dec);

    /// <summary>Replaces the entries <paramref name="change"/> found with those it leaves, and adds the moves as allocations.</summary>
    private static Scenario Applied(Scenario s, IReadOnlyList<AllocationShift> moves, params ChangedTransaction[] changes)
    {
        var after = Cast();
        after.Entries.AddRange(s.Entries);
        after.Allocations.AddRange(s.Allocations);
        foreach (var change in changes)
        {
            foreach (var e in change.Before) after.Entries.Remove(e);
            after.Entries.AddRange(change.After);
        }
        after.Allocations.AddRange(moves.Select(m => new Allocation(m.Month, m.CategoryId, m.Change)));
        return after;
    }

    /// <summary>Every month before <paramref name="before"/>: Unallocated, cash overspending, and each category's Available and split (income moves with a row moved to or from it).</summary>
    private static string Past(BudgetResult result, YearMonth before) => string.Join("\n", result.Months.Where(m => m.Month < before).SelectMany(m =>
        new[] { $"{m.Month} O={m.CashOverspent} U={m.Unallocated}" }
            .Concat(m.Categories.Select(c => $"  {c.CategoryId} avail={c.Available} cash={c.CashOverspent} credit={c.CreditOverspent}"))));

    private static void AssertPastUnchanged(Scenario before, Scenario after)
    {
        var a = before.Run(Nov, Feb);
        var b = after.Run(Nov, Feb);
        Assert.Equal(Past(a, Dec), Past(b, Dec));
    }

    [Fact]
    public void Cash_spending_moved_to_another_category_in_a_past_month_moves_the_same_amount_of_allocation()
    {
        var s = Cast().Income(Cash, Nov1, 1000).Allocate(Nov, Groceries, 300).Allocate(Nov, Dining, 100);
        var spend = new LedgerEntry(Nov15, Cash, D(-80), Groceries);
        s.Entries.Add(spend);
        var change = new ChangedTransaction([spend], [spend with { CategoryId = Dining }]);

        var moves = Moves(s, change);

        Assert.Equal([new AllocationShift(Nov, Groceries, D(-80)), new AllocationShift(Nov, Dining, D(80))], moves.OrderBy(m => m.CategoryId));
        AssertPastUnchanged(s, Applied(s, moves, change));
    }

    [Fact]
    public void A_row_in_this_month_or_later_moves_no_allocation()
    {
        var s = Cast().Income(Cash, Nov1, 1000).Allocate(Dec, Groceries, 300);
        var thisMonth = new LedgerEntry(Dec10, Cash, D(-80), Groceries);
        var later = new LedgerEntry(Jan10, Cash, D(-20), Groceries);
        s.Entries.AddRange([thisMonth, later]);

        var moves = Moves(s, new ChangedTransaction([thisMonth], [thisMonth with { CategoryId = Dining }]),
            new ChangedTransaction([later], [later with { CategoryId = Dining }]));

        Assert.Empty(moves);
    }

    [Fact]
    public void Spending_moved_to_income_takes_the_allocation_back_from_the_old_category_only()
    {
        var s = Cast().Income(Cash, Nov1, 1000).Allocate(Nov, Groceries, 300);
        var row = new LedgerEntry(Nov15, Cash, D(-80), Groceries);
        s.Entries.Add(row);
        var change = new ChangedTransaction([row], [row with { CategoryId = null, IsIncome = true }]);

        var moves = Moves(s, change);

        Assert.Equal([new AllocationShift(Nov, Groceries, D(-80))], moves);
        AssertPastUnchanged(s, Applied(s, moves, change));
    }

    [Fact]
    public void Income_moved_to_a_category_lowers_that_category_s_allocation_by_the_money_that_came_in()
    {
        var s = Cast().Income(Cash, Nov1, 1000).Allocate(Nov, Groceries, 300);
        var refund = new LedgerEntry(Nov15, Cash, D(40), IsIncome: true);
        s.Entries.Add(refund);
        var change = new ChangedTransaction([refund], [refund with { IsIncome = false, CategoryId = Groceries }]);

        var moves = Moves(s, change);

        Assert.Equal([new AllocationShift(Nov, Groceries, D(-40))], moves);
        AssertPastUnchanged(s, Applied(s, moves, change));
    }

    [Fact]
    public void An_uncategorised_row_given_a_category_moves_no_allocation_since_no_category_held_any()
    {
        var s = Cast().Income(Cash, Nov1, 1000).Allocate(Nov, Groceries, 300);
        var row = new LedgerEntry(Nov15, Cash, D(-80));
        s.Entries.Add(row);

        Assert.Empty(Moves(s, new ChangedTransaction([row], [row with { CategoryId = Groceries }])));
    }

    [Fact]
    public void A_change_that_also_moves_the_date_or_the_amount_moves_no_allocation()
    {
        var s = Cast().Income(Cash, Nov1, 1000).Allocate(Nov, Groceries, 300);
        var row = new LedgerEntry(Nov15, Cash, D(-80), Groceries);
        s.Entries.Add(row);

        Assert.Empty(Moves(s, new ChangedTransaction([row], [row with { CategoryId = Dining, Amount = D(-90) }])));
        Assert.Empty(Moves(s, new ChangedTransaction([row], [row with { CategoryId = Dining, Date = Nov1.AddMonths(-1) }])));
    }

    [Fact]
    public void A_row_split_across_categories_moves_each_line_s_part()
    {
        var s = Cast().Income(Cash, Nov1, 1000).Allocate(Nov, Groceries, 300).Allocate(Nov, Dining, 50);
        var row = new LedgerEntry(Nov15, Cash, D(-100), Groceries);
        s.Entries.Add(row);
        var change = new ChangedTransaction([row], [row with { Amount = D(-60) }, row with { Amount = D(-40), CategoryId = Dining }]);

        var moves = Moves(s, change);

        Assert.Equal([new AllocationShift(Nov, Groceries, D(-40)), new AllocationShift(Nov, Dining, D(40))], moves.OrderBy(m => m.CategoryId));
        AssertPastUnchanged(s, Applied(s, moves, change));
    }

    [Fact]
    public void A_transfer_s_cash_leg_moved_to_another_category_moves_the_allocation()
    {
        var s = Cast().Income(Cash, Nov1, 1000).Allocate(Nov, Groceries, 300).Transfer(Cash, House, Nov15, 200, Groceries);
        var legs = s.Entries.Where(e => e.TransferAccountId is not null).ToList();
        var change = new ChangedTransaction(legs, legs.Select(l => l with { CategoryId = Dining }).ToList());

        var moves = Moves(s, change);

        Assert.Equal([new AllocationShift(Nov, Groceries, D(-200)), new AllocationShift(Nov, Dining, D(200))], moves.OrderBy(m => m.CategoryId));
        AssertPastUnchanged(s, Applied(s, moves, change));
    }

    [Fact]
    public void Card_spending_moved_to_another_category_moves_the_allocation()
    {
        var s = Cast().Income(Cash, Nov1, 1000).Allocate(Nov, Groceries, 300).Allocate(Nov, Dining, 10);
        var spend = new LedgerEntry(Nov15, CardA, D(-80), Groceries);
        s.Entries.Add(spend);
        var change = new ChangedTransaction([spend], [spend with { CategoryId = Dining }]);

        var moves = Moves(s, change);

        Assert.Equal([new AllocationShift(Nov, Groceries, D(-80)), new AllocationShift(Nov, Dining, D(80))], moves.OrderBy(m => m.CategoryId));
        AssertPastUnchanged(s, Applied(s, moves, change));
    }

    [Fact]
    public void Card_spending_that_left_its_old_category_overspent_moves_the_amount_and_keeps_every_Available_but_not_the_split()
    {
        // The owner's rule is the amount (an allocation equal to the spending moved). Where the old category ended the month
        // overspent by card, the overspending it keeps is no longer card spending, so it counts as cash overspending: every
        // category's Available is kept, the cash and credit split of that overspending is not (spec 2.4, the stated exception).
        var s = Cast().Income(Cash, Nov1, 1000).Allocate(Nov, Dining, 100);
        var spend = new LedgerEntry(Nov15, CardA, D(-80), Groceries);
        s.Entries.Add(spend);
        var change = new ChangedTransaction([spend], [spend with { CategoryId = Dining }]);

        var moves = Moves(s, change);
        var before = s.Run(Nov, Feb).Months.Single(m => m.Month == Nov);
        var after = Applied(s, moves, change).Run(Nov, Feb).Months.Single(m => m.Month == Nov);

        Assert.Equal([new AllocationShift(Nov, Groceries, D(-80)), new AllocationShift(Nov, Dining, D(80))], moves.OrderBy(m => m.CategoryId));
        foreach (var id in new[] { Groceries, Dining })
            Assert.Equal(before.Categories.Single(c => c.CategoryId == id).Available, after.Categories.Single(c => c.CategoryId == id).Available);
        Assert.Equal(D(80), before.Categories.Single(c => c.CategoryId == Groceries).CreditOverspent);
        Assert.Equal(D(80), after.Categories.Single(c => c.CategoryId == Groceries).CashOverspent);
    }

    [Fact]
    public void Moves_of_several_transactions_in_one_month_add_up_per_category()
    {
        var s = Cast().Income(Cash, Nov1, 1000).Allocate(Nov, Groceries, 300);
        var one = new LedgerEntry(Nov15, Cash, D(-80), Groceries);
        var two = new LedgerEntry(Nov1, Cash, D(-20), Groceries);
        var other = new LedgerEntry(Nov1.AddMonths(-1), Cash, D(-5), Fuel);
        s.Entries.AddRange([one, two, other]);
        var changes = new[]
        {
            new ChangedTransaction([one], [one with { CategoryId = Dining }]),
            new ChangedTransaction([two], [two with { CategoryId = Dining }]),
            new ChangedTransaction([other], [other with { CategoryId = Dining }]),
        };

        var moves = Moves(s, changes);

        Assert.Equal([
            new AllocationShift(Nov.AddMonths(-1), Fuel, D(-5)), new AllocationShift(Nov.AddMonths(-1), Dining, D(5)),
            new AllocationShift(Nov, Groceries, D(-100)), new AllocationShift(Nov, Dining, D(100)),
        ], moves.OrderBy(m => m.Month).ThenBy(m => m.CategoryId));
        AssertPastUnchanged(s, Applied(s, moves, changes));
    }

    [Fact]
    public void A_transaction_left_as_it_was_moves_nothing()
    {
        var s = Cast();
        var row = new LedgerEntry(Nov15, Cash, D(-80), Groceries);

        Assert.Empty(Moves(s, new ChangedTransaction([row], [row])));
    }
}
