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
    /// The entry's effect. <paramref name="isLoneLeg"/> says the entry is a transfer leg whose other leg is missing
    /// (<see cref="TransferPairing"/>); only a cash leg to cash or a card reads it.
    /// </summary>
    public static EntryEffect Classify(LedgerEntry entry, BudgetModel model, bool isLoneLeg = false)
    {
        var account = model.Account(entry.AccountId);
        return account.Kind switch
        {
            AccountKind.Cash => ClassifyCash(entry, model, isLoneLeg),
            AccountKind.CreditCard => ClassifyCard(entry, account, model),
            _ => ClassifyLoanOrTracking(entry, account, model),
        };
    }

    private static EntryEffect ClassifyLoanOrTracking(LedgerEntry entry, Account account, BudgetModel model)
    {
        // The other side of the invalid card-to-loan transfer: refuse it from this leg too, so a transfer
        // that arrives with only this leg is not silently accepted.
        if (entry.TransferAccountId is Guid otherId && model.Account(otherId).Kind == AccountKind.CreditCard)
            throw new ArgumentException(
                $"{account.Kind} account {account.Id} has a transfer with credit card {otherId}; a card can only transfer to or from a cash account or another card.");

        // Loan, Tracking | anything else | none
        return EntryEffect.None;
    }

    private static EntryEffect ClassifyCash(LedgerEntry entry, BudgetModel model, bool isLoneLeg)
    {
        // Cash | IsStartingBalance | income, whatever IsIncome says
        if (entry.IsStartingBalance) return EntryEffect.Income(entry.Amount);

        if (entry.TransferAccountId is Guid otherId)
        {
            var other = model.Account(otherId);
            switch (other.Kind)
            {
                // Cash | transfer to or from Cash or CreditCard, the other leg missing | cash activity on the Uncategorised
                // bucket (owner, 3 December 2026): with no other leg to carry it, the money would leave or enter unnoticed.
                case AccountKind.Cash or AccountKind.CreditCard when isLoneLeg:
                    return EntryEffect.Cash(BudgetCalculator.UncategorisedId, entry.Amount);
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

        if (entry.TransferAccountId is Guid otherId)
        {
            // CreditCard | transfer to or from Loan or Tracking | invalid. The card leg would add payment money
            // that no cash backs, so the budget would hold more than the accounts do.
            var other = model.Account(otherId);
            if (other.Kind is AccountKind.Loan or AccountKind.Tracking)
                throw new ArgumentException(
                    $"Credit card {card.Id} has a transfer with {other.Kind} account {other.Id}; a card can only transfer to or from a cash account or another card.");

            // CreditCard | transfer leg (to or from Cash or CreditCard) | payment activity on the card's payment
            // category: minus the amount received
            return EntryEffect.Payment(card.PaymentCategoryId!.Value, -entry.Amount);
        }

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

/// <summary>
/// Which transfer legs arrive without their other leg (owner, 3 December 2026). A leg's pair is an entry on its other
/// account that transfers back to its account, on the same date, for the opposite amount: the two legs a transfer is
/// always written as. Legs are matched by count, so of several like legs only as many as lack a partner are lone; which
/// of them does not matter, since a lone leg's effect reads only its amount. Pure and independent of input order.
/// </summary>
internal sealed class TransferPairing
{
    private readonly Dictionary<(DateOnly, Guid, Guid, long), int> _loneLeft = new();

    public TransferPairing(IReadOnlyList<LedgerEntry> entries)
    {
        var counts = new Dictionary<(DateOnly, Guid, Guid, long), int>();
        foreach (var entry in entries)
            if (Key(entry) is { } key) counts[key] = counts.GetValueOrDefault(key) + 1;
        foreach (var (key, count) in counts)
        {
            var (date, account, other, cents) = key;
            var partners = counts.GetValueOrDefault((date, other, account, checked(-cents)));
            if (count > partners) _loneLeft[key] = count - partners;
        }
    }

    /// <summary>True for a transfer leg still counted as lone; each call for a like leg uses up one of the lone ones.</summary>
    public bool TakeLone(LedgerEntry entry)
    {
        if (Key(entry) is not { } key || !_loneLeft.TryGetValue(key, out var left) || left == 0) return false;
        _loneLeft[key] = left - 1;
        return true;
    }

    private static (DateOnly, Guid, Guid, long)? Key(LedgerEntry entry) =>
        entry.TransferAccountId is Guid other ? (entry.Date, entry.AccountId, other, entry.Amount.Cents) : null;
}
