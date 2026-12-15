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

        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            if (Counting)
            {
                Count++;
                Commands.Add(command.CommandText);
            }
            return result;
        }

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

    /// <summary>
    /// A budget of <paramref name="rows"/> rows. The larger arrangement (<paramref name="wide"/>) also has more of everything a
    /// report might read once per item: accounts of every group (two tracking accounts with valuations), groups, categories and
    /// line items, payees, and an earlier opening date, so more months under <c>all</c>. Equal reads for the two sizes then prove
    /// nothing is read per row, account, category, group, payee or month.
    /// </summary>
    internal static async Task ArrangeAsync(FixedDateApp app, int rows, bool wide)
    {
        var api = app.Api;
        var breadth = wide ? 3 : 1;
        var asAt = wide ? "2018-01-01" : "2026-09-01";
        var cash = new List<Guid>();
        var cards = new List<Guid>();
        var loans = new List<Guid>();
        var tracking = new List<Guid>();
        var payments = new List<Guid>();
        for (var a = 0; a < breadth; a++)
        {
            cash.Add(await api.CreateAccount($"Everyday {a}", openingCents: 1_000_000, asAt: asAt));
            cards.Add(await api.CreateAccount($"Visa {a}", group: "credit", openingCents: 0, asAt: asAt));
            var loan = await api.CreateAccount($"Mortgage {a}", group: "loan", openingCents: -40_000_000, asAt: asAt,
                loan: new { rateBasisPoints = 600, repaymentCents = 200_000, frequency = "monthly", nextDue = "2027-01-28" });
            loans.Add(loan);
            payments.Add((await api.Account(loan)).GetProperty("paymentCategoryId").GetGuid());
        }
        for (var a = 0; a < (wide ? 2 : 1); a++)
            tracking.Add(await api.CreateAccount($"Shares {a}", group: "tracking", trackingKind: "investment", openingCents: 0, asAt: asAt));
        var categories = new List<Guid>();
        for (var g = 0; g < breadth; g++)
        {
            var group = await api.CreateGroup($"Spend {g}");
            var parent = await api.CreateCategory(group, $"Car {g}");
            categories.Add(await api.CreateCategory(group, $"Food {g}"));
            categories.Add(await api.CreateCategory(group, $"Fuel {g}", parent));
            categories.Add(await api.CreateCategory(group, $"Rego {g}", parent));
        }

        await app.WithDbAsync(async db =>
        {
            var payees = Enumerable.Range(0, Math.Min(rows, 300)).Select(i => new Payee { Name = $"Payee {i}" }).ToList();
            db.AddRange(payees);
            var r = new ReportKit.Rows(db);
            var newest = new DateOnly(2026, 12, 4);
            for (var i = 0; i < rows; i++)
            {
                var date = newest.AddDays(-(i % (wide ? 3_000 : 60))).ToString("yyyy-MM-dd");
                var payee = payees[i % payees.Count].Id;
                var category = categories[i % categories.Count];
                var n = i / 5;
                switch (i % 5)
                {
                    case 0: r.Add(cash[n % cash.Count], date, -100 - i, t => { t.CategoryId = category; t.PayeeId = payee; }); break;
                    case 1: r.Add(cards[n % cards.Count], date, -200 - i, t => { t.CategoryId = category; t.PayeeId = payee; }); break;
                    case 2: r.Add(cash[n % cash.Count], date, 5_000 + i, t => { t.IsIncome = true; t.PayeeId = payee; }); break;
                    case 3: r.Pair(cash[n % cash.Count], loans[n % loans.Count], date, 1_000, fromLeg: t => t.CategoryId = payments[n % loans.Count]); break;
                    default: r.Valuation(tracking[n % tracking.Count], date, 10_000 + i); break;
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
    [InlineData("spending?range=last-12-months&focus={first}")]
    [InlineData("spending?range=last-12-months&focus={first}&month=2026-11")]
    [InlineData("spending?range=all&by=payee&focus={first}")]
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
            await ArrangeAsync(app, rows, wide: rows > 10);
            // {first} is the largest item of the answer without a focus, so the focus names an item, and its transactions are
            // read, at both sizes.
            var asked = path;
            if (path.Contains("{first}", StringComparison.Ordinal))
            {
                var plain = await app.Api.Get($"/api/reports/{path.Replace("&focus={first}", "", StringComparison.Ordinal)}");
                asked = path.Replace("{first}", plain.GetProperty("items")[0].GetProperty("key").GetString(), StringComparison.Ordinal);
            }
            await app.Api.Get($"/api/reports/{asked}");
            counter.Commands.Clear();
            counter.Count = 0;
            counter.Counting = true;
            var answer = await app.Api.Get($"/api/reports/{asked}");
            counter.Counting = false;
            if (path.Contains("{first}", StringComparison.Ordinal))
                Assert.True(answer.GetProperty("focus").GetProperty("transactions").GetProperty("count").GetInt32() > 0, asked);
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
        await ReportReadCostTests.ArrangeAsync(app, 50_000, wide: true);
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
