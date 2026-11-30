using Budgeting.Api.Tests.Budget;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Payees;

/// <summary>
/// A merge changes one field (docs/SPEC.md 4.12): it never runs bill and pay matching, so links, balances and the budget
/// month stay as they were; and pay matching by name looks at a payee's other names too. Fixed today, invented names.
/// </summary>
public class PayeeMergeMatchingTests
{
    private const string Today = "2026-11-20";

    private static async Task<Guid> PayeeIdAsync(TestApi api, string name) =>
        (await api.Get("/api/payees?query=" + Uri.EscapeDataString(name))).EnumerateArray().Single(p => p.Str("name") == name).Id();

    private static async Task<Dictionary<Guid, (Guid? Item, DateOnly? Date)>> LinksAsync(FixedDateApp app, Guid account)
    {
        var links = new Dictionary<Guid, (Guid?, DateOnly?)>();
        await app.WithDbAsync(async db => links = await db.Set<Transaction>().Where(t => t.AccountId == account)
            .ToDictionaryAsync(t => t.Id, t => (t.ScheduledItemId, t.ScheduledDate)));
        return links;
    }

    private static async Task<string> FiguresAsync(TestApi api, Guid account) => string.Join("\n",
        (await api.Get("/api/budget/2026-11")).GetRawText(),
        (await api.Get("/api/accounts")).GetRawText(),
        // The moved rows show their new payee; everything else about them, running balances included, stays.
        Budgets.BudgetKit.WithoutIds((await api.Get($"/api/accounts/{account}/transactions")).GetRawText().Replace("Old Employer", "Acme Payroll Pty")));

    [Fact]
    public async Task A_merge_onto_a_payee_whose_name_holds_a_pays_name_links_nothing_and_changes_no_figure()
    {
        using var app = new FixedDateApp(Today);
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100000);
        var pay = (await app.CreateScheduled(new
        {
            kind = "pay", name = "Acme Payroll", amountCents = 300000, accountId = cash, startDate = "2026-11-01",
            schedule = new { pattern = "monthlyOnDay", dayOfMonth = 14 },
        })).Id();
        // Rows that would fit the pay, if only their payee's name held the pay's name.
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-14", amountCents = 300000, payeeName = "Old Employer", isIncome = true });
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-15", amountCents = 2500, payeeName = "Old Employer", isIncome = true });
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-03", amountCents = -100, payeeName = "Acme Payroll Pty", categoryId = await app.Api.Spending() });
        var before = await LinksAsync(app, cash);
        Assert.All(before.Values, l => Assert.Null(l.Item));
        var figures = await FiguresAsync(app.Api, cash);

        await app.Api.Ok(app.Api.Post($"/api/payees/{await PayeeIdAsync(app.Api, "Old Employer")}/merge",
            new { intoId = await PayeeIdAsync(app.Api, "Acme Payroll Pty") }));

        Assert.Equal(before, await LinksAsync(app, cash));
        Assert.Equal(figures, await FiguresAsync(app.Api, cash));
        Assert.NotEqual(Guid.Empty, pay);
    }

    [Fact]
    public async Task After_a_merge_rows_arriving_under_the_merged_name_still_settle_the_pay()
    {
        using var app = new FixedDateApp(Today);
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100000, asAt: "2026-09-01");
        var pay = (await app.CreateScheduled(new
        {
            kind = "pay", name = "Acme Payroll", amountCents = 300000, accountId = cash, startDate = "2026-10-01",
            schedule = new { pattern = "monthlyOnDay", dayOfMonth = 14 },
        })).Id();
        var october = (await app.Api.CreateTransaction(new
        {
            accountId = cash, date = "2026-10-14", amountCents = 300000, payeeName = "ACME PAYROLL 123", isIncome = true,
        })).Id();
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-09-20", amountCents = 100, payeeName = "Acme", isIncome = true });
        Assert.Equal((pay, new DateOnly(2026, 10, 14)), (await LinksAsync(app, cash))[october]);

        await app.Api.Ok(app.Api.Post($"/api/payees/{await PayeeIdAsync(app.Api, "ACME PAYROLL 123")}/merge",
            new { intoId = await PayeeIdAsync(app.Api, "Acme") }));
        Assert.Equal((pay, new DateOnly(2026, 10, 14)), (await LinksAsync(app, cash))[october]);

        var november = (await app.Api.Ingest(cash, new { importId = "acme:nov", date = "2026-11-14", amountCents = 300000, payeeName = "ACME PAYROLL 123" }))
            .GetProperty("results")[0].GetProperty("transactionId").GetGuid();

        var row = (await app.Api.Transaction(cash, november));
        Assert.Equal("Acme", row.Str("payeeName"));
        Assert.Equal((pay, new DateOnly(2026, 11, 14)), (await LinksAsync(app, cash))[november]);
    }
}
