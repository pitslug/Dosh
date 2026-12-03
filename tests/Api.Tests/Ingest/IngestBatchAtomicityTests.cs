using System.Data.Common;
using Budgeting.Api.Payees;
using Budgeting.Api.Tests.Budgets;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Budgeting.Api.Tests.Ingest;

/// <summary>
/// An ingest batch is one database transaction: all of it lands or none of it does (docs/SPEC.md 4.5). The batch's last
/// row is corrupted on its way to the database so that the database itself refuses it (its import id is changed to the
/// first row's, which the unique index on account and import id rejects). The payees and rows the database accepted before
/// that statement must not stay. A host of its own, because the interceptor watches every command.
/// </summary>
public class IngestBatchAtomicityTests
{
    /// <summary>When <see cref="From"/> is a parameter of an insert into Transactions, it is replaced by <see cref="To"/>.</summary>
    private sealed class ImportIdCorrupter : DbCommandInterceptor
    {
        public string? From { get; set; }
        public string? To { get; set; }
        public int Corrupted { get; private set; }

        private void Corrupt(DbCommand command)
        {
            if (From is null || !command.CommandText.Contains("INSERT INTO \"Transactions\"", StringComparison.Ordinal)) return;
            foreach (DbParameter parameter in command.Parameters)
            {
                if (parameter.Value is string value && value == From)
                {
                    parameter.Value = To;
                    Corrupted++;
                }
            }
        }

        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Corrupt(command);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Corrupt(command);
            return ValueTask.FromResult(result);
        }

        public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
        {
            Corrupt(command);
            return result;
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            Corrupt(command);
            return ValueTask.FromResult(result);
        }
    }

    [Fact]
    public async Task A_batch_whose_last_row_the_database_refuses_leaves_no_row_payee_or_tombstone()
    {
        var corrupter = new ImportIdCorrupter();
        using var host = new TestHost();
        host.Interceptors.Add(corrupter);
        var api = new TestApi(host.CreateClient());
        var cash = await api.CreateAccount("Atomic Cash");
        var firstShop = BudgetKit.Name("Atomic Bakery");
        var secondShop = BudgetKit.Name("Atomic Butcher");
        corrupter.From = "atomic:3";
        corrupter.To = "atomic:1";

        var response = await api.Post($"/api/ingest/accounts/{cash}/transactions", new
        {
            source = "testbank",
            transactions = new object[]
            {
                new { importId = "atomic:1", date = "2026-11-14", amountCents = -1200, payeeName = firstShop },
                new { importId = "atomic:2", date = "2026-11-14", amountCents = -3400, payeeName = secondShop },
                new { importId = "atomic:3", date = "2026-11-15", amountCents = -5600, payeeName = firstShop },
            },
        });

        // The save reached the database and the database refused it.
        Assert.True(corrupter.Corrupted > 0, "The corrupted insert never reached the database.");
        // The database's refusal, through the clash mapping (ApiErrorFilter), not an earlier check's 400.
        Assert.Equal(System.Net.HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("clashed with another change", await response.Content.ReadAsStringAsync());

        await host.WithDbAsync(async db =>
        {
            Assert.Empty(await db.Set<Transaction>().IgnoreQueryFilters().Where(t => t.AccountId == cash).ToListAsync());
            Assert.Empty(await db.Set<ImportTombstone>().IgnoreQueryFilters().Where(t => t.AccountId == cash).ToListAsync());
            var names = new[] { firstShop, secondShop };
            Assert.Empty(await db.Set<Payee>().IgnoreQueryFilters().Where(p => names.Contains(p.Name)).ToListAsync());
            Assert.Empty(await db.Set<PayeeName>().IgnoreQueryFilters().Where(p => names.Contains(p.Name)).ToListAsync());
        });

        // Unharmed, the same batch lands whole.
        corrupter.From = null;
        var result = await api.Ingest(cash,
            new { importId = "atomic:1", date = "2026-11-14", amountCents = -1200, payeeName = firstShop },
            new { importId = "atomic:2", date = "2026-11-14", amountCents = -3400, payeeName = secondShop },
            new { importId = "atomic:3", date = "2026-11-15", amountCents = -5600, payeeName = firstShop });
        Assert.Equal(3, result.GetProperty("created").GetInt32());
    }
}
