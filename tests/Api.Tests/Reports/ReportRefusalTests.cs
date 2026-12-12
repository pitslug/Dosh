using System.Net;
using System.Text.Json;
using Budgeting.Api.Tests.Budget;
using Budgeting.Api.Tests.Budgets;

namespace Budgeting.Api.Tests.Reports;

/// <summary>
/// What the reports refuse (docs/SPEC.md 4.28, "The filters"): every refusal is 400 <c>bad_query</c> in plain words, and an
/// account is read only through the budget filter. All names and figures are invented.
/// </summary>
public class ReportRefusalTests
{
    private static async Task<string> RefusedAsync(TestApi api, string path)
    {
        var response = await api.GetResponse(path);
        var detail = await TestApi.Problem(response, HttpStatusCode.BadRequest);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("bad_query", body.Str("code"));
        return detail;
    }

    [Theory]
    [InlineData("range=fortnight", "range must be this-month, last-month, last-3-months, last-6-months, last-12-months, this-year, last-year, this-fy, last-fy, all or custom.")]
    [InlineData("range=This-Month", "range must be this-month, last-month, last-3-months, last-6-months, last-12-months, this-year, last-year, this-fy, last-fy, all or custom.")]
    [InlineData("range=custom", "A custom range needs both from and to.")]
    [InlineData("range=custom&from=2026-01-01", "A custom range needs both from and to.")]
    [InlineData("range=custom&to=2026-01-01", "A custom range needs both from and to.")]
    [InlineData("range=this-month&from=2026-01-01", "Dates are taken only with range=custom.")]
    [InlineData("to=2026-01-01", "Dates are taken only with range=custom.")]
    [InlineData("range=custom&from=2026-02-01&to=2026-01-31", "The start date must be on or before the end date.")]
    [InlineData("range=custom&from=2016-02-28&to=2026-03-01", "Choose dates no more than 10 years apart.")]
    [InlineData("range=custom&from=2016-02-29&to=2026-03-01", "Choose dates no more than 10 years apart.")]
    [InlineData("range=custom&from=2026-1-1&to=2026-02-01", "from must be a date written yyyy-MM-dd.")]
    [InlineData("range=custom&from=1899-12-31&to=1900-02-01", "from must be between 1900-01-01 and 2999-12-31.")]
    [InlineData("accounts=nonsense", "accounts must be a comma-separated list of account ids.")]
    [InlineData("accounts=,", "accounts must be a comma-separated list of account ids.")]
    [InlineData("range=all&range=all", "range must be given once.")]
    [InlineData("accounts=&accounts=", "accounts must be given once.")]
    public async Task A_bad_filter_is_refused_with_plain_words_on_every_report(string query, string words)
    {
        using var app = new FixedDateApp("2026-06-17");
        foreach (var report in ReportKit.Reports)
            Assert.Equal(words, await RefusedAsync(app.Api, $"/api/reports/{report}?{query}"));
    }

    [Theory]
    [InlineData("by=month")]
    [InlineData("by=Category")]
    public async Task Spending_refuses_any_by_but_category_or_payee(string query)
    {
        using var app = new FixedDateApp("2026-06-17");
        Assert.Equal("by must be category or payee.", await RefusedAsync(app.Api, $"/api/reports/spending?{query}"));
    }

    [Fact]
    public async Task An_unknown_account_is_refused()
    {
        using var app = new FixedDateApp("2026-06-17");
        var cash = await app.Api.CreateAccount("Everyday");
        var unknown = Guid.NewGuid();
        foreach (var report in ReportKit.Reports)
            Assert.Equal($"There is no account with id {unknown}.", await RefusedAsync(app.Api, $"/api/reports/{report}?accounts={cash},{unknown}"));
    }

    [Fact]
    public async Task Another_budgets_account_is_refused_exactly_as_an_unknown_one()
    {
        using var host = new TestHost();
        var a = new TestApi(host.CreateClient());
        var b = a.ForBudget(await BudgetKit.CreateBudgetAsync(a.Client, "Reports B"));
        var alpha = await a.CreateAccount("Alpha Cash", openingCents: 5_000);
        var beta = await b.CreateAccount("Beta Cash", openingCents: 7_000);
        foreach (var report in ReportKit.Reports)
        {
            var foreign = await b.GetResponse($"/api/reports/{report}?accounts={beta},{alpha}");
            var text = await foreign.Content.ReadAsStringAsync();
            Assert.True(foreign.StatusCode == HttpStatusCode.BadRequest, $"{report}: {text}");
            var unknownId = Guid.NewGuid();
            var unknown = await b.GetResponse($"/api/reports/{report}?accounts={beta},{unknownId}");
            Assert.Equal(
                BudgetKit.WithoutIds(await BudgetKit.RefusalAsync(foreign)),
                BudgetKit.WithoutIds(await BudgetKit.RefusalAsync(unknown)));
            Assert.DoesNotContain("Alpha", text);
        }
    }

    [Fact]
    public async Task An_empty_accounts_list_reads_no_account()
    {
        using var app = new FixedDateApp("2026-06-17");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 10_000, asAt: "2026-06-01");
        var food = await app.Api.NewCategory("Groceries");
        await app.StoreAsync(r =>
        {
            r.Add(cash, "2026-06-03", -1_000, t => t.CategoryId = food);
            r.Add(cash, "2026-06-04", 20_000, t => t.IsIncome = true);
        });

        var pl = await app.Api.Get("/api/reports/profit-loss?accounts=");
        Assert.Equal(0, pl.GetProperty("accountIds").GetArrayLength());
        Assert.Equal(0, pl.GetProperty("income").GetProperty("rows").GetArrayLength());
        Assert.Equal(0, pl.GetProperty("spending").GetProperty("groups").GetArrayLength());
        Assert.Equal(0, pl.GetProperty("net").Cents("totalCents"));
        Assert.Equal(12, pl.GetProperty("months").GetArrayLength());

        var worth = await app.Api.Get("/api/reports/net-worth?accounts=");
        Assert.Equal((0, 0L), (worth.GetProperty("accounts").GetArrayLength(), worth.Cents("changeCents")));
        Assert.All(worth.GetProperty("months").EnumerateArray(), m => Assert.Equal(0, m.Cents("netCents")));

        var spending = await app.Api.Get("/api/reports/spending?accounts=");
        Assert.Equal((0, 0L), (spending.GetProperty("items").GetArrayLength(), spending.Cents("totalCents")));

        var balances = await app.Api.Get("/api/reports/balances?accounts=");
        Assert.Equal(0, balances.GetProperty("accounts").GetArrayLength());
        var combined = balances.GetProperty("combined").GetProperty("points").EnumerateArray().ToList();
        Assert.All(combined, p => Assert.Equal(0, p.Cents("cents")));
    }

    [Fact]
    public async Task A_stored_row_the_engine_refuses_fails_profit_and_loss_and_spending_as_it_fails_the_budget_read()
    {
        using var app = new FixedDateApp("2026-06-17");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 10_000, asAt: "2026-06-01");
        var card = await app.Api.CreateAccount("Card", group: "credit", openingCents: 0, asAt: "2026-06-01");
        // Income on a card is a shape the engine refuses (docs/SPEC.md 2.4); dated long before the range and on another account.
        await app.StoreAsync(r => r.Add(card, "2015-03-01", 500, t => t.IsIncome = true));

        var budget = await app.Api.GetResponse("/api/budget/2026-06");
        var budgetWords = await TestApi.Problem(budget, HttpStatusCode.Conflict);
        foreach (var report in new[] { "profit-loss", "spending" })
        {
            var response = await app.Api.GetResponse($"/api/reports/{report}?accounts={cash}");
            Assert.Equal(budgetWords, await TestApi.Problem(response, HttpStatusCode.Conflict));
        }
    }
}
