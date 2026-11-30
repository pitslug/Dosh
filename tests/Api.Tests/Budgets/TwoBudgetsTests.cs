using System.Text.Json;
using Budgeting.Api.Tests.Budget;

namespace Budgeting.Api.Tests.Budgets;

/// <summary>Two budgets in one instance do not see or affect each other (docs/SPEC.md 4.10).</summary>
public class TwoBudgetsTests
{
    private const string Today = "2026-11-15";

    private sealed record Household(Guid Everyday, Guid Food, Guid RentCategory, Guid Rent);

    /// <summary>The same household in whichever budget <paramref name="api"/> works in.</summary>
    private static async Task<Household> ArrangeAsync(TestApi api)
    {
        var everyday = await api.CreateAccount("Everyday", openingCents: 250000);
        var group = await api.CreateGroup("Living");
        var food = await api.CreateCategory(group, "Food");
        var rentCategory = await api.CreateCategory(group, "Rent");
        await api.Ok(api.Put($"/api/categories/{food}/need", new { kind = "weekly", amountCents = 15000 }));
        var rent = (await api.Ok(api.Post("/api/scheduled-items", new
        {
            kind = "bill", name = "Rent", amountCents = 180000, categoryId = rentCategory, accountId = everyday, startDate = "2026-11-01",
            schedule = new { pattern = "monthlyOnDay", dayOfMonth = 20 },
        }))).Id();
        await api.CreateTransaction(new { accountId = everyday, date = "2026-11-02", amountCents = 320000, isIncome = true });
        await api.CreateTransaction(new { accountId = everyday, date = "2026-11-03", amountCents = -4200, payeeName = "Corner Shop", categoryId = food });
        await api.Ok(api.Put($"/api/budget/2026-11/categories/{food}", new { allocatedCents = 60000 }));
        return new Household(everyday, food, rentCategory, rent);
    }

    /// <summary>Everything one budget shows about itself, with ids removed so two budgets can be compared.</summary>
    private static async Task<string> ViewAsync(TestApi api, Household h) => BudgetKit.WithoutIds(string.Join("\n",
        (await api.Get("/api/budget/2026-11")).GetRawText(),
        (await api.Get("/api/budget/2026-12?scale=week")).GetRawText(),
        (await api.Get("/api/budget/2026-11/runway")).GetRawText(),
        (await api.Get("/api/accounts")).GetRawText(),
        (await api.Get($"/api/accounts/{h.Everyday}/transactions")).GetRawText(),
        (await api.Get("/api/payees")).GetRawText(),
        (await api.Get("/api/payees?query=cor")).GetRawText(),
        (await api.Get("/api/scheduled-items")).GetRawText(),
        (await api.Get("/api/categories")).GetRawText(),
        (await api.Get("/api/settings")).GetRawText()));

    [Fact]
    public async Task Two_budgets_with_the_same_household_show_the_same_figures_as_one_alone()
    {
        using var alone = new FixedDateApp(Today);
        var aloneView = await ViewAsync(alone.Api, await ArrangeAsync(alone.Api));

        using var app = new FixedDateApp(Today);
        var first = await ArrangeAsync(app.Api);
        var second = app.Api.ForBudget(await BudgetKit.CreateBudgetAsync(app.Api.Client, "Second"));
        var secondHousehold = await ArrangeAsync(second);

        Assert.Equal(aloneView, await ViewAsync(app.Api, first));
        Assert.Equal(aloneView, await ViewAsync(second, secondHousehold));
    }

    [Fact]
    public async Task Adding_a_transaction_to_one_budget_changes_nothing_in_the_other()
    {
        using var app = new FixedDateApp(Today);
        var first = await ArrangeAsync(app.Api);
        var second = app.Api.ForBudget(await BudgetKit.CreateBudgetAsync(app.Api.Client, "Second"));
        var secondHousehold = await ArrangeAsync(second);
        var before = await ViewAsync(app.Api, first);

        // Income, a new payee, a payment that would settle the first budget's rent if matching crossed budgets.
        await second.CreateTransaction(new { accountId = secondHousehold.Everyday, date = "2026-11-10", amountCents = 99000, isIncome = true, payeeName = "Second Employer" });
        var paid = await second.CreateTransaction(new
        {
            accountId = secondHousehold.Everyday, date = "2026-11-20", amountCents = -180000, payeeName = "Rent", categoryId = secondHousehold.RentCategory,
        });
        Assert.Equal(secondHousehold.Rent, paid.GetProperty("scheduledItemId").GetGuid());

        Assert.Equal(before, await ViewAsync(app.Api, first));
        var expected = (await app.Api.Get($"/api/accounts/{first.Everyday}/transactions")).GetProperty("expected");
        Assert.Contains(expected.EnumerateArray(), e => e.GetProperty("scheduledItemId").GetGuid() == first.Rent && e.Str("date") == "2026-11-20");
        Assert.Empty((await app.Api.Get("/api/payees?query=second")).EnumerateArray());
    }

    [Fact]
    public async Task The_same_payee_name_category_name_and_import_id_can_exist_in_two_budgets()
    {
        using var app = new FixedDateApp(Today);
        var first = app.Api;
        var second = app.Api.ForBudget(await BudgetKit.CreateBudgetAsync(app.Api.Client, "Second"));

        foreach (var api in new[] { first, second })
        {
            var account = await api.CreateAccount("Everyday");
            var category = await api.NewCategory("Groceries");
            await api.CreateTransaction(new { accountId = account, date = "2026-11-05", amountCents = -1000, payeeName = "Same Shop", categoryId = category });
            var ingest = await api.Ingest(account, new { importId = "same:1", date = "2026-11-06", amountCents = -500 });
            Assert.Equal(1, ingest.GetProperty("created").GetInt32());
        }

        foreach (var api in new[] { first, second })
        {
            Assert.Single((await api.Get("/api/payees?query=same shop")).EnumerateArray());
            var tree = await api.Get("/api/categories");
            Assert.Single(tree.EnumerateArray().SelectMany(g => g.GetProperty("categories").EnumerateArray()), c => c.Str("name") == "Groceries");
        }
    }

    [Fact]
    public async Task Every_account_transaction_category_scheduled_item_and_month_carries_its_budget_id()
    {
        using var app = new FixedDateApp(Today);
        var second = app.Api.ForBudget(await BudgetKit.CreateBudgetAsync(app.Api.Client, "Second"));
        var h = await ArrangeAsync(second);
        var id = second.BudgetId.ToString();

        static string Of(JsonElement e) => e.GetProperty("budgetId").GetString()!;
        Assert.Equal(id, Of(await second.Get("/api/budget/2026-11")));
        Assert.All((await second.Get("/api/accounts")).EnumerateArray(), a => Assert.Equal(id, Of(a)));
        Assert.All((await second.Transactions(h.Everyday)).EnumerateArray(), t => Assert.Equal(id, Of(t)));
        Assert.All((await second.Get("/api/scheduled-items")).EnumerateArray(), s => Assert.Equal(id, Of(s)));
        Assert.All((await second.Get("/api/categories")).EnumerateArray().SelectMany(g => g.GetProperty("categories").EnumerateArray()), c => Assert.Equal(id, Of(c)));
        Assert.All((await second.Get($"/api/categories/{h.Food}/transactions")).EnumerateArray(), t => Assert.Equal(id, Of(t)));
    }
}
