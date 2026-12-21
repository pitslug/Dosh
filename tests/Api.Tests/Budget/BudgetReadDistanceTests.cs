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
/// on a budget of 100 categories, four of them with weekly, fortnightly and monthly needs and a need by a date that are sources of
/// spare money (whose later-month check reaches the last data month). Before the fixes a read of 2999-12 allocated about 440 MB here
/// and one row in 2206 about 80 MB; after the engine's fix, <c>BudgetComputation</c> still walked every month (about 1.6 MB for
/// 2999-12), and until 21 December 2026 spare judged a need by a date month by month (about 2.4 MB more for a row in 2206). All
/// names and figures are invented.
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
        // Needs below what is allocated, so each is a source with spare money and its later months are checked.
        await app.SetNeed(categories[0], "weekly", 1_000);
        await app.SetNeed(categories[1], "fortnightly", 2_000);
        await app.SetNeed(categories[2], "monthly", 5_000);
        await app.MonthlyBill("Rent", categories[3], 2_000, 15, "2026-10-01");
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

        // One allocation after a gap of months: first nine months ahead, then 180 years ahead (2206 becomes the last data month,
        // so every read and every source's later-month check reaches it). The same shape at two distances.
        await app.Allocate("2027-09", categories[7], 1_000);
        var nearRowSnapshot = await SnapshotAsync(app);
        var nearRow = ReadBytes(nearRowSnapshot, new YearMonth(2026, 12));
        var nearRowFarView = ReadBytes(nearRowSnapshot, new YearMonth(2999, 12));
        await app.Allocate("2027-09", categories[7], 0);
        await app.Allocate("2206-03", categories[7], 1_000);
        var farRowSnapshot = await SnapshotAsync(app);
        var farRow = ReadBytes(farRowSnapshot, new YearMonth(2026, 12));
        var farRowFarView = ReadBytes(farRowSnapshot, new YearMonth(2999, 12));

        output.WriteLine($"near {near:N0} B, 2999-12 {farView:N0} B; a row in 2027-09 {nearRow:N0} B ({nearRowFarView:N0} B viewing 2999-12); " +
            $"a row in 2206-03 {farRow:N0} B ({farRowFarView:N0} B viewing 2999-12)");
        // Distance alone: the same budget read 973 years away, and the same row nine months or 180 years ahead, cost the same but
        // for a few kilobytes (a month worked out costs about a hundred bytes per category, so a walk over 11,676 months would show).
        void Same(string what, long bytes, long than) =>
            Assert.True(bytes <= than + than / 20, $"{what} allocated {bytes:N0} bytes against {than:N0}.");
        Same("Viewing 2999-12", farView, near);
        Same("A row in 2206", farRow, nearRow);
        Same("A row in 2206 viewing 2999-12", farRowFarView, nearRowFarView);
        foreach (var (what, bytes) in new[] { ("viewing 2999-12", farView), ("a row in 2206", farRow), ("both", farRowFarView) })
            Assert.True(bytes < near * 3 / 2, $"A read with {what} allocated {bytes:N0} bytes; a near month's read allocated {near:N0}.");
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
