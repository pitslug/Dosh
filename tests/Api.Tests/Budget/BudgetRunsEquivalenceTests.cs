using Budgeting.Api.Accounts;
using Budgeting.Api.Budget;
using Budgeting.Api.Data;
using Budgeting.Engine;
using Budgeting.Engine.Needs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using E = Budgeting.Engine.BudgetMaths;

namespace Budgeting.Api.Tests.Budget;

/// <summary>
/// A budget read walks the engine run's runs of months (a stretch of months with no data is one) instead of every calendar month,
/// and spare's later-month check judges such a stretch only where a need's rule can tell its months apart. No figure may change:
/// each walk is compared with the walk month by month it replaced, over the same engine run, and spare with the check made on a
/// history held month by month. Budgets with gaps, a far-dated row (2027, 2206) and far months viewed (2206, 2999), with weekly,
/// fortnightly and monthly needs, a need by a date and a monthly buffer, and a card (its payment category is hidden by
/// MoneyAhead). Every name and figure is invented.
/// </summary>
public class BudgetRunsEquivalenceTests
{
    private const string Today = "2026-12-12";

    private static async Task<(List<Guid> Categories, Guid Payment)> ArrangeAsync(FixedDateApp app, int seed)
    {
        var random = new Random(seed);
        var api = app.Api;
        var cash = await api.CreateAccount("Everyday", openingCents: 900_000, asAt: "2026-09-01");
        var card = await api.CreateAccount("Visa", group: "credit", openingCents: 0, asAt: "2026-09-01");
        var payment = (await api.Account(card)).GetProperty("paymentCategoryId").GetGuid();
        var group = await api.CreateGroup("Spending");
        var categories = new List<Guid>();
        for (var c = 0; c < 8; c++) categories.Add(await api.CreateCategory(group, $"Pot {c}"));
        await app.SetNeed(categories[0], "weekly", 1_500 + random.Next(3_000));
        await app.SetNeed(categories[1], "fortnightly", 3_000 + random.Next(4_000));
        await app.SetNeed(categories[2], "monthly", 6_000 + random.Next(9_000));
        await app.MonthlyBill("Insurance", categories[3], 4_000 + random.Next(6_000), 15, "2026-09-15");
        await api.Ok(api.Patch($"/api/categories/{categories[4]}", new { isMonthlyBuffer = true }));

        var months = Enumerable.Range(0, 10).Select(i => new YearMonth(2026, 9).AddMonths(i)).ToList();
        var gapStart = 2 + random.Next(5);
        var gapLength = random.Next(4);
        for (var i = 0; i < months.Count; i++)
        {
            if (i >= gapStart && i < gapStart + gapLength) continue;
            var m = months[i];
            foreach (var c in categories.Where(_ => random.Next(2) == 0)) await app.Allocate(m.ToString(), c, random.Next(-2_000, 20_000));
            if (random.Next(2) == 0) await app.Allocate(m.ToString(), payment, random.Next(0, 6_000));
            for (var k = random.Next(3); k > 0; k--)
                await api.CreateTransaction(new
                {
                    accountId = random.Next(3) == 0 ? card : cash,
                    date = new DateOnly(m.Year, m.Month, 1 + random.Next(28)).ToString("yyyy-MM-dd"),
                    amountCents = -(100 + random.Next(15_000)),
                    categoryId = categories[random.Next(categories.Count)],
                });
        }
        switch (seed % 3)
        {
            case 0: await app.Allocate("2206-03", categories[6], 1_000); break;
            case 1: await app.Allocate("2027-11", categories[7], 2_500); break;
            default: await api.CreateTransaction(new { accountId = cash, date = "2206-05-03", amountCents = -700, categoryId = categories[5] }); break;
        }
        return (categories, payment);
    }

    private static async Task<BudgetSnapshot> SnapshotAsync(FixedDateApp app)
    {
        await using var scope = app.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<CurrentBudget>().Set(TestHost.DefaultBudgetId);
        return await scope.ServiceProvider.GetRequiredService<BudgetSnapshotLoader>().LoadAsync();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public async Task Every_walk_of_a_budget_read_gives_what_walking_every_month_gives(int seed)
    {
        using var app = new FixedDateApp(Today);
        var (categories, payment) = await ArrangeAsync(app, seed);
        var snapshot = await SnapshotAsync(app);
        var inputs = snapshot.ToEngineInputs();
        var (first, lastData) = E.BudgetCalculator.DataMonths(inputs);
        var current = snapshot.CurrentMonth;
        var leaves = categories.Append(payment).ToList();
        var spareWithNeed = 0;

        foreach (var month in new[] { new YearMonth(2026, 11), current, new YearMonth(2027, 3), new YearMonth(2027, 8), new YearMonth(2206, 3), new YearMonth(2999, 12) })
        {
            var computation = BudgetComputation.Run(snapshot, month);
            // The same engine run, read month by month as the read did before (every month from the first data month).
            var end = new[] { month, current, lastData!.Value }.Max();
            var start = new[] { first!.Value, month, current }.Min();
            var months = E.BudgetCalculator.Calculate(inputs, start, end).Months;

            foreach (var id in leaves)
            {
                var lowest = months.Where(m => m.Month >= month).Min(m => m.Category(id).Available.Cents);
                Assert.True(lowest == computation.LowestAvailableFromMonth(id).Cents, $"Seed {seed}, {month}: lowest Available of {id}");
            }

            foreach (var (from, to) in new[] { (month < current ? month : current, month < current ? current : month), (month, month.AddMonths(12)), (start, end) })
            {
                var expected = Math.Min(months.Single(m => m.Month == month).Unallocated.Cents,
                    months.Where(m => m.Month >= from && m.Month <= to).Select(m => m.Unallocated.Cents).DefaultIfEmpty(long.MaxValue).Min());
                Assert.True(expected == computation.LowestUnallocated(from, to).Cents, $"Seed {seed}, {month}: lowest Unallocated {from} to {to}");
            }
            Assert.Equal(computation.LowestUnallocated(month < current ? month : current, month < current ? current : month), computation.LowestUnallocatedToToday());

            // Spare: the same check on a history held month by month (every month judged).
            var through = lastData!.Value > current ? lastData.Value : current;
            foreach (var id in categories)
            {
                var need = computation.Needs.GetValueOrDefault(id);
                NeedHistory? history = null;
                if (need is not null)
                {
                    var rows = months.Select(m => m.Category(id)).ToList();
                    history = new NeedHistory(first, start, rows.Select(r => r.Carry).ToList(), rows.Select(r => r.Allocated).ToList(), rows.Select(r => r.Available).ToList());
                }
                var expected = Spare.For(need, month, snapshot.Weekday, history, computation.Row(id).Allocated,
                    Money.FromCents(months.Where(m => m.Month >= month).Min(m => m.Category(id).Available.Cents)), through);
                Assert.True(expected == computation.Spare(id), $"Seed {seed}, {month}: spare of {id} ({need?.GetType().Name ?? "no need"})");
                if (need is not null && expected.IsPositive) spareWithNeed++;
            }
        }

        // Spare reached its later-month check for categories with needs (a spare above zero), or the comparison proves little.
        Assert.True(spareWithNeed >= 3, $"Seed {seed}: {spareWithNeed} spares above zero with a need");

        // MoneyAhead (payment categories hidden on close): the first month from today's holding money, month by month.
        var ahead = BudgetComputation.CalculateMoneyAhead(snapshot);
        var aheadEnd = lastData!.Value > current ? lastData.Value : current;
        var aheadMonths = E.BudgetCalculator.Calculate(inputs, current, aheadEnd).Months;
        foreach (var id in leaves)
        {
            var held = aheadMonths.Select(m => (m.Month, m.Category(id).Available.Cents)).FirstOrDefault(x => x.Cents != 0);
            Assert.Equal(held.Cents == 0 ? null : held, ahead.FirstHeld(id));
        }
    }
}
