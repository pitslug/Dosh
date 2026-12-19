using Budgeting.Engine.BudgetMaths;
using static Budgeting.Engine.Tests.BudgetMaths.Scenario;

namespace Budgeting.Engine.Tests.BudgetMaths;

/// <summary>
/// Past months' allocations follow a category change (owner, 5 December 2026; spec 2.4 "Moving the allocations too"). For every
/// month before this month, each changed transaction whose only change in that month is which categories (or income) its money
/// sits on proposes, per category, an allocation equal to the spending moved: taken from the old category and given to the new
/// one. The plan keeps a month's moves only when the calculation proves them neutral: with them, every month's Unallocated and
/// every category's Available (payment categories included) are what they would be had that month's rows not changed category.
/// Any other month is left out. Every case checks the whole run, every month through the last, and runs through
/// <see cref="Scenario.Run"/>, which checks conservation.
/// </summary>
public class CategoryChangeMovesTests
{
    private static readonly Guid Dining = Id(0x105);
    private static readonly YearMonth Oct = new(2026, 10);
    private static readonly YearMonth Sep = new(2026, 9);

    private static Scenario Cast()
    {
        var s = new Scenario();
        s.Categories.Add(new Category(Dining, CategoryKind.Normal));
        return s;
    }

    /// <summary>The budget as stored, less the entries the changes found: what the write leaves alone.</summary>
    private static BudgetInputs Untouched(Scenario s, ChangedTransaction[] changes)
    {
        var entries = s.Entries.ToList();
        foreach (var e in changes.SelectMany(c => c.Before)) entries.Remove(e);
        return new BudgetInputs(s.Accounts, s.Categories, s.Allocations, entries);
    }

    private static MovesPlan Plan(Scenario s, params ChangedTransaction[] changes) => CategoryChangeMoves.Plan(Untouched(s, changes), changes, Dec);

    /// <summary>The budget after the write: every change made, and the plan's moves added as allocations.</summary>
    private static Scenario Applied(Scenario s, MovesPlan plan, params ChangedTransaction[] changes)
    {
        var after = Cast();
        after.Entries.AddRange(Untouched(s, changes).Entries);
        after.Entries.AddRange(changes.SelectMany(c => c.After));
        after.Allocations.AddRange(s.Allocations);
        after.Allocations.AddRange(plan.Shifts.Select(m => new Allocation(m.Month, m.CategoryId, m.Change)));
        return after;
    }

    /// <summary>Every month of the run, through the last: Unallocated, and every category's Available, payment categories included.</summary>
    private static string Figures(Scenario s)
    {
        var result = s.Run(Sep, Feb);
        return string.Join("\n", result.Months.SelectMany(m =>
            new[] { $"{m.Month} U={m.Unallocated}" }.Concat(m.Categories.OrderBy(c => c.CategoryId).Select(c => $"  {c.CategoryId} {c.Available}"))));
    }

    /// <summary>Every figure of a month, each category's included.</summary>
    private static string Whole(BudgetMonth m) => m + " " + string.Join(" ", m.Categories.OrderBy(c => c.CategoryId).Select(c => c.ToString()));

    private static void AssertUnchanged(Scenario before, Scenario after) => Assert.Equal(Figures(before), Figures(after));

    [Fact]
    public void Cash_spending_moved_to_another_category_in_a_past_month_moves_the_same_amount_of_allocation()
    {
        var s = Cast().Income(Cash, Nov1, 1000).Allocate(Nov, Groceries, 300).Allocate(Nov, Dining, 100);
        var spend = new LedgerEntry(Nov15, Cash, D(-80), Groceries);
        s.Entries.Add(spend);
        var change = new ChangedTransaction([spend], [spend with { CategoryId = Dining }]);

        var plan = Plan(s, change);

        Assert.Equal([new AllocationShift(Nov, Groceries, D(-80)), new AllocationShift(Nov, Dining, D(80))], plan.Shifts.OrderBy(m => m.CategoryId));
        Assert.Empty(plan.LeftOut);
        AssertUnchanged(s, Applied(s, plan, change));
    }

    [Fact]
    public void A_row_in_this_month_or_later_moves_no_allocation()
    {
        var s = Cast().Income(Cash, Nov1, 1000).Allocate(Dec, Groceries, 300);
        var thisMonth = new LedgerEntry(Dec10, Cash, D(-80), Groceries);
        var later = new LedgerEntry(Jan10, Cash, D(-20), Groceries);
        s.Entries.AddRange([thisMonth, later]);

        var plan = Plan(s, new ChangedTransaction([thisMonth], [thisMonth with { CategoryId = Dining }]),
            new ChangedTransaction([later], [later with { CategoryId = Dining }]));

        Assert.Empty(plan.Shifts);
        Assert.Empty(plan.LeftOut);
    }

    [Fact]
    public void Spending_moved_to_income_takes_the_allocation_back_from_the_old_category_only()
    {
        var s = Cast().Income(Cash, Nov1, 1000).Allocate(Nov, Groceries, 300);
        var row = new LedgerEntry(Nov15, Cash, D(-80), Groceries);
        s.Entries.Add(row);
        var change = new ChangedTransaction([row], [row with { CategoryId = null, IsIncome = true }]);

        var plan = Plan(s, change);

        Assert.Equal([new AllocationShift(Nov, Groceries, D(-80))], plan.Shifts);
        AssertUnchanged(s, Applied(s, plan, change));
    }

    [Fact]
    public void Income_moved_to_a_category_lowers_that_category_s_allocation_by_the_money_that_came_in()
    {
        var s = Cast().Income(Cash, Nov1, 1000).Allocate(Nov, Groceries, 300);
        var refund = new LedgerEntry(Nov15, Cash, D(40), IsIncome: true);
        s.Entries.Add(refund);
        var change = new ChangedTransaction([refund], [refund with { IsIncome = false, CategoryId = Groceries }]);

        var plan = Plan(s, change);

        Assert.Equal([new AllocationShift(Nov, Groceries, D(-40))], plan.Shifts);
        AssertUnchanged(s, Applied(s, plan, change));
    }

    [Fact]
    public void An_uncategorised_row_given_a_category_moves_no_allocation_since_no_category_held_any()
    {
        var s = Cast().Income(Cash, Nov1, 1000).Allocate(Nov, Groceries, 300);
        var row = new LedgerEntry(Nov15, Cash, D(-80));
        s.Entries.Add(row);

        var plan = Plan(s, new ChangedTransaction([row], [row with { CategoryId = Groceries }]));

        Assert.Empty(plan.Shifts);
        Assert.Empty(plan.LeftOut);
    }

    [Fact]
    public void A_change_that_also_moves_the_date_or_the_amount_moves_no_allocation()
    {
        var s = Cast().Income(Cash, Nov1, 1000).Allocate(Nov, Groceries, 300);
        var row = new LedgerEntry(Nov15, Cash, D(-80), Groceries);
        s.Entries.Add(row);

        Assert.Empty(Plan(s, new ChangedTransaction([row], [row with { CategoryId = Dining, Amount = D(-90) }])).Shifts);
        Assert.Empty(Plan(s, new ChangedTransaction([row], [row with { CategoryId = Dining, Date = Nov1.AddMonths(-1) }])).Shifts);
    }

    [Fact]
    public void A_change_that_also_moves_the_row_to_another_account_moves_no_allocation()
    {
        // The same month and amount on another cash account: the totals match, but the row is not the same row.
        var s = Cast().Income(Cash, Nov1, 1000).Allocate(Nov, Groceries, 300);
        var row = new LedgerEntry(Nov15, Cash, D(-80), Groceries);
        s.Entries.Add(row);

        var plan = Plan(s, new ChangedTransaction([row], [row with { CategoryId = Dining, AccountId = Savings }]));

        Assert.Empty(plan.Shifts);
        Assert.Empty(plan.LeftOut);
    }

    [Fact]
    public void A_row_split_across_categories_moves_each_line_s_part()
    {
        var s = Cast().Income(Cash, Nov1, 1000).Allocate(Nov, Groceries, 300).Allocate(Nov, Dining, 50);
        var row = new LedgerEntry(Nov15, Cash, D(-100), Groceries);
        s.Entries.Add(row);
        var change = new ChangedTransaction([row], [row with { Amount = D(-60) }, row with { Amount = D(-40), CategoryId = Dining }]);

        var plan = Plan(s, change);

        Assert.Equal([new AllocationShift(Nov, Groceries, D(-40)), new AllocationShift(Nov, Dining, D(40))], plan.Shifts.OrderBy(m => m.CategoryId));
        AssertUnchanged(s, Applied(s, plan, change));
    }

    [Fact]
    public void A_transfer_s_cash_leg_moved_to_another_category_moves_the_allocation()
    {
        var s = Cast().Income(Cash, Nov1, 1000).Allocate(Nov, Groceries, 300).Transfer(Cash, House, Nov15, 200, Groceries);
        var legs = s.Entries.Where(e => e.TransferAccountId is not null).ToList();
        var change = new ChangedTransaction(legs, legs.Select(l => l with { CategoryId = Dining }).ToList());

        var plan = Plan(s, change);

        Assert.Equal([new AllocationShift(Nov, Groceries, D(-200)), new AllocationShift(Nov, Dining, D(200))], plan.Shifts.OrderBy(m => m.CategoryId));
        AssertUnchanged(s, Applied(s, plan, change));
    }

    [Fact]
    public void Card_spending_moved_to_another_category_moves_the_allocation()
    {
        var s = Cast().Income(Cash, Nov1, 1000).Allocate(Nov, Groceries, 300).Allocate(Nov, Dining, 10);
        var spend = new LedgerEntry(Nov15, CardA, D(-80), Groceries);
        s.Entries.Add(spend);
        var change = new ChangedTransaction([spend], [spend with { CategoryId = Dining }]);

        var plan = Plan(s, change);

        Assert.Equal([new AllocationShift(Nov, Groceries, D(-80)), new AllocationShift(Nov, Dining, D(80))], plan.Shifts.OrderBy(m => m.CategoryId));
        Assert.Empty(plan.LeftOut);
        AssertUnchanged(s, Applied(s, plan, change));
    }

    [Fact]
    public void Card_spending_moved_out_of_a_category_it_left_overspent_leaves_that_month_out()
    {
        // Groceries holds nothing and is overspent by the card's 80.00: that is debt, not cash overspending. Moving the allocation
        // with it would leave Groceries short in cash, so 80.00 more would reach the card's payment category and the next month's
        // Unallocated would fall by 80.00. The month is left out and nothing moves.
        var s = Cast().Income(Cash, Nov1, 1000).Allocate(Nov, Dining, 100);
        var spend = new LedgerEntry(Nov15, CardA, D(-80), Groceries);
        s.Entries.Add(spend);
        var change = new ChangedTransaction([spend], [spend with { CategoryId = Dining }]);

        var plan = Plan(s, change);

        Assert.Empty(plan.Shifts);
        Assert.Equal([Nov], plan.LeftOut);
    }

    [Fact]
    public void Card_spending_moved_into_a_category_overspent_in_cash_leaves_that_month_out()
    {
        // Dining holds nothing and is overspent by 50.00 in cash; Groceries holds 200.00 and 100.00 of card spending. Moving the
        // card row to Dining with its allocation would turn Dining's cash overspending into money for the card: the payment
        // category would hold 50.00 less and the next month's Unallocated 50.00 more. The month is left out.
        var s = Cast().Income(Cash, new DateOnly(2026, 10, 1), 1000).Allocate(Oct, Groceries, 200);
        s.Entries.Add(new LedgerEntry(new DateOnly(2026, 10, 5), Cash, D(-50), Dining));
        var card = new LedgerEntry(new DateOnly(2026, 10, 15), CardA, D(-100), Groceries);
        s.Entries.Add(card);
        var change = new ChangedTransaction([card], [card with { CategoryId = Dining }]);

        var plan = Plan(s, change);

        Assert.Empty(plan.Shifts);
        Assert.Equal([Oct], plan.LeftOut);
    }

    [Fact]
    public void A_month_left_out_keeps_the_other_months_moves_and_they_change_nothing()
    {
        // October's card move would change figures; November's cash move would not: November's is kept on its own.
        var s = Cast().Income(Cash, new DateOnly(2026, 10, 1), 1000).Allocate(Oct, Dining, 100).Allocate(Nov, Groceries, 300);
        var october = new LedgerEntry(new DateOnly(2026, 10, 15), CardA, D(-80), Groceries);
        var november = new LedgerEntry(Nov15, Cash, D(-60), Groceries);
        s.Entries.AddRange([october, november]);
        var changes = new[]
        {
            new ChangedTransaction([october], [october with { CategoryId = Dining }]),
            new ChangedTransaction([november], [november with { CategoryId = Dining }]),
        };

        var plan = Plan(s, changes);

        Assert.Equal([Oct], plan.LeftOut);
        Assert.Equal([new AllocationShift(Nov, Groceries, D(-60)), new AllocationShift(Nov, Dining, D(60))], plan.Shifts.OrderBy(m => m.CategoryId));
        // With October's change made and nothing moved for it, November's moves change nothing.
        var octoberOnly = Applied(s, new MovesPlan([], []), changes[0]);
        AssertUnchanged(octoberOnly, Applied(s, plan, changes));
    }

    [Fact]
    public void An_excluded_month_is_neither_moved_nor_verified_nor_left_out_and_the_rest_are_verified_without_it()
    {
        // The caller excludes October (a move the write would refuse): its row still changes, nothing moves for it, it is not
        // tried with the other months, and it is the caller's to report. November's moves are proven with October's change made.
        var s = Cast().Income(Cash, new DateOnly(2026, 10, 1), 1000).Allocate(Oct, Dining, 100).Allocate(Nov, Groceries, 300);
        var october = new LedgerEntry(new DateOnly(2026, 10, 15), CardA, D(-80), Groceries);
        var november = new LedgerEntry(Nov15, Cash, D(-60), Groceries);
        s.Entries.AddRange([october, november]);
        var changes = new[]
        {
            new ChangedTransaction([october], [october with { CategoryId = Dining }]),
            new ChangedTransaction([november], [november with { CategoryId = Dining }]),
        };
        var proposal = CategoryChangeMoves.Propose(s.Accounts, s.Categories, changes, Dec);
        Assert.Equal([Oct, Nov], proposal.Proposed.Select(p => p.Month).Distinct());

        var plan = CategoryChangeMoves.Verify(proposal, Untouched(s, changes), excluded: new HashSet<YearMonth> { Oct });

        Assert.Empty(plan.LeftOut);
        Assert.Equal([new AllocationShift(Nov, Groceries, D(-60)), new AllocationShift(Nov, Dining, D(60))], plan.Shifts.OrderBy(m => m.CategoryId));
        AssertUnchanged(Applied(s, new MovesPlan([], []), changes[0]), Applied(s, plan, changes));
        // Excluding a month that passes leaves it out of the plan just the same.
        var cashOnly = CategoryChangeMoves.Verify(proposal, Untouched(s, changes), excluded: new HashSet<YearMonth> { Nov });
        Assert.DoesNotContain(cashOnly.Shifts, m => m.Month == Nov);
    }

    [Fact]
    public void Moves_of_several_transactions_in_one_month_add_up_per_category()
    {
        var s = Cast().Income(Cash, new DateOnly(2026, 10, 1), 1000).Allocate(Nov, Groceries, 300).Allocate(Oct, Fuel, 50);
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

        var plan = Plan(s, changes);

        Assert.Equal([
            new AllocationShift(Oct, Fuel, D(-5)), new AllocationShift(Oct, Dining, D(5)),
            new AllocationShift(Nov, Groceries, D(-100)), new AllocationShift(Nov, Dining, D(100)),
        ], plan.Shifts.OrderBy(m => m.Month).ThenBy(m => m.CategoryId));
        AssertUnchanged(s, Applied(s, plan, changes));
    }

    // ---- Cost ----

    [Fact]
    public void Moves_in_several_months_that_pass_together_are_verified_with_two_calculations()
    {
        var s = Cast().Income(Cash, new DateOnly(2026, 9, 1), 3000).Allocate(Sep, Groceries, 300).Allocate(Oct, Groceries, 300).Allocate(Nov, Groceries, 300);
        var rows = new[] { new DateOnly(2026, 9, 10), new DateOnly(2026, 10, 10), Nov15 }.Select(d => new LedgerEntry(d, Cash, D(-50), Groceries)).ToList();
        s.Entries.AddRange(rows);
        var changes = rows.Select(r => new ChangedTransaction([r], [r with { CategoryId = Dining }])).ToArray();

        var plan = CategoryChangeMoves.Plan(Untouched(s, changes), changes, Dec, out var calculations);

        Assert.Equal(6, plan.Shifts.Count);
        Assert.Equal(2, calculations);
        AssertUnchanged(s, Applied(s, plan, changes));
    }

    [Fact]
    public void Only_when_the_months_together_change_a_figure_are_they_tried_one_at_a_time()
    {
        var s = Cast().Income(Cash, new DateOnly(2026, 10, 1), 1000).Allocate(Oct, Dining, 100).Allocate(Nov, Groceries, 300);
        var october = new LedgerEntry(new DateOnly(2026, 10, 15), CardA, D(-80), Groceries);
        var november = new LedgerEntry(Nov15, Cash, D(-60), Groceries);
        s.Entries.AddRange([october, november]);
        var changes = new[]
        {
            new ChangedTransaction([october], [october with { CategoryId = Dining }]),
            new ChangedTransaction([november], [november with { CategoryId = Dining }]),
        };

        var plan = CategoryChangeMoves.Plan(Untouched(s, changes), changes, Dec, out var calculations);

        Assert.Equal([Oct], plan.LeftOut);
        // Two for the months together; the one-at-a-time trials then work month by month, with no whole calculation of their own.
        Assert.Equal(2, calculations);
    }

    [Fact]
    public void Nothing_proposed_needs_no_budget_and_no_calculation()
    {
        var s = Cast();
        var row = new LedgerEntry(Dec10, Cash, D(-80), Groceries);

        var proposal = CategoryChangeMoves.Propose(s.Accounts, s.Categories, [new ChangedTransaction([row], [row with { CategoryId = Dining }])], Dec);
        var plan = CategoryChangeMoves.Verify(proposal, new BudgetInputs(s.Accounts, s.Categories, [], []), out int calculations);

        Assert.True(proposal.IsEmpty);
        Assert.Empty(plan.Shifts);
        Assert.Equal(0, calculations);
    }

    [Fact]
    public void A_budget_prepared_once_and_added_to_gives_exactly_what_preparing_it_whole_gives()
    {
        // The untouched entries include one leg of a transfer whose other leg is added: that preparation classifies everything again.
        var s = Cast().Income(Cash, new DateOnly(2026, 10, 1), 1000).Allocate(Oct, Groceries, 100).Allocate(Nov, Dining, 40).Allocate(Sep, Fuel, 25);
        s.Entries.Add(new LedgerEntry(new DateOnly(2026, 10, 5), CardA, D(-120), Groceries));
        var pair = Guid.NewGuid();
        var cashLeg = new LedgerEntry(Nov15, Cash, D(-70), null, CardA, TransferPairId: pair);
        var cardLeg = new LedgerEntry(Nov15, CardA, D(70), null, Cash, TransferPairId: pair);
        s.Entries.Add(cashLeg);
        var baseInputs = s.Inputs();
        var added = new List<LedgerEntry> { cardLeg, new(Nov15, Cash, D(-30), Dining) };
        var allocations = new List<Allocation> { new(Oct, Groceries, D(-100)), new(Nov, Dining, D(10)), new(Sep, Fuel, D(-25)) };

        var partial = new BudgetCalculator.Partial(baseInputs, added).With(added, allocations);
        var whole = BudgetCalculator.Prepare(baseInputs with
        {
            Entries = baseInputs.Entries.Concat(added).ToList(),
            // Groceries' October and Fuel's September net to zero, which is no row: September is then no data month.
            Allocations = [new(Nov, Dining, D(50))],
        });

        Assert.Equal(whole.DataMonths, partial.DataMonths);
        Assert.Equal(whole.Calculate(Oct, Dec).Months.Select(Whole), partial.Calculate(Oct, Dec).Months.Select(Whole));
        // Without the shared pair id, the base's classification is reused, and the answer is the same.
        var plain = new LedgerEntry(Nov15, Cash, D(-30), Dining);
        var reused = new BudgetCalculator.Partial(baseInputs, [plain]).With([plain], []);
        var wholePlain = BudgetCalculator.Prepare(baseInputs with { Entries = baseInputs.Entries.Append(plain).ToList() });
        Assert.Equal(wholePlain.Calculate(Oct, Dec).Months.Select(Whole), reused.Calculate(Oct, Dec).Months.Select(Whole));
    }

    [Fact]
    public void One_budget_prepared_once_gives_the_whole_answer_on_every_preparation_from_it()
    {
        // Two preparations from one instance, each adding to the same month and category as the base: a preparation that wrote
        // into the base's sums (a shallow copy) would carry the first one's entries into the second.
        var s = Cast().Income(Cash, new DateOnly(2026, 10, 1), 1000).Allocate(Oct, Groceries, 100);
        s.Entries.Add(new LedgerEntry(new DateOnly(2026, 10, 5), Cash, D(-40), Groceries));
        s.Entries.Add(new LedgerEntry(new DateOnly(2026, 10, 6), CardA, D(-30), Groceries));
        var baseInputs = s.Inputs();
        var first = new List<LedgerEntry> { new(new DateOnly(2026, 10, 9), Cash, D(-20), Groceries), new(new DateOnly(2026, 10, 9), CardA, D(-15), Groceries) };
        var second = new List<LedgerEntry> { new(new DateOnly(2026, 10, 12), Cash, D(-5), Dining) };
        var partial = new BudgetCalculator.Partial(baseInputs, first.Concat(second));

        foreach (var added in new[] { first, second, first })
        {
            var once = partial.With(added, []);
            var whole = BudgetCalculator.Prepare(baseInputs with { Entries = baseInputs.Entries.Concat(added).ToList() });
            Assert.Equal(whole.Calculate(Oct, Dec).Months.Select(Whole), once.Calculate(Oct, Dec).Months.Select(Whole));
        }
    }

    [Fact]
    public void A_transaction_left_as_it_was_moves_nothing()
    {
        var s = Cast();
        var row = new LedgerEntry(Nov15, Cash, D(-80), Groceries);
        s.Entries.Add(row);

        var plan = Plan(s, new ChangedTransaction([row], [row]));

        Assert.Empty(plan.Shifts);
        Assert.Empty(plan.LeftOut);
    }
}
