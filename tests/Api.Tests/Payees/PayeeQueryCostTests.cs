using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Budgeting.Api.Tests.Payees;

/// <summary>
/// Turning names into payees stays cheap (docs/SPEC.md 4.12): a batch of rows for one existing payee reads that payee's
/// names a bounded number of times, not once per row, both to find the payee and to match pays by name.
/// </summary>
public class PayeeQueryCostTests
{
    /// <summary>Counts the commands that read the payee names table while <see cref="Counting"/> is on.</summary>
    private sealed class NameQueryCounter : DbCommandInterceptor
    {
        public bool Counting { get; set; }
        public int Count { get; set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (Counting && command.CommandText.Contains("\"PayeeNames\"", StringComparison.Ordinal)) Count++;
            return ValueTask.FromResult(result);
        }
    }

    [Fact]
    public async Task An_ingest_batch_of_several_rows_for_one_existing_payee_reads_its_names_a_bounded_number_of_times()
    {
        var counter = new NameQueryCounter();
        using var host = new TestHost();
        host.Interceptors.Add(counter);
        var api = new TestApi(host.CreateClient());
        var cash = await api.CreateAccount("Cost Cash");
        // A pay every row fits but whose name none holds, so matching reads the payee's names for each row it tries.
        await api.Ok(api.Post("/api/scheduled-items", new
        {
            kind = "pay", name = "Wages", amountCents = 100, accountId = cash, startDate = "2026-11-01",
            schedule = new { pattern = "monthlyOnDay", dayOfMonth = 14 },
        }));
        await api.CreateTransaction(new { accountId = cash, date = "2026-11-02", amountCents = 100, payeeName = "Counted Shop", isIncome = true });
        var rows = Enumerable.Range(1, 6)
            .Select(i => (object)new { importId = $"cost:{i}", date = "2026-11-1" + i, amountCents = 100 + i, payeeName = "Counted Shop" })
            .ToArray();

        counter.Counting = true;
        var result = await api.Ingest(cash, rows);
        counter.Counting = false;

        Assert.Equal(6, result.GetProperty("created").GetInt32());
        Assert.True(counter.Count <= 2, $"The batch read payee names {counter.Count} times.");
    }
}
