namespace Budgeting.Engine.BudgetMaths;

/// <summary>What a ledger entry does to the budget.</summary>
internal enum EffectKind
{
    /// <summary>Nothing.</summary>
    None,

    /// <summary>Income in the entry's month.</summary>
    Income,

    /// <summary>Cash activity on a category (or the Uncategorised bucket).</summary>
    CashActivity,

    /// <summary>Credit activity on a category, for one card.</summary>
    CreditActivity,

    /// <summary>Payment activity on a card's payment category.</summary>
    PaymentActivity,
}

/// <summary>The single effect of one entry. <see cref="CardId"/> is set for credit activity only.</summary>
internal readonly record struct EntryEffect(EffectKind Kind, Money Amount, Guid CategoryId, Guid CardId)
{
    public static EntryEffect None => new(EffectKind.None, Money.Zero, Guid.Empty, Guid.Empty);
    public static EntryEffect Income(Money amount) => new(EffectKind.Income, amount, Guid.Empty, Guid.Empty);
    public static EntryEffect Cash(Guid category, Money amount) => new(EffectKind.CashActivity, amount, category, Guid.Empty);
    public static EntryEffect Credit(Guid category, Guid card, Money amount) => new(EffectKind.CreditActivity, amount, category, card);
    public static EntryEffect Payment(Guid paymentCategory, Money amount) => new(EffectKind.PaymentActivity, amount, paymentCategory, Guid.Empty);
}

/// <summary>
/// The effect table of spec 2.4. Rows are tried top to bottom and the first match wins, so every entry
/// has exactly one effect. Input the table calls invalid throws.
/// </summary>
internal static class EntryEffects
{
    /// <summary>
    /// The entry's effect. <paramref name="isLoneLeg"/> says the entry is a transfer leg with no pair (<see cref="TransferPairs"/>):
    /// once the transfer is known to join accounts that may transfer at all, a lone leg has exactly the effect of the same entry
    /// as a plain row (owner, 5 December 2026), so no money enters or leaves a cash account unnoticed and no card leg adds
    /// payment money that no cash backs.
    /// </summary>
    public static EntryEffect Classify(LedgerEntry entry, BudgetModel model, bool isLoneLeg = false)
    {
        var account = model.Account(entry.AccountId);
        RequireAllowedTransfer(entry, account, model);
        if (isLoneLeg) entry = TransferPairs.AsPlainRow(entry);
        return account.Kind switch
        {
            AccountKind.Cash => ClassifyCash(entry, model),
            AccountKind.CreditCard => ClassifyCard(entry, account, model),
            // Loan, Tracking | anything | none
            _ => EntryEffect.None,
        };
    }

    /// <summary>
    /// CreditCard | transfer to or from Loan or Tracking | invalid, refused from either leg, so a transfer that arrives with only
    /// one leg is not silently accepted. The card leg would add payment money that no cash backs, so the budget would hold more
    /// than the accounts do.
    /// </summary>
    private static void RequireAllowedTransfer(LedgerEntry entry, Account account, BudgetModel model)
    {
        if (entry.TransferAccountId is not Guid otherId) return;
        var other = model.Account(otherId);
        if (account.Kind == AccountKind.CreditCard && other.Kind is AccountKind.Loan or AccountKind.Tracking)
            throw new ArgumentException(
                $"Credit card {account.Id} has a transfer with {other.Kind} account {other.Id}; a card can only transfer to or from a cash account or another card.");
        if (account.Kind is AccountKind.Loan or AccountKind.Tracking && other.Kind == AccountKind.CreditCard)
            throw new ArgumentException(
                $"{account.Kind} account {account.Id} has a transfer with credit card {otherId}; a card can only transfer to or from a cash account or another card.");
    }

    private static EntryEffect ClassifyCash(LedgerEntry entry, BudgetModel model)
    {
        // Cash | IsStartingBalance | income, whatever IsIncome says
        if (entry.IsStartingBalance) return EntryEffect.Income(entry.Amount);

        if (entry.TransferAccountId is Guid otherId)
        {
            switch (model.Account(otherId).Kind)
            {
                // Cash | transfer to or from Cash | none
                case AccountKind.Cash:
                    return EntryEffect.None;
                // Cash | transfer to or from CreditCard | none on this leg (the card leg carries it)
                case AccountKind.CreditCard:
                    return EntryEffect.None;
                // Cash | transfer to or from Loan or Tracking ...
                default:
                    // ... with a category | cash activity on that category
                    if (entry.CategoryId is Guid category) return EntryEffect.Cash(category, entry.Amount);
                    // ... IsIncome (a redraw, a sale) | income
                    if (entry.IsIncome) return EntryEffect.Income(entry.Amount);
                    // ... neither | cash activity on the Uncategorised bucket
                    return EntryEffect.Cash(BudgetCalculator.UncategorisedId, entry.Amount);
            }
        }

        // Cash | IsIncome, not a transfer | income
        if (entry.IsIncome) return EntryEffect.Income(entry.Amount);
        // Cash | has a category | cash activity on that category
        if (entry.CategoryId is Guid cat) return EntryEffect.Cash(cat, entry.Amount);
        // Cash | none of the above | cash activity on the Uncategorised bucket
        return EntryEffect.Cash(BudgetCalculator.UncategorisedId, entry.Amount);
    }

    private static EntryEffect ClassifyCard(LedgerEntry entry, Account card, BudgetModel model)
    {
        // CreditCard | IsIncome | invalid
        if (entry.IsIncome)
            throw new ArgumentException($"An entry on credit card {card.Id} is marked as income; card entries cannot be income.");

        // CreditCard | transfer leg (to or from Cash or CreditCard; RequireAllowedTransfer refused the rest) | payment activity
        // on the card's payment category: minus the amount received
        if (entry.TransferAccountId is not null) return EntryEffect.Payment(card.PaymentCategoryId!.Value, -entry.Amount);

        // CreditCard | has a category | credit activity on that category, for that card
        if (entry.CategoryId is Guid category)
        {
            if (model.Category(category).Kind != CategoryKind.Normal)
                throw new ArgumentException(
                    $"Card spending on {card.Id} is categorised to payment category {category}; card spending must use a normal category.");
            return EntryEffect.Credit(category, card.Id, entry.Amount);
        }

        // CreditCard | starting balance, or no category | none (debt the budget has not covered)
        return EntryEffect.None;
    }
}
