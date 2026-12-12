using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Budgeting.Api.Categories;
using Budgeting.Api.Tests.Budget;

namespace Budgeting.Api.Tests.Reports;

/// <summary>
/// Profit and loss (docs/SPEC.md 4.28): income by payee and spending by group, category and line item, a column per month, the
/// total and the average of the whole months, rounded half away from zero. All names and figures are invented.
/// </summary>
public class ProfitLossTests
{
    private const string Range = "range=custom&from=2026-03-15&to=2026-06-17";

    private sealed record World(Guid Cash, Guid Card, Guid Loan, Guid Shares, Guid Groceries, Guid Rent, Guid Car, Guid Fuel, Guid Rego, Guid Bus,
        Guid LoanPayment, Guid Living, Guid Transport);

    private static async Task<World> ArrangeAsync(FixedDateApp app)
    {
        var api = app.Api;
        var cash = await api.CreateAccount("Everyday", openingCents: 100_000, asAt: "2026-01-01");
        var card = await api.CreateAccount("Visa", group: "credit", openingCents: 0, asAt: "2026-01-01");
        var loan = await api.CreateAccount("Mortgage", group: "loan", openingCents: -40_000_000, asAt: "2026-01-01",
            loan: new { rateBasisPoints = 600, repaymentCents = 200_000, frequency = "monthly", nextDue = "2026-07-28" });
        var shares = await api.CreateAccount("Shares", group: "tracking", trackingKind: "investment", openingCents: 1_000_000, asAt: "2026-01-01");
        var loanPayment = (await api.Account(loan)).GetProperty("paymentCategoryId").GetGuid();
        var living = await api.CreateGroup("Living");
        var groceries = await api.CreateCategory(living, "groceries");
        var rent = await api.CreateCategory(living, "Rent");
        var transport = await api.CreateGroup("Transport");
        var car = await api.CreateCategory(transport, "Car");
        var fuel = await api.CreateCategory(transport, "Fuel", car);
        var rego = await api.CreateCategory(transport, "Rego", car);
        var bus = await api.CreateCategory(transport, "Bus");
        var unused = await api.CreateCategory(transport, "Parking");

        await app.StoreAsync(r =>
        {
            var employer = r.Payee("Employer");
            var acme = r.Payee("acme");
            var corner = r.Payee("Corner Store");
            var servo = r.Payee("Servo");
            r.Add(cash, "2026-03-20", 300_000, t => { t.IsIncome = true; t.PayeeId = employer.Id; });
            r.Add(cash, "2026-04-15", 300_000, t => { t.IsIncome = true; t.PayeeId = employer.Id; });
            r.Add(cash, "2026-05-15", 300_000, t => { t.IsIncome = true; t.PayeeId = employer.Id; });
            r.Add(cash, "2026-06-01", 1_000, t => { t.IsIncome = true; t.PayeeId = acme.Id; });
            r.Add(cash, "2026-06-02", -1_000, t => { t.IsIncome = true; t.PayeeId = acme.Id; });
            // Before the range: not counted.
            r.Add(cash, "2026-03-10", -99_999, t => t.CategoryId = groceries);
            r.Add(cash, "2026-04-05", -10_000, t => { t.CategoryId = groceries; t.PayeeId = corner.Id; });
            r.Add(cash, "2026-05-05", -12_001, t => { t.CategoryId = groceries; t.PayeeId = corner.Id; });
            // Card spending counts on the day it is spent; paying the card counts nothing.
            r.Add(card, "2026-06-05", -3_000, t => { t.CategoryId = groceries; t.PayeeId = corner.Id; });
            r.Pair(cash, card, "2026-06-10", 3_000);
            r.Add(cash, "2026-04-01", -150_000, t => t.CategoryId = rent);
            r.Add(cash, "2026-05-01", -150_000, t => t.CategoryId = rent);
            // A split: each line its own entry.
            var split = r.Add(cash, "2026-04-20", -9_000, t => t.PayeeId = servo.Id);
            r.Add(cash, "2026-04-20", -6_000, t => { t.SplitParentId = split.Id; t.CategoryId = fuel; t.PayeeId = servo.Id; });
            r.Add(cash, "2026-04-20", -3_000, t => { t.SplitParentId = split.Id; t.CategoryId = rego; t.PayeeId = servo.Id; });
            // A refund of one cent: minus spending, whose average is minus half a cent.
            r.Add(cash, "2026-05-12", 1, t => t.CategoryId = bus);
            // A loan repayment written by hand counts in full under the loan's payment category; interest counts nothing.
            r.Pair(cash, loan, "2026-05-28", 200_000, fromLeg: t => t.CategoryId = loanPayment);
            r.Add(loan, "2026-05-31", -1_000);
            // Uncategorised spending.
            r.Add(cash, "2026-05-09", -700, t => t.State = Budgeting.Api.Transactions.TransactionState.Uncleared);
            // A lone income leg from the tracking account: listed under that account.
            r.Add(cash, "2026-04-25", 2_501, t => { t.IsIncome = true; t.TransferAccountId = shares; });
            // A balancing row counts as neither.
            r.Add(cash, "2026-05-30", 50, t => { t.IsIncome = true; t.IsBalancing = true; });
        });
        Assert.NotEqual(Guid.Empty, unused);
        return new World(cash, card, loan, shares, groceries, rent, car, fuel, rego, bus, loanPayment, living, transport);
    }

    private static void Figures(JsonElement row, long[] months, long total, long? average)
    {
        Assert.Equal(months, row.CentsArray("months"));
        Assert.Equal(total, row.Cents("totalCents"));
        Assert.Equal(average, row.NullableCents("averageCents"));
    }

    [Fact]
    public async Task Income_rows_are_by_payee_and_spending_by_group_category_and_line_item_with_whole_month_averages()
    {
        using var app = new FixedDateApp("2026-06-17");
        var w = await ArrangeAsync(app);
        var pl = await app.Api.Get($"/api/reports/profit-loss?{Range}");

        Assert.Equal(("2026-03-15", "2026-06-17"), (pl.Str("from"), pl.Str("to")));
        Assert.Equal(["2026-03", "2026-04", "2026-05", "2026-06"], pl.Strings("months", "month"));
        Assert.Equal([false, true, true, false], pl.GetProperty("months").EnumerateArray().Select(m => m.GetProperty("whole").GetBoolean()).ToArray());
        Assert.Equal(4, pl.GetProperty("accountIds").GetArrayLength());

        // Income: by payee name with case ignored; a payee whose lines add up to nothing is still listed.
        var income = pl.GetProperty("income");
        var rows = income.GetProperty("rows").EnumerateArray().ToList();
        Assert.Equal(["acme", "Employer", "Shares (transfer)"], rows.Select(r => r.Str("name")).ToArray());
        Assert.Equal($"transfer:{w.Shares}", rows[2].Str("key"));
        Figures(rows[0], [0, 0, 0, 0], 0, 0);
        Figures(rows[1], [300_000, 300_000, 300_000, 0], 900_000, 300_000);
        Figures(rows[2], [0, 2_501, 0, 0], 2_501, 1_251);
        Figures(income, [300_000, 302_501, 300_000, 0], 902_501, 301_251);

        // Spending: groups in the budget page's order, categories with a line only, parents summing their line items.
        var spending = pl.GetProperty("spending");
        var groups = spending.GetProperty("groups").EnumerateArray().ToList();
        var tree = (await app.Api.Get("/api/categories")).EnumerateArray().ToList();
        var listedIds = groups.Select(g => g.GetProperty("groupId").GetGuid()).ToList();
        Assert.Equal(tree.Select(g => g.Id()).Where(listedIds.Contains).ToList(), listedIds);
        Assert.Equal(3, groups.Count);

        var living = groups.Single(g => g.GetProperty("groupId").GetGuid() == w.Living);
        Assert.Equal("Living", living.Str("name"));
        var livingRows = living.GetProperty("categories").EnumerateArray().ToList();
        Assert.Equal([w.Groceries.ToString(), w.Rent.ToString()], livingRows.Select(c => c.Str("key")).ToArray());
        Assert.Equal(["groceries", "Rent"], livingRows.Select(c => c.Str("name")).ToArray());
        Figures(livingRows[0], [0, 10_000, 12_001, 3_000], 25_001, 11_001);
        Assert.Equal(JsonValueKind.Null, livingRows[0].GetProperty("items").ValueKind);
        Figures(livingRows[1], [0, 150_000, 150_000, 0], 300_000, 150_000);
        Figures(living, [0, 160_000, 162_001, 3_000], 325_001, 161_001);

        var transport = groups.Single(g => g.GetProperty("groupId").GetGuid() == w.Transport);
        var transportRows = transport.GetProperty("categories").EnumerateArray().ToList();
        Assert.Equal([w.Car.ToString(), w.Bus.ToString()], transportRows.Select(c => c.Str("key")).ToArray());
        var items = transportRows[0].GetProperty("items").EnumerateArray().ToList();
        Assert.Equal([("Fuel", w.Fuel.ToString()), ("Rego", w.Rego.ToString())], items.Select(i => (i.Str("name")!, i.Str("key")!)).ToArray());
        Figures(items[0], [0, 6_000, 0, 0], 6_000, 3_000);
        Figures(items[1], [0, 3_000, 0, 0], 3_000, 1_500);
        Figures(transportRows[0], [0, 9_000, 0, 0], 9_000, 4_500);
        Figures(transportRows[1], [0, 0, -1, 0], -1, -1);
        Figures(transport, [0, 9_000, -1, 0], 8_999, 4_500);

        var payments = groups.Single(g => g.GetProperty("groupId").GetGuid() != w.Living && g.GetProperty("groupId").GetGuid() != w.Transport);
        var paymentRow = Assert.Single(payments.GetProperty("categories").EnumerateArray());
        Assert.Equal((w.LoanPayment.ToString(), "Mortgage"), (paymentRow.Str("key"), paymentRow.Str("name")));
        Figures(paymentRow, [0, 0, 200_000, 0], 200_000, 100_000);

        var uncategorised = spending.GetProperty("uncategorised");
        Assert.Equal("uncategorised", uncategorised.Str("key"));
        Figures(uncategorised, [0, 0, 700, 0], 700, 350);
        Figures(spending, [0, 169_000, 362_700, 3_000], 534_700, 265_850);

        Figures(pl.GetProperty("net"), [300_000, 133_501, -62_700, -3_000], 367_801, 35_401);
    }

    [Fact]
    public async Task With_no_whole_month_every_average_is_null()
    {
        using var app = new FixedDateApp("2026-06-17");
        await ArrangeAsync(app);
        var pl = await app.Api.Get("/api/reports/profit-loss?range=this-month");
        Assert.Equal(["2026-06"], pl.Strings("months", "month"));
        Assert.Equal(JsonValueKind.Null, pl.GetProperty("net").GetProperty("averageCents").ValueKind);
        Assert.Equal(JsonValueKind.Null, pl.GetProperty("income").GetProperty("averageCents").ValueKind);
        Assert.Equal(JsonValueKind.Null, pl.GetProperty("spending").GetProperty("averageCents").ValueKind);
        Assert.All(pl.GetProperty("income").GetProperty("rows").EnumerateArray(), r => Assert.Equal(JsonValueKind.Null, r.GetProperty("averageCents").ValueKind));
        Assert.Equal(JsonValueKind.Null, pl.GetProperty("spending").GetProperty("uncategorised").ValueKind);
    }

    [Fact]
    public async Task Leaving_an_account_out_drops_its_lines_and_never_changes_how_the_other_leg_is_judged()
    {
        using var app = new FixedDateApp("2026-06-17");
        var w = await ArrangeAsync(app);
        var pl = await app.Api.Get($"/api/reports/profit-loss?{Range}&accounts={w.Card}");
        Assert.Equal([w.Card.ToString()], pl.GetProperty("accountIds").EnumerateArray().Select(x => x.GetString()).ToArray());
        Assert.Equal(0, pl.GetProperty("income").GetProperty("rows").GetArrayLength());
        var group = Assert.Single(pl.GetProperty("spending").GetProperty("groups").EnumerateArray());
        var row = Assert.Single(group.GetProperty("categories").EnumerateArray());
        Figures(row, [0, 0, 0, 3_000], 3_000, 0);

        // The loan payment's cash leg on its own still counts in full; the loan leg gives nothing.
        var loanOnly = await app.Api.Get($"/api/reports/profit-loss?{Range}&accounts={w.Loan}");
        Assert.Equal(0, loanOnly.GetProperty("spending").GetProperty("groups").GetArrayLength());
        var cashOnly = await app.Api.Get($"/api/reports/profit-loss?{Range}&accounts={w.Cash}");
        Assert.Contains(cashOnly.GetProperty("spending").GetProperty("groups").EnumerateArray().SelectMany(g => g.GetProperty("categories").EnumerateArray()),
            c => c.Str("key") == w.LoanPayment.ToString() && c.Cents("totalCents") == 200_000);
    }

    [Fact]
    public async Task Categories_tied_on_sort_order_are_ordered_by_name_with_case_ignored_then_id_and_hidden_ones_count()
    {
        using var app = new FixedDateApp("2026-06-17");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100_000, asAt: "2026-01-01");
        var group = await app.Api.CreateGroup("Odds");
        Guid zed = Guid.Empty, beta = Guid.Empty, alpha = Guid.Empty, twinLow = new("00000000-0000-0000-0000-0000000000a1"), twinHigh = new("00000000-0000-0000-0000-0000000000a2");
        await app.WithDbAsync(async db =>
        {
            Category Add(string name, int sort, Guid? id = null)
            {
                var c = new Category { GroupId = group, Name = name, SortOrder = sort };
                if (id is Guid given) c.Id = given;
                db.Add(c);
                return c;
            }
            zed = Add("Zed", 1).Id;
            beta = Add("beta", 5).Id;
            alpha = Add("Alpha", 5).Id;
            // Twins: one name, one sort order (a stored state only old data can hold); the hidden one still counts.
            Add("Twin", 9, twinHigh);
            Add("twin", 9, twinLow).IsHidden = true;
            await db.SaveChangesAsync();
        });
        await app.StoreAsync(r =>
        {
            foreach (var c in new[] { twinHigh, twinLow, beta, alpha, zed }) r.Add(cash, "2026-06-03", -100, t => t.CategoryId = c);
        });
        var pl = await app.Api.Get("/api/reports/profit-loss?range=this-month");
        var odds = pl.GetProperty("spending").GetProperty("groups").EnumerateArray().Single(g => g.GetProperty("groupId").GetGuid() == group);
        Assert.Equal([zed, alpha, beta, twinLow, twinHigh], odds.GetProperty("categories").EnumerateArray().Select(c => Guid.Parse(c.Str("key")!)).ToArray());
    }

    [Fact]
    public async Task Spending_the_group_shape_cannot_show_fails_profit_and_loss_rather_than_being_dropped()
    {
        using var app = new FixedDateApp("2026-06-17");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100_000, asAt: "2026-01-01");
        var group = await app.Api.CreateGroup("Deep");
        var grandchild = new Guid("00000000-0000-0000-0000-00000000dee9");
        // A line item under a line item: only hand-made data holds one.
        await app.WithDbAsync(async db =>
        {
            var top = new Category { GroupId = group, Name = "Top", SortOrder = 1 };
            var middle = new Category { GroupId = group, Name = "Middle", SortOrder = 1, ParentId = top.Id };
            db.AddRange(top, middle, new Category { Id = grandchild, GroupId = group, Name = "Grandchild", SortOrder = 1, ParentId = middle.Id });
            await db.SaveChangesAsync();
        });
        await app.StoreAsync(r => r.Add(cash, "2026-06-03", -2_300, t => t.CategoryId = grandchild));

        var response = await app.Api.GetResponse("/api/reports/profit-loss?range=this-month");
        Assert.Equal(
            $"The budget could not be worked out from the stored data: Category {grandchild} holds spending but is not a top-level category or a line item of one, so Profit and loss cannot show it.",
            await TestApi.Problem(response, System.Net.HttpStatusCode.Conflict));

        // Spending lists leaves by name and still shows it.
        var spending = await app.Api.Get("/api/reports/spending?range=this-month");
        var item = Assert.Single(spending.GetProperty("items").EnumerateArray());
        Assert.Equal(("Middle: Grandchild", 2_300L), (item.Str("name"), item.Cents("totalCents")));
    }

    [Fact]
    public async Task A_closed_account_counts_like_any_other()
    {
        using var app = new FixedDateApp("2026-06-17");
        var cash = await app.Api.CreateAccount("Old bank", openingCents: 0, asAt: "2026-01-01");
        var food = await app.Api.NewCategory("Groceries");
        await app.StoreAsync(r => r.Add(cash, "2026-06-03", -4_200, t => t.CategoryId = food));
        await app.WithDbAsync(async db =>
        {
            (await db.Set<Budgeting.Api.Accounts.Account>().FindAsync(cash))!.IsClosed = true;
            await db.SaveChangesAsync();
        });
        var pl = await app.Api.Get("/api/reports/profit-loss?range=this-month");
        Assert.Equal(4_200, pl.GetProperty("spending").Cents("totalCents"));
        Assert.Contains(cash.ToString(), pl.GetProperty("accountIds").EnumerateArray().Select(x => x.GetString()));
    }

    [Fact]
    public async Task A_balancing_row_a_person_has_categorised_counts_in_profit_and_loss_and_spending_as_the_budget_counts_it()
    {
        // The worked example of the 0.9.0 review: pay, groceries, and a reconcile's balancing row on cash and on a card, each
        // then given Bank fees by hand. IsBalancing stays set; the budget counts both rows under Bank fees, and so must the reports.
        using var app = new FixedDateApp("2026-11-30");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 0, asAt: "2026-11-01");
        var card = await app.Api.CreateAccount("Visa", group: "credit", openingCents: 0, asAt: "2026-11-01");
        var groceries = await app.Category("Groceries");
        var fees = await app.Category("Bank fees");
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-01", amountCents = 500_000, isIncome = true, payeeName = "Employer", cleared = true });
        await app.Api.CreateTransaction(new { accountId = cash, date = "2026-11-10", amountCents = -25_000, categoryId = groceries, payeeName = "Corner Store", cleared = true });
        await app.Api.Ok(app.Api.Post($"/api/accounts/{cash}/reconcile", new { bankBalanceCents = 466_260, addBalancingTransaction = true }));
        await app.Api.Ok(app.Api.Post($"/api/accounts/{card}/reconcile", new { bankBalanceCents = -1_200, addBalancingTransaction = true }));
        foreach (var account in new[] { cash, card })
        {
            var balancing = (await app.Api.Transactions(account)).EnumerateArray().Single(r => r.Str("memo") == "Balancing transaction");
            await app.Api.Ok(app.Api.Patch($"/api/transactions/{balancing.Id()}", new { categoryId = fees }));
        }
        await app.WithDbAsync(async db =>
            Assert.Equal(2, await db.Set<Budgeting.Api.Transactions.Transaction>().CountAsync(t => t.IsBalancing && t.CategoryId == fees)));

        var budget = await app.Month("2026-11");
        Assert.Equal(-9_940, budget.Figures(fees).Cents("activityCents"));

        var pl = await app.Api.Get("/api/reports/profit-loss?range=this-month");
        var spending = pl.GetProperty("spending");
        var feesRow = spending.GetProperty("groups").EnumerateArray()
            .SelectMany(g => g.GetProperty("categories").EnumerateArray())
            .Single(c => c.Str("key") == fees.ToString());
        Assert.Equal(-budget.Figures(fees).Cents("activityCents"), feesRow.Cents("totalCents"));
        Assert.Equal(34_940, spending.Cents("totalCents"));
        Assert.Equal(500_000 - 34_940, pl.GetProperty("net").Cents("totalCents"));

        var bySpending = await app.Api.Get("/api/reports/spending?range=this-month");
        var item = bySpending.GetProperty("items").EnumerateArray().Single(i => i.Str("key") == fees.ToString());
        Assert.Equal(9_940, item.Cents("totalCents"));
    }
}
