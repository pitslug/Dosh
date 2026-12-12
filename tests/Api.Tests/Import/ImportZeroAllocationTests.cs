using Budgeting.Api.Accounts;
using Budgeting.Api.Categories;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Tests.Import;

/// <summary>
/// A stored allocation is never zero (every writer removes a zero row), and the importer keeps to that: source allocations that
/// add up to zero in a month (two source categories that are one category here) write no allocation, and on a run that replaces
/// allocations they remove the one stored here. A stored zero row would count as a data month in the budget calculation and move
/// its first or last month. Every name and figure is invented.
/// </summary>
public class ImportZeroAllocationTests
{
    private static async Task<Dictionary<int, long>> PaymentAllocationsAsync(ImportApp app)
    {
        var found = new Dictionary<int, long>();
        await app.WithDbAsync(async db =>
        {
            var payment = (await db.Set<Account>().SingleAsync(a => a.ExternalId == "acct-visa")).PaymentCategoryId!.Value;
            foreach (var a in await db.Set<Allocation>().Where(a => a.CategoryId == payment).ToListAsync()) found[a.Month] = a.AmountCents;
        });
        return found;
    }

    [Fact]
    public async Task Allocations_that_add_up_to_zero_on_a_first_import_write_no_allocation()
    {
        using var app = new ImportApp { X = ImportInternalCategoryTests.TwoPaymentCategories(first: 1_000, second: -1_000) };

        var applied = await app.ImportOk();

        Assert.Equal(new Dictionary<int, long> { [202611] = 500 }, await PaymentAllocationsAsync(app));
        // The run that would have written the combined allocation writes none, so it lists no combining for that month alone;
        // November's combining is still listed.
        Assert.Single(applied.Items("allocation-categories-combined"));
    }

    [Fact]
    public async Task Allocations_that_now_add_up_to_zero_remove_the_one_stored_when_allocations_are_replaced()
    {
        using var app = new ImportApp { X = ImportInternalCategoryTests.TwoPaymentCategories() };
        await app.ImportOk();
        Assert.Equal(new Dictionary<int, long> { [202610] = 1_500, [202611] = 500 }, await PaymentAllocationsAsync(app));
        app.X.Months.RemoveAll(m => m.Month == "2026-10-01");
        app.X.Month("2026-10-01", ("cat-visa-a", 1_000), ("cat-visa-b", -1_000));

        var rerun = await app.ImportOk(replaceAllocations: true);

        Assert.Equal(new Dictionary<int, long> { [202611] = 500 }, await PaymentAllocationsAsync(app));
        Assert.Equal(1, rerun.Count("allocations", "deleted"));
        // Nothing is left to do: no zero row is written, and none waits to be removed.
        var again = await app.PreviewOk(replaceAllocations: true);
        Assert.Equal((0, 0, 0), (Count(again, "created"), Count(again, "updated"), Count(again, "deleted")));
    }

    private static int Count(System.Text.Json.JsonElement report, string what) => report.Count("allocations", what);
}
