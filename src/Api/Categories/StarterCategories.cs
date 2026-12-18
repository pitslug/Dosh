namespace Budgeting.Api.Categories;

/// <summary>What the suggested list added: <c>POST /categories/starter</c>'s answer (docs/SPEC.md 4.38).</summary>
public sealed record StarterResult(int GroupCount, int CategoryCount);

/// <summary>
/// The suggested list (owner, 19 December 2026; docs/SPEC.md 4.38): a starting set of envelopes for an Australian household,
/// added in one go to a budget with no category of its own. Rename or delete any afterwards.
/// </summary>
public static class StarterCategories
{
    public const string HasCategoriesCode = "starter_has_categories";

    public const string HasCategoriesRefusal = "This budget already has categories, so the suggested list was not added. Add more in Categories.";

    /// <summary>The groups and their categories, in order (mockups/budget.html, <c>STARTER</c>).</summary>
    public static readonly IReadOnlyList<(string Group, IReadOnlyList<string> Categories)> List =
    [
        ("Bills", ["Rent or mortgage", "Power", "Water", "Phone and internet", "Insurance", "Council rates"]),
        ("Everyday", ["Groceries", "Fuel and transport", "Eating out", "Household"]),
        ("Goals", ["Emergency fund", "Holiday", "Christmas and gifts"]),
    ];

    /// <summary>
    /// The one rule for whether the list is offered and accepted: the budget holds no category but card and loan payment
    /// categories, which the app makes itself. A hidden category of the person's own counts as one.
    /// </summary>
    public static bool Offered(IEnumerable<Category> categories) => !categories.Any(c => c.Kind == CategoryKind.Normal);
}
