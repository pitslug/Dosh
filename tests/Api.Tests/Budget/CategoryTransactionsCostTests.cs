using System.Data.Common;
using Budgeting.Api.Tests.Transactions;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Budgeting.Api.Tests.Budget;

/// <summary>
/// The category panel's latest transactions (<c>GET /categories/{id}/transactions</c>, 5 to 50 of them) read no more rows for a
/// category with a long history than for one with a short one (security review of 21 December 2026): the newest are found in
/// SQL, never by loading every row of the category. The two sizes differ in rows, payees and days. Invented figures.
/// </summary>
public class CategoryTransactionsCostTests
{
    /// <summary>The rows every database read gave back since <see cref="Start"/>.</summary>
    private sealed class RowsRead : DbCommandInterceptor
    {
        private int _rows;
        private bool _on;

        public int Rows => _rows;

        public void Start() => (_rows, _on) = (0, true);

        public override InterceptionResult DataReaderDisposing(DbCommand command, DataReaderDisposingEventData eventData, InterceptionResult result)
        {
            if (_on) Interlocked.Add(ref _rows, eventData.ReadCount);
            return result;
        }
    }

    private static async Task<(int Rows, string Answer)> ReadAsync(int history, int limit)
    {
        var read = new RowsRead();
        using var app = new FixedDateApp("2026-12-10", read);
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100_000);
        var food = await app.Api.NewCategory("Groceries");
        await RegisterScale.AddAsync(app, cash, food, history);
        read.Start();
        var answer = await app.Api.Get($"/api/categories/{food}/transactions?limit={limit}");
        var rows = read.Rows;
        // The answer as the panel shows it, without ids (new on every run): date, payee and amount, newest first.
        return (rows, string.Join("|", answer.EnumerateArray().Select(t => $"{t.Str("date")} {t.Str("payeeName")} {t.Cents("amountCents")}")));
    }

    [Theory]
    [InlineData(5)]
    [InlineData(50)]
    public async Task The_latest_transactions_of_a_category_read_as_many_rows_for_a_long_history_as_for_a_short_one(int limit)
    {
        var (few, shortAnswer) = await ReadAsync(60, limit);
        var (many, longAnswer) = await ReadAsync(900, limit);

        Assert.Equal(few, many);
        // The newest rows are the same in both (RegisterScale adds older rows only), so the answers are the same.
        Assert.Equal(shortAnswer, longAnswer);
        Assert.Equal(limit, shortAnswer.Split('|').Length);
    }
}
