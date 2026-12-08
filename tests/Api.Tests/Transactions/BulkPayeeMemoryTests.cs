using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Budgeting.Api.Tests.Transactions;

/// <summary>
/// Bulk setCategory reads the same number of times whatever the number of payees its rows name (docs/SPEC.md 4.4): a counted
/// test. No category is stored on a payee (4.12). All names and figures are invented.
/// </summary>
public class BulkPayeeMemoryTests
{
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
