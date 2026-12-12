using System.Data.Common;
using System.Diagnostics;
using Budgeting.Api.Payees;
using Budgeting.Api.Tests.Budget;
using Budgeting.Api.Tests.Import;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit.Abstractions;

namespace Budgeting.Api.Tests.Reports;

/// <summary>
/// What the reports cost (docs/SPEC.md 4.28, "Cost"): the same database reads for 10 transactions as for 1,000, so nothing is
/// read per row, per payee, per category or per month. All names and figures are invented.
/// </summary>
public class ReportReadCostTests
{
    internal sealed class CommandCounter : DbCommandInterceptor
    {
        public bool Counting { get; set; }
        public int Count { get; set; }
        public List<string> Commands { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (Counting)
            {
                Count++;
                Commands.Add(command.CommandText);
            }
            return ValueTask.FromResult(result);
        }
    }

    /// <summary>A budget of cash, a card, a loan and a tracking account with <paramref name="rows"/> rows spread over them.</summary>
    internal static async Task ArrangeAsync(FixedDateApp app, int rows)
    {
        var api = app.Api;
        var cash = await api.CreateAccount("Everyday", openingCents: 1_000_000, asAt: "2020-01-01");
        var card = await api.CreateAccount("Visa", group: "credit", openingCents: 0, asAt: "2020-01-01");
        var loan = await api.CreateAccount("Mortgage", group: "loan", openingCents: -40_000_000, asAt: "2020-01-01",
            loan: new { rateBasisPoints = 600, repaymentCents = 200_000, frequency = "monthly", nextDue = "2027-01-28" });
        var shares = await api.CreateAccount("Shares", group: "tracking", trackingKind: "investment", openingCents: 0, asAt: "2020-01-01");
        var payment = (await api.Account(loan)).GetProperty("paymentCategoryId").GetGuid();
        var group = await api.CreateGroup("Spend");
        var parent = await api.CreateCategory(group, "Car");
        var categories = new List<Guid> { await api.CreateCategory(group, "Food"), await api.CreateCategory(group, "Fuel", parent), await api.CreateCategory(group, "Rego", parent) };

        await app.WithDbAsync(async db =>
        {
            var payees = Enumerable.Range(0, Math.Min(rows, 300)).Select(i => new Payee { Name = $"Payee {i}" }).ToList();
            db.AddRange(payees);
            var r = new ReportKit.Rows(db);
            var newest = new DateOnly(2026, 12, 4);
            for (var i = 0; i < rows; i++)
            {
                var date = newest.AddDays(-(i % 3_000)).ToString("yyyy-MM-dd");
                var payee = payees[i % payees.Count].Id;
                switch (i % 5)
                {
                    case 0: r.Add(cash, date, -100 - i, t => { t.CategoryId = categories[i % 3]; t.PayeeId = payee; }); break;
                    case 1: r.Add(card, date, -200 - i, t => { t.CategoryId = categories[i % 3]; t.PayeeId = payee; }); break;
                    case 2: r.Add(cash, date, 5_000 + i, t => { t.IsIncome = true; t.PayeeId = payee; }); break;
                    case 3: r.Pair(cash, loan, date, 1_000, fromLeg: t => t.CategoryId = payment); break;
                    default: r.Valuation(shares, date, 10_000 + i); break;
                }
            }
            await db.SaveChangesAsync();
        });
    }

    [Theory]
    [InlineData("profit-loss?range=last-12-months")]
    [InlineData("profit-loss?range=all")]
    [InlineData("spending?range=last-12-months&by=payee&focus=no-payee")]
    [InlineData("spending?range=all")]
    [InlineData("net-worth?range=last-12-months")]
    [InlineData("net-worth?range=all")]
    [InlineData("balances?range=last-12-months")]
    [InlineData("balances?range=all")]
    public async Task A_report_reads_the_same_for_ten_transactions_as_for_a_thousand(string path)
    {
        async Task<(int Count, List<string> Commands)> ReadsAsync(int rows)
        {
            var counter = new CommandCounter();
            using var app = new FixedDateApp("2026-12-10", counter);
            await ArrangeAsync(app, rows);
            await app.Api.Get($"/api/reports/{path}");
            counter.Commands.Clear();
            counter.Count = 0;
            counter.Counting = true;
            await app.Api.Get($"/api/reports/{path}");
            counter.Counting = false;
            return (counter.Count, counter.Commands.ToList());
        }

        var few = await ReadsAsync(10);
        var many = await ReadsAsync(1_000);
        Assert.True(few.Count == many.Count, $"10 rows: {few.Count} reads; 1,000 rows: {many.Count} reads.\n" + string.Join("\n---\n", many.Commands));
        // The transactions are read once at most.
        Assert.True(many.Commands.Count(c => c.Contains("FROM \"Transactions\"", StringComparison.Ordinal)) <= 1 + (path.Contains("range=all", StringComparison.Ordinal) ? 1 : 0),
            string.Join("\n---\n", many.Commands));
    }
}

/// <summary>
/// How long each report takes over 50,000 transactions (docs/SPEC.md 4.28: within a second on the owner's machine). A measurement,
/// skipped unless <c>REPORTS_MEASURE=1</c>.
/// </summary>
public class ReportMeasurement(ITestOutputHelper output)
{
    [MeasurementFact("REPORTS_MEASURE")]
    public async Task Each_report_over_fifty_thousand_transactions()
    {
        using var app = new FixedDateApp("2026-12-10");
        await ReportReadCostTests.ArrangeAsync(app, 50_000);
        foreach (var path in new[] { "profit-loss?range=all", "spending?range=all&by=payee", "net-worth?range=all", "balances?range=all" })
        {
            await app.Api.Get($"/api/reports/{path}");
            var times = new List<long>();
            for (var i = 0; i < 3; i++)
            {
                var clock = Stopwatch.StartNew();
                await app.Api.Get($"/api/reports/{path}");
                times.Add(clock.ElapsedMilliseconds);
            }
            output.WriteLine($"{path}: {string.Join(", ", times)} ms (best {times.Min()} ms).");
        }
    }
}
