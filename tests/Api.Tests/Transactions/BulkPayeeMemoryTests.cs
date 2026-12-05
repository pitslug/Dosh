using System.Data.Common;
using System.Text.Json;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Budgeting.Api.Tests.Transactions;

/// <summary>
/// Bulk setCategory remembers the category on the payee of every row it changes (docs/SPEC.md 4.4 and 4.12), read and
/// written once per request rather than once per row: a payee memory test against single-row requests, and a counted test.
/// All names and figures are invented.
/// </summary>
public class BulkPayeeMemoryTests(TestHost host) : IClassFixture<TestHost>
{
    private readonly TestApi _api = new(host.CreateClient());

    private sealed record Scene(Guid Old, Guid Target, Guid Changed, Guid KeptByUnchangedRow, Guid OnlyASplit, List<Guid> Ids);

    /// <summary>
    /// One payee with two rows that change, one whose only ticked row already has the category (so nothing about it is
    /// remembered), one with only a split (skipped), and a row with no payee.
    /// </summary>
    private async Task<Scene> SceneAsync(string name)
    {
        var account = await _api.CreateAccount($"{name} Cash", openingCents: 100_000);
        var old = await _api.NewCategory($"{name} old");
        var target = await _api.NewCategory($"{name} target");
        var other = await _api.NewCategory($"{name} other");
        async Task<JsonElement> Row(string? payee, Guid? category, string date, object[]? splits = null) =>
            await _api.CreateTransaction(new { accountId = account, date, amountCents = -1_000, payeeName = payee, categoryId = category, splits });

        var changed1 = await Row($"{name} Bakery", old, "2026-11-02");
        var changed2 = await Row($"{name} Bakery", other, "2026-11-03");
        var unchanged = await Row($"{name} Florist", target, "2026-11-04");
        await Row($"{name} Florist", old, "2026-11-05");
        var split = await Row($"{name} Market", null, "2026-11-06",
            [new { categoryId = old, amountCents = -400 }, new { categoryId = other, amountCents = -600 }]);
        var bare = await Row(null, old, "2026-11-07");
        return new Scene(old, target, changed1.GetProperty("payeeId").GetGuid(), unchanged.GetProperty("payeeId").GetGuid(),
            split.GetProperty("payeeId").GetGuid(), [changed1.Id(), changed2.Id(), unchanged.Id(), split.Id(), bare.Id()]);
    }

    private async Task<string?[]> MemoryAsync(Scene s)
    {
        var all = (await _api.Get("/api/payees/all")).EnumerateArray().ToList();
        string? Label(Guid payee)
        {
            var last = all.Single(p => p.Id() == payee).GetProperty("lastCategoryId");
            if (last.ValueKind == JsonValueKind.Null) return null;
            var id = last.GetGuid();
            return id == s.Old ? "old" : id == s.Target ? "target" : "other";
        }
        return [Label(s.Changed), Label(s.KeptByUnchangedRow), Label(s.OnlyASplit)];
    }

    [Fact]
    public async Task A_bulk_change_of_category_leaves_every_payee_remembering_what_single_row_changes_would()
    {
        var bulk = await SceneAsync("Memory Bulk");
        var single = await SceneAsync("Memory Single");

        var result = await _api.Ok(_api.Post("/api/transactions/bulk", new { ids = bulk.Ids, action = "setCategory", categoryId = bulk.Target }));
        Assert.Equal((3, 1, 1), (result.GetProperty("changed").GetInt32(), result.GetProperty("unchanged").GetInt32(), result.GetProperty("skippedSplits").GetInt32()));
        foreach (var id in single.Ids)
            await _api.Ok(_api.Post("/api/transactions/bulk", new { ids = new[] { id }, action = "setCategory", categoryId = single.Target }));

        var bulkMemory = await MemoryAsync(bulk);
        Assert.Equal(new string?[] { "target", "old", null }, bulkMemory);
        Assert.Equal(await MemoryAsync(single), bulkMemory);
    }

    /// <summary>Counts the SELECTs a request issues while switched on.</summary>
    private sealed class SelectCounter : DbCommandInterceptor
    {
        public bool Counting { get; set; }
        public int Count { get; set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (Counting && command.CommandText.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase)) Count++;
            return ValueTask.FromResult(result);
        }
    }

    [Fact]
    public async Task A_bulk_change_of_category_on_rows_of_more_payees_reads_no_more_than_on_one()
    {
        var counter = new SelectCounter();
        using var fresh = new TestHost();
        fresh.Interceptors.Add(counter);
        var api = new TestApi(fresh.CreateClient());
        var account = await api.CreateAccount("Memory Count Cash", openingCents: 100_000);
        var old = await api.NewCategory("Memory Count old");
        var target = await api.NewCategory("Memory Count target");
        var made = 0;

        async Task<int> SelectsFor(int payees)
        {
            var ids = new List<Guid>();
            for (var i = 0; i < payees; i++)
                ids.Add((await api.CreateTransaction(new { accountId = account, date = "2026-11-10", amountCents = -100 - i, payeeName = $"Memory Count Payee {made++}", categoryId = old })).Id());
            counter.Count = 0;
            counter.Counting = true;
            var bulk = await api.Ok(api.Post("/api/transactions/bulk", new { ids, action = "setCategory", categoryId = target }));
            counter.Counting = false;
            Assert.Equal(payees, bulk.GetProperty("changed").GetInt32());
            return counter.Count;
        }

        var forOne = await SelectsFor(1);
        var forSix = await SelectsFor(6);

        Assert.Equal(forOne, forSix);
    }
}
