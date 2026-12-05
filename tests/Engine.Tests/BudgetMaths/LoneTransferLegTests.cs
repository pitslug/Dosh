using Budgeting.Engine.BudgetMaths;
using static Budgeting.Engine.Tests.BudgetMaths.Scenario;

namespace Budgeting.Engine.Tests.BudgetMaths;

/// <summary>
/// A transfer arriving as one leg only (owner, 5 December 2026; spec 2.4). A leg is paired only with the one other entry
/// carrying its pair id that mirrors it (its other account, transferring back, same date, opposite amount); every other
/// transfer leg is lone, and a lone leg has exactly the effect of the same entry as a plain row. So a lone card leg is no
/// longer payment activity (the two card-leg gaps of 3 December 2026 are closed), and conservation holds for every shape.
/// Every budget case runs through <see cref="Scenario.Run"/>, which checks conservation.
/// </summary>
public class LoneTransferLegTests
{
    private static LedgerEntry Leg(Guid account, Guid other, long dollars, Guid? pair, DateOnly? date = null, Guid? category = null, bool isIncome = false) =>
        new(date ?? Nov15, account, D(dollars), category, other, isIncome, TransferPairId: pair);

    private static string Render(BudgetResult result) => string.Join("\n", result.Months.SelectMany(m =>
        new[] { $"{m.Month} I={m.Income} A={m.Allocated} O={m.CashOverspent} U={m.Unallocated} FD={m.FutureDraw}" }
            .Concat(m.Categories.Select(c => $"  {c}"))));

    // ---- The rule itself (the server asks the same functions) ----

    [Fact]
    public void A_leg_is_paired_with_the_one_entry_sharing_its_pair_id_that_mirrors_it()
    {
        var pair = Guid.NewGuid();
        var cash = Leg(Cash, CardA, -100, pair);
        var card = Leg(CardA, Cash, 100, pair);

        Assert.True(TransferPairs.ArePair(cash, card));
        Assert.True(TransferPairs.ArePair(card, cash));
        Assert.False(TransferPairs.IsLone(cash, [card]));
        Assert.False(TransferPairs.IsLone(card, [cash]));
    }

    [Fact]
    public void A_leg_sharing_its_pair_id_with_one_that_does_not_mirror_it_is_lone()
    {
        var pair = Guid.NewGuid();
        var cash = Leg(Cash, CardA, -100, pair);

        // Another day, another amount, the wrong account, a leg not transferring back, another pair id: none is its pair.
        Assert.True(TransferPairs.IsLone(cash, [Leg(CardA, Cash, 100, pair, new DateOnly(2026, 11, 16))]));
        Assert.True(TransferPairs.IsLone(cash, [Leg(CardA, Cash, 90, pair)]));
        Assert.True(TransferPairs.IsLone(cash, [Leg(CardB, Cash, 100, pair)]));
        Assert.True(TransferPairs.IsLone(cash, [Leg(CardA, Savings, 100, pair)]));
        Assert.True(TransferPairs.IsLone(cash, [Leg(CardA, Cash, 100, Guid.NewGuid())]));
    }

    [Fact]
    public void A_leg_with_no_pair_id_no_partner_or_several_partners_is_lone()
    {
        var pair = Guid.NewGuid();
        var cash = Leg(Cash, CardA, -100, pair);
        var card = Leg(CardA, Cash, 100, pair);

        Assert.True(TransferPairs.IsLone(Leg(Cash, CardA, -100, null), [Leg(CardA, Cash, 100, null)]));
        Assert.True(TransferPairs.IsLone(cash, []));
        Assert.True(TransferPairs.IsLone(cash, [card, Leg(CardA, Cash, 100, pair)]));
    }

    [Fact]
    public void An_entry_that_is_not_a_transfer_leg_is_never_lone()
    {
        Assert.False(TransferPairs.IsLone(new LedgerEntry(Nov15, Cash, D(-100), Groceries), []));
        Assert.False(TransferPairs.IsLone(new LedgerEntry(Nov15, Cash, D(-100), TransferPairId: Guid.NewGuid()), []));
    }

    [Fact]
    public void A_lone_leg_as_a_plain_row_keeps_everything_but_its_transfer()
    {
        var leg = Leg(Cash, Savings, -100, Guid.NewGuid(), category: Groceries, isIncome: true);
        Assert.Equal(new LedgerEntry(Nov15, Cash, D(-100), Groceries, IsIncome: true), TransferPairs.AsPlainRow(leg));
    }

    // ---- Its effect: the same entry as a plain row ----

    public static TheoryData<string, string, string> Shapes()
    {
        var data = new TheoryData<string, string, string>();
        // Every pair of accounts a transfer may join (a card never with a loan or tracking account), with and without a category.
        foreach (var (from, to) in new[]
                 {
                     ("Cash", "Savings"), ("Cash", "CardA"), ("CardA", "Cash"), ("CardA", "CardB"), ("Cash", "Mortgage"), ("Mortgage", "Cash"),
                     ("Cash", "House"), ("House", "Cash"), ("Mortgage", "House"),
                 })
            foreach (var effect in new[] { "none", "category", "income" })
                data.Add(from, to, effect);
        return data;
    }

    private static Guid AccountNamed(string name) => name switch
    {
        "Cash" => Cash, "Savings" => Savings, "CardA" => CardA, "CardB" => CardB, "Mortgage" => Mortgage, "House" => House,
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    [Theory]
    [MemberData(nameof(Shapes))]
    public void A_lone_leg_has_exactly_the_effect_of_the_same_entry_as_a_plain_row(string from, string to, string effect)
    {
        foreach (var dollars in new long[] { -150, 150 })
        {
            var leg = Leg(AccountNamed(from), AccountNamed(to), dollars, Guid.NewGuid(),
                category: effect == "category" ? Groceries : null, isIncome: effect == "income");
            Scenario Budget(LedgerEntry entry)
            {
                var s = new Scenario().StartingBalance(Cash, Nov1, 1000).Allocate(Nov, Groceries, 200);
                s.Entries.Add(entry);
                return s;
            }
            var plain = new LedgerEntry(leg.Date, leg.AccountId, leg.Amount, leg.CategoryId, IsIncome: leg.IsIncome);

            string? Outcome(LedgerEntry entry)
            {
                try
                {
                    return Render(Budget(entry).Run(Nov, Dec));
                }
                catch (ArgumentException)
                {
                    return "invalid";
                }
            }
            Assert.Equal(Outcome(plain), Outcome(leg));
        }
    }

    [Fact]
    public void A_card_leg_to_cash_arriving_alone_is_not_payment_activity()
    {
        // Closed gap (3 December 2026): it was payment activity on the card's payment category with no cash behind it, so the
        // budget held 100.00 less than the accounts did. As the plain card row it is, uncategorised, it is debt the budget has
        // not covered: no effect.
        var s = new Scenario().StartingBalance(Cash, Nov1, 1000);
        s.Entries.Add(Leg(CardA, Cash, 100, Guid.NewGuid()));
        var month = s.Run(Nov, Nov).Month(Nov);

        Assert.Equal(Money.Zero, month.Category(CardAPayment).Available);
        Assert.Equal(D(1000), month.Unallocated);
    }

    [Fact]
    public void A_card_leg_to_another_card_arriving_alone_is_not_payment_activity()
    {
        var s = new Scenario().StartingBalance(Cash, Nov1, 1000);
        s.Entries.Add(Leg(CardB, CardA, -100, Guid.NewGuid()));
        var month = s.Run(Nov, Nov).Month(Nov);

        Assert.Equal(Money.Zero, month.Category(CardBPayment).Available);
        Assert.Equal(Money.Zero, month.Category(CardAPayment).Available);
    }

    [Fact]
    public void A_lone_card_leg_given_a_category_is_card_spending_or_a_refund_on_it()
    {
        // The register's answer turns the leg into a plain row with that category; the engine's rule is the same either way.
        var refund = new Scenario().StartingBalance(Cash, Nov1, 1000).Allocate(Nov, Groceries, 50);
        refund.Entries.Add(Leg(CardA, Cash, 100, Guid.NewGuid(), category: Groceries));
        var month = refund.Run(Nov, Nov).Month(Nov);
        Assert.Equal(D(150), month.Category(Groceries).Available);
        Assert.Equal(D(-100), month.Category(CardAPayment).Available);
    }

    [Fact]
    public void Legs_that_mirror_each_other_without_a_pair_id_are_both_lone()
    {
        // Pairing is by the stored pair id, never guessed from date, accounts and amount: legs without one are two lone legs.
        var s = new Scenario().StartingBalance(Cash, Nov1, 1000);
        s.Entries.Add(Leg(Cash, CardA, -100, null));
        s.Entries.Add(Leg(CardA, Cash, 100, null));
        var month = s.Run(Nov, Nov).Month(Nov);

        Assert.Equal(D(-100), month.Category(BudgetCalculator.UncategorisedId).Available);
        Assert.Equal(Money.Zero, month.Category(CardAPayment).Available);
    }

    [Fact]
    public void Legs_sharing_a_pair_id_on_different_dates_or_for_different_amounts_are_lone()
    {
        // Cash to a card, where pairing shows. Paired, the cash leg would have no effect and the card leg would be payment
        // activity; lone, the cash leg is uncategorised spending and each card leg is an uncategorised card row.
        var pair = Guid.NewGuid();
        var dated = new Scenario().StartingBalance(Cash, Nov1, 1000);
        dated.Entries.Add(Leg(Cash, CardA, -100, pair));
        dated.Entries.Add(Leg(CardA, Cash, 100, pair, new DateOnly(2026, 11, 16)));
        var month = dated.Run(Nov, Nov).Month(Nov);
        Assert.Equal(D(-100), month.Category(BudgetCalculator.UncategorisedId).Available);
        Assert.Equal(Money.Zero, month.Category(CardAPayment).Available);

        var other = Guid.NewGuid();
        var amount = new Scenario().StartingBalance(Cash, Nov1, 1000);
        amount.Entries.Add(Leg(Cash, CardA, -100, other));
        amount.Entries.Add(Leg(CardA, Cash, 90, other));
        month = amount.Run(Nov, Nov).Month(Nov);
        Assert.Equal(D(-100), month.Category(BudgetCalculator.UncategorisedId).Available);
        Assert.Equal(Money.Zero, month.Category(CardAPayment).Available);
    }

    [Fact]
    public void Three_legs_sharing_one_pair_id_are_all_lone()
    {
        var pair = Guid.NewGuid();
        var s = new Scenario().StartingBalance(Cash, Nov1, 1000);
        s.Entries.Add(Leg(Cash, CardA, -100, pair));
        s.Entries.Add(Leg(CardA, Cash, 100, pair));
        s.Entries.Add(Leg(CardA, Cash, 100, pair));
        var month = s.Run(Nov, Nov).Month(Nov);

        Assert.Equal(D(-100), month.Category(BudgetCalculator.UncategorisedId).Available);
        Assert.Equal(Money.Zero, month.Category(CardAPayment).Available);
    }

    [Fact]
    public void A_paired_transfer_is_untouched_by_the_rule()
    {
        // Equivalence: a transfer written as its two legs keeps the effect it always had (the cash leg none, the card leg
        // payment activity), whichever order the legs arrive in.
        var s = new Scenario().StartingBalance(Cash, Nov1, 1000).Allocate(Nov, CardAPayment, 0).Transfer(Cash, CardA, Nov15, 100);
        var forwards = Render(s.Run(Nov, Nov));
        s.Entries.Reverse();
        Assert.Equal(forwards, Render(s.Run(Nov, Nov)));
        var month = s.Run(Nov, Nov).Month(Nov);
        Assert.Equal(Money.Zero, month.Category(BudgetCalculator.UncategorisedId).Available);
        Assert.Equal(D(-100), month.Category(CardAPayment).Available);
    }
}
