using Budgeting.Api.Accounts;
using Budgeting.Api.Categories;
using Budgeting.Api.Transactions;

namespace Budgeting.Api.Tests.Transactions;

/// <summary>
/// The one set of shape rules (SPEC 4.11), checked as a pure function: what each caller may write, and the rule that
/// refuses what it may not. The hand-entry, edit and ingest tests that existed before the rules moved still run
/// unchanged through the API.
/// </summary>
public class TransactionShapeTests
{
    private static readonly ShapeAccount Cash = new(Guid.NewGuid(), "Everyday", AccountGroup.Cash, false);
    private static readonly ShapeAccount Savings = new(Guid.NewGuid(), "Savings", AccountGroup.Cash, false);
    private static readonly ShapeAccount Card = new(Guid.NewGuid(), "Card", AccountGroup.Credit, false);
    private static readonly ShapeAccount Card2 = new(Guid.NewGuid(), "Second Card", AccountGroup.Credit, false);
    private static readonly ShapeAccount Loan = new(Guid.NewGuid(), "Car Loan", AccountGroup.Loan, false);
    private static readonly ShapeAccount House = new(Guid.NewGuid(), "House", AccountGroup.Tracking, false);
    private static readonly ShapeAccount Closed = new(Guid.NewGuid(), "Old Account", AccountGroup.Cash, true);

    private static readonly ShapeCategory Groceries = new(Guid.NewGuid(), "Groceries", CategoryKind.Normal, false);
    private static readonly ShapeCategory Fuel = new(Guid.NewGuid(), "Fuel", CategoryKind.Normal, false);
    private static readonly ShapeCategory CardPayment = new(Guid.NewGuid(), "Card", CategoryKind.CardPayment, false);
    private static readonly ShapeCategory LoanPayment = new(Guid.NewGuid(), "Car Loan", CategoryKind.LoanPayment, false);
    private static readonly ShapeCategory Holidays = new(Guid.NewGuid(), "Holidays", CategoryKind.Normal, true);

    private static readonly Dictionary<Guid, ShapeAccount> Accounts =
        new[] { Cash, Savings, Card, Card2, Loan, House, Closed }.ToDictionary(a => a.Id);

    private static readonly Dictionary<Guid, ShapeCategory> Categories =
        new[] { Groceries, Fuel, CardPayment, LoanPayment, Holidays }.ToDictionary(c => c.Id);

    private static readonly ShapeExisting UnclearedRow = new(Cash.Id, null, TransactionState.Uncleared, false);
    private static readonly ShapeExisting ClearedRow = new(Cash.Id, null, TransactionState.Cleared, false);

    private static ShapeDraft Row(ShapeAccount account, Guid? category = null, bool income = false,
        TransactionState state = TransactionState.Cleared, ShapeAccount? transfer = null, IReadOnlyList<SplitInput>? splits = null,
        long amount = -1000, bool startingBalance = false, OtherLeg? otherLeg = null) =>
        new(account.Id, transfer?.Id, amount, category, income, state, splits, startingBalance)
        {
            OtherLeg = otherLeg ?? (transfer is null ? OtherLeg.None : OtherLeg.JudgedOnItsOwn),
        };

    private static ShapeRule? Rule(ShapeDraft draft, ShapeMode mode, ShapeExisting? existing = null) =>
        TransactionShape.Check(draft, mode, Accounts, Categories, existing)?.Rule;

    /// <summary>Every mode: a cash purchase with a category is fine (ingest only ever writes it uncleared).</summary>
    [Fact]
    public void A_categorised_purchase_is_accepted_by_every_caller()
    {
        Assert.Null(Rule(Row(Cash, Groceries.Id), ShapeMode.HandNew));
        Assert.Null(Rule(Row(Cash, Groceries.Id), ShapeMode.HandEdit, ClearedRow));
        Assert.Null(Rule(Row(Cash, Groceries.Id, state: TransactionState.Uncleared), ShapeMode.Ingest));
        Assert.Null(Rule(Row(Cash, Groceries.Id, state: TransactionState.Reconciled), ShapeMode.Import));
    }

    [Fact]
    public void An_uncategorised_uncleared_row_is_refused_by_hand_but_may_wait_when_edited_ingested_or_imported()
    {
        var draft = Row(Cash, state: TransactionState.Uncleared);
        Assert.Equal(ShapeRule.CategoryRequired, Rule(draft, ShapeMode.HandNew));
        Assert.Null(Rule(draft, ShapeMode.HandEdit, UnclearedRow));
        Assert.Null(Rule(draft, ShapeMode.Ingest));
        Assert.Null(Rule(draft, ShapeMode.Import));
    }

    [Fact]
    public void An_uncategorised_cleared_row_is_refused_by_every_caller()
    {
        var draft = Row(Cash);
        Assert.Equal(ShapeRule.CategoryRequired, Rule(draft, ShapeMode.HandNew));
        Assert.Equal(ShapeRule.ClearedNeedsCategory, Rule(draft, ShapeMode.HandEdit, ClearedRow));
        Assert.Equal(ShapeRule.IngestNotUncleared, Rule(draft, ShapeMode.Ingest));
        Assert.Equal(ShapeRule.ClearedNeedsCategory, Rule(draft, ShapeMode.Import));
        Assert.Equal(ShapeRule.ClearedNeedsCategory, Rule(Row(Cash, state: TransactionState.Reconciled), ShapeMode.Import));
    }

    [Fact]
    public void Ingest_writes_only_uncleared_rows()
    {
        Assert.Equal(ShapeRule.IngestNotUncleared, Rule(Row(Cash, Groceries.Id), ShapeMode.Ingest));
    }

    [Fact]
    public void A_system_row_may_stay_cleared_without_a_category_when_edited_or_imported()
    {
        var balancing = new ShapeExisting(Card.Id, null, TransactionState.Cleared, MayBeUncategorised: true);
        Assert.Null(Rule(Row(Card), ShapeMode.HandEdit, balancing));
        Assert.Null(Rule(Row(Card), ShapeMode.Import, balancing));
    }

    [Fact]
    public void An_imported_starting_balance_needs_no_category_but_may_not_have_one_or_be_income()
    {
        Assert.Null(Rule(Row(Cash, amount: 50000, startingBalance: true), ShapeMode.Import));
        Assert.Null(Rule(Row(Card, amount: -50000, startingBalance: true, state: TransactionState.Reconciled), ShapeMode.Import));
        Assert.Equal(ShapeRule.StartingBalanceShape, Rule(Row(Cash, Groceries.Id, startingBalance: true), ShapeMode.Import));
        Assert.Equal(ShapeRule.StartingBalanceShape, Rule(Row(Cash, income: true, amount: 50000, startingBalance: true), ShapeMode.Import));
        Assert.Equal(ShapeRule.StartingBalanceShape, Rule(Row(Cash, transfer: Savings, startingBalance: true), ShapeMode.Import));
    }

    [Theory]
    [InlineData(ShapeMode.HandNew)]
    [InlineData(ShapeMode.Import)]
    public void Income_lands_only_on_a_cash_account(ShapeMode mode)
    {
        Assert.Null(Rule(Row(Cash, income: true, amount: 300000), mode));
        Assert.Equal(ShapeRule.IncomeNotOnCash, Rule(Row(Card, income: true, amount: 300000), mode));
        Assert.Equal(ShapeRule.IncomeNotOnCash, Rule(Row(Loan, income: true, amount: 300000), mode));
        Assert.Equal(ShapeRule.IncomeWithCategory, Rule(Row(Cash, Groceries.Id, income: true, amount: 300000), mode));
    }

    [Theory]
    [InlineData(ShapeMode.HandNew)]
    [InlineData(ShapeMode.Import)]
    public void Card_spending_takes_only_a_normal_leaf_category(ShapeMode mode)
    {
        Assert.Null(Rule(Row(Card, Groceries.Id), mode));
        Assert.Equal(ShapeRule.PaymentCategoryOnCard, Rule(Row(Card, CardPayment.Id), mode));
        Assert.Equal(ShapeRule.PaymentCategoryOnCard, Rule(Row(Card, LoanPayment.Id), mode));
        Assert.Equal(ShapeRule.CategoryHasItems, Rule(Row(Cash, Holidays.Id), mode));
        Assert.Equal(ShapeRule.CategoryNotFound, Rule(Row(Cash, Guid.NewGuid()), mode));
        Assert.Null(Rule(Row(Cash, LoanPayment.Id), mode));
    }

    [Theory]
    [InlineData(ShapeMode.HandNew)]
    [InlineData(ShapeMode.Import)]
    public void A_card_transfers_only_with_cash_or_another_card(ShapeMode mode)
    {
        Assert.Null(Rule(Row(Cash, transfer: Card), mode));
        Assert.Null(Rule(Row(Card, transfer: Card2), mode));
        Assert.Equal(ShapeRule.TransferNotAllowed, Rule(Row(Card, transfer: Loan), mode));
        Assert.Equal(ShapeRule.TransferNotAllowed, Rule(Row(House, transfer: Card), mode));
        Assert.Equal(ShapeRule.TransferToSameAccount, Rule(Row(Cash, transfer: Cash), mode));
        Assert.Equal(ShapeRule.TransferAccountNotFound, Rule(new ShapeDraft(Cash.Id, Guid.NewGuid(), -1, null, false, TransactionState.Cleared, null) { OtherLeg = OtherLeg.StartsUncleared }, mode));
    }

    [Fact]
    public void Only_a_transfer_with_a_loan_or_tracking_account_takes_a_category_and_then_needs_one_unless_uncleared_on_import()
    {
        Assert.Equal(ShapeRule.TransferWithoutEffectCategorised, Rule(Row(Cash, Groceries.Id, transfer: Savings), ShapeMode.Import));
        Assert.Equal(ShapeRule.TransferWithoutEffectCategorised, Rule(Row(Card, income: true, transfer: Cash), ShapeMode.HandNew));
        Assert.Null(Rule(Row(Cash, LoanPayment.Id, transfer: Loan), ShapeMode.Import));
        Assert.Null(Rule(Row(House, Groceries.Id, transfer: Cash), ShapeMode.Import));
        Assert.Null(Rule(Row(Cash, income: true, amount: 5000, transfer: Loan), ShapeMode.Import));
        Assert.Equal(ShapeRule.ClearedNeedsCategory, Rule(Row(Cash, transfer: Loan), ShapeMode.Import));
        Assert.Null(Rule(Row(Cash, transfer: Loan, state: TransactionState.Uncleared), ShapeMode.Import));
        Assert.Equal(ShapeRule.CategoryRequired, Rule(Row(Cash, transfer: Loan), ShapeMode.HandNew));
    }

    [Fact]
    public void A_plain_row_on_a_loan_needs_no_category_from_any_caller_in_any_state_but_a_transfer_with_cash_still_does()
    {
        var clearedLoanRow = new ShapeExisting(Loan.Id, null, TransactionState.Cleared, false);
        var unclearedLoanRow = new ShapeExisting(Loan.Id, null, TransactionState.Uncleared, false);
        Assert.Null(Rule(Row(Loan, amount: 2500000), ShapeMode.HandNew));
        Assert.Null(Rule(Row(Loan, state: TransactionState.Uncleared), ShapeMode.HandNew));
        Assert.Null(Rule(Row(Loan), ShapeMode.HandEdit, clearedLoanRow));
        Assert.Null(Rule(Row(Loan), ShapeMode.HandEdit, unclearedLoanRow));
        Assert.Null(Rule(Row(Loan, state: TransactionState.Uncleared), ShapeMode.Ingest));
        Assert.Null(Rule(Row(Loan), ShapeMode.Import));
        Assert.Null(Rule(Row(Loan, state: TransactionState.Reconciled), ShapeMode.Restore));
        // A category already on a loan row stays allowed.
        Assert.Null(Rule(Row(Loan, Groceries.Id), ShapeMode.HandNew));

        Assert.Equal(ShapeRule.CategoryRequired, Rule(Row(Loan, transfer: Cash, amount: 100000), ShapeMode.HandNew));
        Assert.Equal(ShapeRule.ClearedNeedsCategory, Rule(Row(Loan, transfer: Cash, amount: 100000), ShapeMode.Import));
        Assert.Equal(ShapeRule.CategoryRequired, Rule(Row(Card), ShapeMode.HandNew));
        Assert.Equal(ShapeRule.ClearedNeedsCategory, Rule(Row(Card), ShapeMode.Import));
    }

    [Theory]
    [InlineData(ShapeMode.HandNew)]
    [InlineData(ShapeMode.Import)]
    public void A_split_has_leaf_lines_that_add_up_and_nothing_else(ShapeMode mode)
    {
        SplitInput Line(Guid? category, long? amount, string? memo = null) => new(category, amount, memo);
        Assert.Null(Rule(Row(Cash, splits: [Line(Groceries.Id, -600), Line(Fuel.Id, -400)]), mode));
        Assert.Equal(ShapeRule.SplitLinesDoNotAddUp, Rule(Row(Cash, splits: [Line(Groceries.Id, -600), Line(Fuel.Id, -300)]), mode));
        Assert.Equal(ShapeRule.SplitLineWithoutCategory, Rule(Row(Cash, splits: [Line(null, -1000)]), mode));
        Assert.Equal(ShapeRule.SplitLineWithoutAmount, Rule(Row(Cash, splits: [Line(Groceries.Id, null)]), mode));
        Assert.Equal(ShapeRule.CategoryHasItems, Rule(Row(Cash, splits: [Line(Holidays.Id, -1000)]), mode));
        Assert.Equal(ShapeRule.PaymentCategoryOnCard, Rule(Row(Card, splits: [Line(CardPayment.Id, -1000)]), mode));
        Assert.Equal(ShapeRule.SplitLineMemoTooLong, Rule(Row(Cash, splits: [Line(Groceries.Id, -1000, new string('m', 1001))]), mode));
        Assert.Equal(ShapeRule.SplitWithCategory, Rule(Row(Cash, Groceries.Id, splits: [Line(Groceries.Id, -1000)]), mode));
        Assert.Equal(ShapeRule.SplitIncome, Rule(Row(Cash, income: true, splits: [Line(Groceries.Id, -1000)]), mode));
        Assert.Equal(ShapeRule.SplitTransfer, Rule(Row(Cash, transfer: Savings, splits: [Line(Groceries.Id, -1000)]), mode));
    }

    [Fact]
    public void A_closed_account_takes_no_new_rows_but_its_own_rows_can_still_be_edited()
    {
        Assert.Equal(ShapeRule.AccountClosed, Rule(Row(Closed, Groceries.Id), ShapeMode.HandNew));
        Assert.Equal(ShapeRule.AccountClosed, Rule(Row(Closed, Groceries.Id), ShapeMode.Import));
        Assert.Null(Rule(Row(Closed, Groceries.Id), ShapeMode.HandEdit, new ShapeExisting(Closed.Id, null, TransactionState.Cleared, false)));
        Assert.Equal(ShapeRule.TransferAccountClosed, Rule(Row(Cash, transfer: Closed), ShapeMode.HandNew));
        Assert.Null(Rule(Row(Cash, transfer: Closed), ShapeMode.HandEdit, new ShapeExisting(Cash.Id, Closed.Id, TransactionState.Cleared, false)));
        Assert.Equal(ShapeRule.AccountNotFound, Rule(new ShapeDraft(Guid.NewGuid(), null, -1, Groceries.Id, false, TransactionState.Cleared, null) { OtherLeg = OtherLeg.None }, ShapeMode.Import));
    }

    [Fact]
    public void A_refusal_becomes_the_problem_the_write_paths_have_always_answered_with()
    {
        var bad = TransactionShape.Check(Row(Card, income: true), ShapeMode.HandNew, Accounts, Categories)!;
        var problem = bad.ToProblem();
        Assert.Equal(400, problem.Status);
        Assert.Equal("Invalid request", problem.Title);
        Assert.Equal("Only a cash account receives income.", problem.Message);

        var conflict = TransactionShape.Check(Row(Closed, Groceries.Id), ShapeMode.HandNew, Accounts, Categories)!.ToProblem();
        Assert.Equal(409, conflict.Status);
        Assert.Equal("Old Account is closed. Reopen it to add transactions.", conflict.Message);
    }

    [Fact]
    public void A_draft_must_state_its_other_leg_and_only_a_transfer_has_one()
    {
        var unstated = new ShapeDraft(Cash.Id, Loan.Id, -1000, Groceries.Id, false, TransactionState.Uncleared, null) { OtherLeg = default };
        Assert.Throws<InvalidOperationException>(() => Rule(unstated, ShapeMode.HandEdit, UnclearedRow));
        Assert.Throws<InvalidOperationException>(() => Rule(Row(Cash, Groceries.Id, transfer: Loan, otherLeg: OtherLeg.None), ShapeMode.HandEdit, UnclearedRow));
        Assert.Throws<InvalidOperationException>(() => Rule(Row(Cash, Groceries.Id, otherLeg: OtherLeg.Kept(TransactionState.Cleared)), ShapeMode.HandEdit, UnclearedRow));
    }

    [Theory]
    [InlineData(ShapeMode.HandEdit)]
    [InlineData(ShapeMode.Restore)]
    public void An_open_leg_of_a_transfer_whose_other_leg_is_settled_needs_a_category_and_the_words_name_the_other_side(ShapeMode mode)
    {
        var open = new ShapeExisting(Loan.Id, Cash.Id, TransactionState.Uncleared, false);
        ShapeRefusal? Judge(OtherLeg leg) => TransactionShape.Check(
            Row(Loan, state: TransactionState.Uncleared, transfer: Cash, otherLeg: leg), mode, Accounts, Categories, open);

        Assert.Null(Judge(OtherLeg.StartsUncleared));
        Assert.Null(Judge(OtherLeg.JudgedOnItsOwn));
        Assert.Equal("The other side of this transfer is cleared, so it needs a category.", Judge(OtherLeg.Kept(TransactionState.Cleared))!.Detail);
        Assert.Equal("The other side of this transfer is reconciled, so it needs a category.", Judge(OtherLeg.Kept(TransactionState.Reconciled))!.Detail);
    }

    /// <summary>
    /// Amounts from outside are bounded before they are saved (AGENTS.md), because the engine's arithmetic is checked: one row or
    /// split line beyond <c>ImportPlanner.MaxCents</c> either way would make every budget read throw. Every caller is refused.
    /// </summary>
    [Fact]
    public void A_row_or_split_line_beyond_the_largest_amount_is_refused_by_every_caller()
    {
        const long max = Budgeting.Api.Import.ImportPlanner.MaxCents;
        SplitInput Line(long amount) => new(Groceries.Id, amount, null);
        foreach (var mode in Enum.GetValues<ShapeMode>())
        {
            var existing = mode == ShapeMode.HandEdit ? UnclearedRow : null;
            var state = TransactionState.Uncleared;
            Assert.Equal(ShapeRule.AmountTooLarge, Rule(Row(Cash, Groceries.Id, state: state, amount: max + 1), mode, existing));
            Assert.Equal(ShapeRule.AmountTooLarge, Rule(Row(Cash, Groceries.Id, state: state, amount: -max - 1), mode, existing));
            Assert.Null(Rule(Row(Cash, Groceries.Id, state: state, amount: max), mode, existing));
            Assert.Null(Rule(Row(Cash, Groceries.Id, state: state, amount: -max), mode, existing));
            // Lines that would wrap round to "add up" (long.MaxValue twice is -2), and lines beyond the bound that do add up.
            Assert.Equal(ShapeRule.AmountTooLarge, Rule(Row(Cash, state: state, amount: -2, splits: [Line(long.MaxValue), Line(long.MaxValue)]), mode, existing));
            Assert.Equal(ShapeRule.AmountTooLarge, Rule(Row(Cash, state: state, amount: 0, splits: [Line(max + 1), Line(-max - 1)]), mode, existing));
            Assert.Null(Rule(Row(Cash, state: state, amount: 0, splits: [Line(max), Line(-max)]), mode, existing));
        }
        Assert.Equal("The amount is beyond the largest amount the app can hold.",
            TransactionShape.Check(Row(Cash, Groceries.Id, amount: max + 1), ShapeMode.HandNew, Accounts, Categories)!.Detail);
        Assert.Equal("A split line's amount is beyond the largest amount the app can hold.",
            TransactionShape.Check(Row(Cash, amount: 0, splits: [Line(max + 1), Line(-max - 1)]), ShapeMode.HandNew, Accounts, Categories)!.Detail);
    }
}
