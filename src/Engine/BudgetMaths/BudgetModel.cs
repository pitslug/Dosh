namespace Budgeting.Engine.BudgetMaths;

/// <summary>
/// The accounts and categories, checked and indexed. Everything the calculation looks up goes through here,
/// so a reference to something unknown fails loudly instead of being skipped.
/// </summary>
internal sealed class BudgetModel
{
    private readonly Dictionary<Guid, Account> _accounts;
    private readonly Dictionary<Guid, Category> _categories;

    /// <summary>Normal leaf categories plus the Uncategorised bucket, ascending by id.</summary>
    public IReadOnlyList<Guid> SpendingCategoryIds { get; }

    /// <summary>Card and loan payment categories, ascending by id.</summary>
    public IReadOnlyList<Guid> PaymentCategoryIds { get; }

    private BudgetModel(Dictionary<Guid, Account> accounts, Dictionary<Guid, Category> categories)
    {
        _accounts = accounts;
        _categories = categories;

        SpendingCategoryIds = categories.Values
            .Where(c => c.Kind == CategoryKind.Normal && c.IsLeaf)
            .Select(c => c.Id)
            .Append(BudgetCalculator.UncategorisedId)
            .OrderBy(id => id)
            .ToList();

        PaymentCategoryIds = categories.Values
            .Where(c => c.Kind != CategoryKind.Normal)
            .Select(c => c.Id)
            .OrderBy(id => id)
            .ToList();
    }

    public static BudgetModel Create(BudgetInputs inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);

        var categories = new Dictionary<Guid, Category>();
        foreach (var category in inputs.Categories)
        {
            if (category.Id == BudgetCalculator.UncategorisedId)
                throw new ArgumentException("A category uses the id reserved for the Uncategorised bucket.");
            if (!categories.TryAdd(category.Id, category))
                throw new ArgumentException($"Category {category.Id} appears more than once.");
            if (category.Kind != CategoryKind.Normal && !category.IsLeaf)
                throw new ArgumentException($"Payment category {category.Id} cannot have line items.");
        }

        var accounts = new Dictionary<Guid, Account>();
        foreach (var account in inputs.Accounts)
        {
            if (!accounts.TryAdd(account.Id, account))
                throw new ArgumentException($"Account {account.Id} appears more than once.");
            CheckPaymentCategory(account, categories);
        }

        var model = new BudgetModel(accounts, categories);
        foreach (var entry in inputs.Entries) model.CheckEntry(entry);
        return model;
    }

    public Account Account(Guid id) =>
        _accounts.TryGetValue(id, out var account) ? account : throw new ArgumentException($"Unknown account {id}.");

    public Category Category(Guid id) =>
        _categories.TryGetValue(id, out var category) ? category : throw new ArgumentException($"Unknown category {id}.");

    /// <summary>The payment category of a card. Only called for cards, which always have one.</summary>
    public Guid PaymentCategoryOf(Guid cardId) => Account(cardId).PaymentCategoryId!.Value;

    /// <summary>Checks an allocation's month and that it goes to a known leaf category.</summary>
    public void CheckAllocation(Allocation allocation)
    {
        if (allocation.Month == default)
            throw new ArgumentException($"Allocation to category {allocation.CategoryId} has no month.", nameof(allocation));
        if (!Category(allocation.CategoryId).IsLeaf)
            throw new ArgumentException($"Allocation to category {allocation.CategoryId}, which has line items. Allocate to a line item.");
    }

    private void CheckEntry(LedgerEntry entry)
    {
        if (entry.Date == default)
            throw new ArgumentException($"An entry on account {entry.AccountId} has no date.", nameof(entry));
        Account(entry.AccountId);
        if (entry.TransferAccountId is Guid other)
        {
            Account(other);
            if (other == entry.AccountId)
                throw new ArgumentException($"An entry on account {other} is a transfer to itself.");
        }
        if (entry.CategoryId is Guid category && !Category(category).IsLeaf)
            throw new ArgumentException($"An entry is categorised to {category}, which has line items. Use a line item.");
    }

    private static void CheckPaymentCategory(Account account, Dictionary<Guid, Category> categories)
    {
        CategoryKind? KindOf(Guid? id) => id is Guid g && categories.TryGetValue(g, out var c) ? c.Kind : null;

        switch (account.Kind)
        {
            case AccountKind.CreditCard when KindOf(account.PaymentCategoryId) != CategoryKind.CardPayment:
                throw new ArgumentException($"Credit card {account.Id} needs a known card payment category.");
            case AccountKind.Loan when account.PaymentCategoryId is not null && KindOf(account.PaymentCategoryId) != CategoryKind.LoanPayment:
                throw new ArgumentException($"Loan {account.Id} has a payment category that is not a known loan payment category.");
            case AccountKind.Cash or AccountKind.Tracking when account.PaymentCategoryId is not null:
                throw new ArgumentException($"Account {account.Id} is not a card or loan, so it cannot have a payment category.");
        }
    }
}
