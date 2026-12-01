using System.Data.Common;
using System.Text.Json;

using Budgeting.Api.Tests.Budgets;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Budgeting.Api.Tests.Payees;

/// <summary>
/// The register's Suggested categories (docs/SPEC.md 4.12): each payee the search returns carries every category used with
/// it in this budget, its rows and split lines counted, most used first, then the most recently used, then by id. Hidden
/// categories are left out; income counts as Unallocated (no category id). Read in one query per search, however many
/// payees match.
/// </summary>
public class PayeeSuggestionsTests(TestHost host) : IClassFixture<TestHost>
{
    private readonly TestApi _api = new(host.CreateClient());

    private async Task<JsonElement> PayeeNamed(string name, TestApi? api = null) =>
        (await (api ?? _api).Get("/api/payees?query=" + Uri.EscapeDataString(name))).EnumerateArray().Single(p => p.Str("name") == name);

    private static List<(Guid? Id, int Count)> Used(JsonElement payee) =>
        payee.GetProperty("usedCategories").EnumerateArray()
            .Select(u => (u.GetProperty("categoryId").ValueKind == JsonValueKind.Null ? (Guid?)null : u.GetProperty("categoryId").GetGuid(), u.GetProperty("count").GetInt32()))
            .ToList();

    private Task Spend(Guid account, string payee, string date, Guid category) =>
        _api.CreateTransaction(new { accountId = account, date, amountCents = -100, payeeName = payee, categoryId = category });

    [Fact]
    public async Task Every_category_used_with_a_payee_is_listed_most_used_first_then_most_recent()
    {
        var account = await _api.CreateAccount("Suggest Order Cash");
        var group = await _api.CreateGroup("Suggest Order");
        var food = await _api.CreateCategory(group, "Food");
        var gifts = await _api.CreateCategory(group, "Gifts");
        var home = await _api.CreateCategory(group, "Home");
        await Spend(account, "Quokka Grocer", "2026-11-01", food);
        await Spend(account, "Quokka Grocer", "2026-11-02", food);
        await Spend(account, "Quokka Grocer", "2026-11-03", gifts);
        await Spend(account, "Quokka Grocer", "2026-11-05", home);
        await _api.CreateTransaction(new { accountId = account, date = "2026-11-04", amountCents = 500, payeeName = "Quokka Grocer", isIncome = true });

        var used = Used(await PayeeNamed("Quokka Grocer"));

        // Food twice; then the three used once, the most recent first: Home (5th), income (4th), Gifts (3rd).
        Assert.Equal(new (Guid?, int)[] { (food, 2), (home, 1), (null, 1), (gifts, 1) }, used);
    }

    [Fact]
    public async Task A_tie_on_count_and_last_use_is_broken_by_id()
    {
        var account = await _api.CreateAccount("Suggest Tie Cash");
        var group = await _api.CreateGroup("Suggest Tie");
        var a = await _api.CreateCategory(group, "Tie A");
        var b = await _api.CreateCategory(group, "Tie B");
        await Spend(account, "Numbat Newsagent", "2026-11-07", b);
        await Spend(account, "Numbat Newsagent", "2026-11-07", a);

        var used = Used(await PayeeNamed("Numbat Newsagent")).Select(u => u.Id).ToList();

        Assert.Equal(new Guid?[] { a, b }.OrderBy(id => id).ToList(), used);
    }

    [Fact]
    public async Task Split_lines_count_and_a_split_parent_does_not()
    {
        var account = await _api.CreateAccount("Suggest Split Cash");
        var group = await _api.CreateGroup("Suggest Split");
        var food = await _api.CreateCategory(group, "Split Food");
        var home = await _api.CreateCategory(group, "Split Home");
        await _api.CreateTransaction(new
        {
            accountId = account, date = "2026-11-08", amountCents = -300, payeeName = "Bilby Bazaar",
            splits = new[] { new { categoryId = food, amountCents = -100 }, new { categoryId = home, amountCents = -200 } },
        });
        await Spend(account, "Bilby Bazaar", "2026-11-01", home);

        var used = Used(await PayeeNamed("Bilby Bazaar"));

        Assert.Equal(new (Guid?, int)[] { (home, 2), (food, 1) }, used);
    }

    [Fact]
    public async Task Hidden_categories_are_left_out()
    {
        var account = await _api.CreateAccount("Suggest Hidden Cash");
        var group = await _api.CreateGroup("Suggest Hidden");
        var shown = await _api.CreateCategory(group, "Still shown");
        var hidden = await _api.CreateCategory(group, "Hidden later");
        await Spend(account, "Wallaby Wares", "2026-11-01", hidden);
        await Spend(account, "Wallaby Wares", "2026-11-02", hidden);
        await Spend(account, "Wallaby Wares", "2026-11-03", shown);
        await _api.Ok(_api.Patch($"/api/categories/{hidden}", new { isHidden = true }));

        Assert.Equal(new (Guid?, int)[] { (shown, 1) }, Used(await PayeeNamed("Wallaby Wares")));
    }

    [Fact]
    public async Task A_payee_with_no_categorised_rows_has_an_empty_list()
    {
        var account = await _api.CreateAccount("Suggest None Cash");
        await _api.Ingest(account, new { importId = "suggest-none:1", date = "2026-11-02", amountCents = -100, payeeName = "Echidna Electrics" });

        Assert.Empty(Used(await PayeeNamed("Echidna Electrics")));
    }

    [Fact]
    public async Task A_merged_payees_history_counts_under_the_payee_it_was_merged_into()
    {
        var account = await _api.CreateAccount("Suggest Merge Cash");
        var group = await _api.CreateGroup("Suggest Merge");
        var food = await _api.CreateCategory(group, "Merge Food");
        var fuel = await _api.CreateCategory(group, "Merge Fuel");
        await Spend(account, "Dingo Diner", "2026-11-01", food);
        await Spend(account, "DINGO DINER 0417", "2026-11-02", fuel);
        await Spend(account, "DINGO DINER 0417", "2026-11-03", fuel);
        var from = (await PayeeNamed("DINGO DINER 0417")).Id();
        var into = (await PayeeNamed("Dingo Diner")).Id();
        await _api.Ok(_api.Post($"/api/payees/{from}/merge", new { intoId = into }));

        Assert.Equal(new (Guid?, int)[] { (fuel, 2), (food, 1) }, Used(await PayeeNamed("Dingo Diner")));
    }

    [Fact]
    public async Task Another_budgets_history_never_counts()
    {
        var account = await _api.CreateAccount("Suggest Here Cash");
        var here = await _api.NewCategory("Suggest Here");
        await Spend(account, "Galah Garage", "2026-11-01", here);
        var other = _api.ForBudget(await BudgetKit.CreateBudgetAsync(_api.Client, BudgetKit.Name("Suggest Other")));
        var otherAccount = await other.CreateAccount("Suggest There Cash");
        var there = await other.NewCategory("Suggest There");
        await other.CreateTransaction(new { accountId = otherAccount, date = "2026-11-01", amountCents = -100, payeeName = "Galah Garage", categoryId = there });
        await other.CreateTransaction(new { accountId = otherAccount, date = "2026-11-02", amountCents = -100, payeeName = "Galah Garage", categoryId = there });

        Assert.Equal(new (Guid?, int)[] { (here, 1) }, Used(await PayeeNamed("Galah Garage")));
        Assert.Equal(new (Guid?, int)[] { (there, 2) }, Used(await PayeeNamed("Galah Garage", other)));
    }

    /// <summary>Counts the commands that read the transactions table while <see cref="Counting"/> is on.</summary>
    private sealed class TransactionQueryCounter : DbCommandInterceptor
    {
        public bool Counting { get; set; }
        public int Count { get; set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (Counting && command.CommandText.Contains("\"Transactions\"", StringComparison.Ordinal)) Count++;
            return ValueTask.FromResult(result);
        }
    }

    [Fact]
    public async Task A_search_reads_the_transactions_once_however_many_payees_match()
    {
        var counter = new TransactionQueryCounter();
        using var own = new TestHost();
        own.Interceptors.Add(counter);
        var api = new TestApi(own.CreateClient());
        var account = await api.CreateAccount("Suggest Cost Cash");
        var spending = await api.Spending();
        for (var i = 0; i < 8; i++)
            await api.CreateTransaction(new { accountId = account, date = "2026-11-0" + (i + 1), amountCents = -100, payeeName = $"Cost Payee {i}", categoryId = spending });

        counter.Counting = true;
        var found = await api.Get("/api/payees?query=cost payee");
        counter.Counting = false;

        Assert.Equal(8, found.GetArrayLength());
        Assert.All(found.EnumerateArray(), p => Assert.Single(p.GetProperty("usedCategories").EnumerateArray()));
        Assert.Equal(1, counter.Count);
    }
}
