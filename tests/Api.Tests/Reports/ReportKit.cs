using System.Text.Json;
using Budgeting.Api.Accounts;
using Budgeting.Api.Payees;
using Budgeting.Api.Tests.Budget;
using Budgeting.Api.Transactions;

namespace Budgeting.Api.Tests.Reports;

/// <summary>Shared helpers for the reports' API tests (docs/SPEC.md 4.28). All names and figures are invented.</summary>
internal static class ReportKit
{
    public static readonly string[] Reports = ["profit-loss", "net-worth", "spending", "balances"];

    /// <summary>Rows stored directly, for shapes only the importer or old data can make.</summary>
    public sealed class Rows(Budgeting.Api.Data.AppDbContext db)
    {
        private int _n;

        public Transaction Add(Guid account, string date, long cents, Action<Transaction>? more = null)
        {
            var t = new Transaction
            {
                AccountId = account, AmountCents = cents, Date = DateOnly.Parse(date, System.Globalization.CultureInfo.InvariantCulture),
                CreatedAt = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).AddMinutes(_n++), State = TransactionState.Cleared,
            };
            more?.Invoke(t);
            db.Add(t);
            return t;
        }

        /// <summary>A whole transfer: <paramref name="cents"/> leaves <paramref name="from"/> and reaches <paramref name="to"/>.</summary>
        public (Transaction From, Transaction To) Pair(Guid from, Guid to, string date, long cents, Action<Transaction>? fromLeg = null, Action<Transaction>? toLeg = null)
        {
            var pair = Guid.NewGuid();
            var a = Add(from, date, -cents, t => { t.TransferAccountId = to; t.TransferPairId = pair; fromLeg?.Invoke(t); });
            var b = Add(to, date, cents, t => { t.TransferAccountId = from; t.TransferPairId = pair; toLeg?.Invoke(t); });
            return (a, b);
        }

        public Payee Payee(string name)
        {
            var p = new Payee { Name = name };
            db.Add(p);
            return p;
        }

        public Valuation Valuation(Guid account, string date, long cents, Guid? id = null)
        {
            var v = new Valuation { AccountId = account, Date = DateOnly.Parse(date, System.Globalization.CultureInfo.InvariantCulture), AmountCents = cents };
            if (id is Guid given) v.Id = given;
            db.Add(v);
            return v;
        }
    }

    public static Task StoreAsync(this FixedDateApp app, Action<Rows> arrange, Guid? budgetId = null) => app.WithDbAsync(async db =>
    {
        arrange(new Rows(db));
        await db.SaveChangesAsync();
    }, budgetId);

    public static long[] CentsArray(this JsonElement e, string name) => e.GetProperty(name).EnumerateArray().Select(x => x.GetInt64()).ToArray();

    public static long? NullableCents(this JsonElement e, string name) =>
        e.GetProperty(name).ValueKind == JsonValueKind.Null ? null : e.GetProperty(name).GetInt64();

    public static string[] Strings(this JsonElement e, string name, string inner) =>
        e.GetProperty(name).EnumerateArray().Select(x => x.GetProperty(inner).GetString()!).ToArray();
}
