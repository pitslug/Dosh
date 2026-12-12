using System.Diagnostics;
using Budgeting.Api.Budget;
using Budgeting.Api.Data;
using Budgeting.Api.Tests.Import;
using Budgeting.Engine;
using Budgeting.Engine.Needs;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace Budgeting.Api.Tests.Budget;

/// <summary>
/// A budget read's cost does not grow with the distance between the last data month and the month viewed, or with one
/// far-dated row (a mistyped year): the engine works out an empty stretch of months once, not once per month, and its months share
/// one list of rows. Measured as the bytes the read allocates on its own thread (the engine run and the shaping are synchronous),
/// on a budget of 100 categories. Before the fix a read of 2999-12 allocated about 440 MB here and one row in 2206 about 80 MB.
/// What is left is <c>BudgetComputation</c> walking the run's months one by one (about 80 bytes a month, nothing per category;
/// TODO.md "Budget reads walk every month of the run"). All names and figures are invented.
/// </summary>
public class BudgetReadDistanceTests(ITestOutputHelper output)
{
    private const string Today = "2026-12-12";

    /// <summary>100 categories in ten groups, an opening balance, some allocations and spending near today.</summary>
    internal static async Task<List<Guid>> ArrangeAsync(FixedDateApp app)
    {
        var api = app.Api;
        var cash = await api.CreateAccount("Everyday", openingCents: 500_000, asAt: "2026-10-01");
        var categories = new List<Guid>();
        for (var g = 0; g < 10; g++)
        {
            var group = await api.CreateGroup($"Spend group {g}");
            for (var c = 0; c < 10; c++) categories.Add(await api.CreateCategory(group, $"Spend {g}-{c}"));
        }
        foreach (var month in new[] { "2026-10", "2026-11", "2026-12" })
            for (var i = 0; i < 5; i++) await app.Allocate(month, categories[i], 10_000 + i * 100);
        await api.CreateTransaction(new { accountId = cash, date = "2026-11-20", amountCents = -4_500, categoryId = categories[0] });
        return categories;
    }

    /// <summary>The bytes one budget read allocates on this thread: the whole-budget engine run and the month's shaping.</summary>
    private static long ReadBytes(BudgetSnapshot snapshot, YearMonth month)
    {
        // Once to warm every lazy path, then the measured read.
        _ = BudgetMonthShaper.Shape(BudgetComputation.Run(snapshot, month), Scale.Month, BudgetMode.Now);
        var before = GC.GetAllocatedBytesForCurrentThread();
        _ = BudgetMonthShaper.Shape(BudgetComputation.Run(snapshot, month), Scale.Month, BudgetMode.Now);
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    private static async Task<BudgetSnapshot> SnapshotAsync(FixedDateApp app)
    {
        await using var scope = app.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<CurrentBudget>().Set(TestHost.DefaultBudgetId);
        return await scope.ServiceProvider.GetRequiredService<BudgetSnapshotLoader>().LoadAsync();
    }

    [Fact]
    public async Task Viewing_a_far_month_or_having_one_far_dated_row_costs_about_what_a_near_month_costs()
    {
        using var app = new FixedDateApp(Today);
        var categories = await ArrangeAsync(app);
        var near = ReadBytes(await SnapshotAsync(app), new YearMonth(2026, 12));
        var farView = ReadBytes(await SnapshotAsync(app), new YearMonth(2999, 12));

        // One allocation dated 180 years ahead makes 2206 the last data month, so every read reaches it.
        await app.Allocate("2206-03", categories[7], 1_000);
        var farRowSnapshot = await SnapshotAsync(app);
        var farRow = ReadBytes(farRowSnapshot, new YearMonth(2026, 12));
        var farRowFarView = ReadBytes(farRowSnapshot, new YearMonth(2999, 12));

        output.WriteLine($"near {near:N0} B, 2999-12 {farView:N0} B, with a row in 2206 {farRow:N0} B, both {farRowFarView:N0} B");
        // A month worked out costs about a hundred bytes per category, so 973 years of months would cost hundreds of times a near
        // read; what is left of the distance is the walk over the months, a small part of one.
        foreach (var (what, bytes) in new[] { ("viewing 2999-12", farView), ("a row in 2206", farRow), ("both", farRowFarView) })
            Assert.True(bytes < near * 3, $"A read with {what} allocated {bytes:N0} bytes; a near month's read allocated {near:N0}.");
    }

    [MeasurementFact("BUDGET_DISTANCE_MEASURE")]
    public async Task Measure_a_near_and_a_far_budget_read()
    {
        using var app = new FixedDateApp(Today);
        var categories = await ArrangeAsync(app);
        async Task Time(string what, string month)
        {
            await app.Month(month); // warm
            var bytes = GC.GetTotalAllocatedBytes(precise: true);
            var clock = Stopwatch.StartNew();
            await app.Month(month);
            var wall = clock.Elapsed;
            output.WriteLine($"{what}: GET /budget/{month} {wall.TotalMilliseconds:F0} ms, {(GC.GetTotalAllocatedBytes(precise: true) - bytes) / 1_000_000.0:F1} MB allocated (whole process)");
        }
        await Time("100 categories", "2026-12");
        await Time("100 categories", "2999-12");
        await app.Allocate("2206-03", categories[7], 1_000);
        await Time("with a row in 2206", "2026-12");
        await Time("with a row in 2206", "2999-12");
    }
}
