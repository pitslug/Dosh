using Budgeting.Engine.BudgetMaths;
using static Budgeting.Engine.Tests.BudgetMaths.Scenario;

namespace Budgeting.Engine.Tests.BudgetMaths;

public class CategoryRollupTests
{
    private static readonly Guid Gas = Id(0x105);
    private static readonly Guid BillsGroup = Id(0x501);

    private static CategoryMonth Row(Guid id, long carry, long allocated, long activity, long cashOver = 0, long creditOver = 0) =>
        new(id, D(carry), D(allocated), D(activity), D(carry + allocated + activity), D(cashOver), D(creditOver), Money.Zero, Money.Zero);

    [Fact]
    public void A_parent_is_the_sum_of_its_leaves_and_a_grandparent_the_sum_of_everything_under_it()
    {
        var leaves = new[]
        {
            Row(Power, 10, 100, -150, cashOver: 40),
            Row(Gas, 5, 50, -20),
            Row(Groceries, 0, 300, -100),
        };
        var parentOf = new Dictionary<Guid, Guid>
        {
            [Power] = Utilities,
            [Gas] = Utilities,
            [Utilities] = BillsGroup,
            [Groceries] = BillsGroup,
        };

        var rolled = CategoryRollup.Rollup(leaves, parentOf);

        var utilities = rolled[Utilities];
        Assert.Equal(D(15), utilities.Carry);
        Assert.Equal(D(150), utilities.Allocated);
        Assert.Equal(D(-170), utilities.Activity);
        Assert.Equal(D(-5), utilities.Available);
        Assert.Equal(D(40), utilities.CashOverspent);

        Assert.Equal(D(195), rolled[BillsGroup].Available);
        Assert.Equal(leaves[0], rolled[Power]); // leaves come back unchanged
    }

    [Fact]
    public void Figures_for_a_category_that_is_itself_a_parent_throw()
    {
        var leaves = new[] { Row(Power, 0, 1, 0), Row(Utilities, 0, 1, 0) };
        var parentOf = new Dictionary<Guid, Guid> { [Power] = Utilities };

        Assert.Throws<ArgumentException>(() => CategoryRollup.Rollup(leaves, parentOf));
    }

    [Fact]
    public void A_cycle_in_the_parent_map_throws()
    {
        var leaves = new[] { Row(Power, 0, 1, 0) };
        var parentOf = new Dictionary<Guid, Guid> { [Power] = Utilities, [Utilities] = BillsGroup, [BillsGroup] = Utilities };

        Assert.Throws<ArgumentException>(() => CategoryRollup.Rollup(leaves, parentOf));
    }

    [Fact]
    public void Duplicate_leaf_rows_throw()
    {
        var leaves = new[] { Row(Power, 0, 1, 0), Row(Power, 0, 2, 0) };

        Assert.Throws<ArgumentException>(() => CategoryRollup.Rollup(leaves, new Dictionary<Guid, Guid>()));
    }
}
