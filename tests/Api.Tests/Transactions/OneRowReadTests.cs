using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Budgeting.Api.Accounts;
using Budgeting.Api.BankFeed;
using Budgeting.Api.Payees;
using Budgeting.Api.Tests.Budget;
using Budgeting.Api.Tests.Import;
using Budgeting.Api.Tests.Ingest;
using Budgeting.Api.Tests.Undo;
using Budgeting.Api.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace Budgeting.Api.Tests.Transactions;

/// <summary>
/// The row a write answers with (docs/SPEC.md 4.26, <see cref="TransactionQueries.GetAsync"/>) is the register's own row to the
/// field, and building it reads no more rows on a long account than on a short one. All names and figures are invented.
/// </summary>
public class OneRowReadTests
{
    private static readonly DateOnly Day = new(2026, 11, 12);
    private static readonly DateTimeOffset At = new(2026, 11, 12, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task The_row_a_write_answers_with_is_the_registers_row_for_every_shape()
    {
        using var app = new FixedDateApp("2026-12-10");
        var loanTerms = new { rateBasisPoints = 600, repaymentCents = 150000, frequency = "monthly", nextDue = "2027-01-01" };
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100_000);
        var savings = await app.Api.CreateAccount("Savings", openingCents: 0);
        var card = await app.Api.CreateAccount("Card", group: "credit", openingCents: -5_000);
        var loan = await app.Api.CreateAccount("Loan", group: "loan", openingCents: -900_000, loan: loanTerms);
        var tracking = await app.Api.CreateAccount("Shares", group: "tracking", trackingKind: "investment");
        var food = await app.Api.NewCategory("Groceries");
        var petrol = await app.Api.NewCategory("Petrol");
        Guid[] accounts = [cash, savings, card, loan, tracking];
        var rows = 0;

        await app.WithDbAsync(async db =>
        {
            var payee = new Payee { Name = "Corner Store" };
            db.Add(payee);
            Transaction Add(Guid account, long cents, Action<Transaction>? more = null)
            {
                var t = new Transaction { AccountId = account, AmountCents = cents, Date = Day, CreatedAt = At.AddMinutes(rows++) };
                more?.Invoke(t);
                db.Add(t);
                return t;
            }
            void Pair(Guid from, Guid to, long cents, Action<Transaction>? cashLeg = null)
            {
                var pair = Guid.NewGuid();
                Add(from, -cents, t => { t.TransferAccountId = to; t.TransferPairId = pair; cashLeg?.Invoke(t); });
                Add(to, cents, t => { t.TransferAccountId = from; t.TransferPairId = pair; });
            }

            // Plain rows: categorised, income, uncategorised and waiting, reconciled, another day, ties on date and time.
            Add(cash, -1_100, t => { t.CategoryId = food; t.PayeeId = payee.Id; t.Memo = "weekly shop"; t.State = TransactionState.Cleared; });
            Add(cash, 50_000, t => { t.IsIncome = true; t.State = TransactionState.Reconciled; });
            Add(cash, -700, t => t.Date = Day.AddDays(-3));
            Add(cash, -800, t => { t.Date = Day.AddDays(5); t.State = TransactionState.Cleared; t.CategoryId = petrol; });
            for (var i = 0; i < 4; i++) Add(cash, -10 - i, t => { t.CreatedAt = At.AddHours(5); t.CategoryId = food; });
            Add(cash, 123, t => { t.IsBalancing = true; t.IsIncome = true; t.State = TransactionState.Reconciled; });
            // A bank row waiting for approval, and a proposed match.
            Add(cash, -2_000, t => { t.NeedsApproval = true; t.ImportId = FeedRows.ImportIdPrefix + "x:1"; });
            var matched = Add(cash, -2_100, t => { t.NeedsApproval = true; t.ImportId = FeedRows.ImportIdPrefix + "x:2"; t.CategoryId = food; });
            // A split, with its lines.
            var split = Add(cash, -3_000, t => t.PayeeId = payee.Id);
            Add(cash, -1_000, t => { t.SplitParentId = split.Id; t.CategoryId = food; t.Memo = "bread"; t.PayeeId = payee.Id; });
            Add(cash, -2_000, t => { t.SplitParentId = split.Id; t.CategoryId = petrol; t.PayeeId = payee.Id; });
            // Every kind of transfer.
            Pair(cash, savings, 400);
            Pair(cash, card, 500, t => t.State = TransactionState.Reconciled);
            Pair(cash, loan, 600);
            Pair(cash, loan, 610, t => t.CategoryId = food);
            Pair(cash, tracking, 700, t => t.CategoryId = petrol);
            // Lone legs: no pair id, a pair id no row mirrors, and three rows sharing one.
            Add(cash, -810, t => t.TransferAccountId = savings);
            Add(cash, -820, t => { t.TransferAccountId = savings; t.TransferPairId = Guid.NewGuid(); t.CategoryId = food; });
            var three = Guid.NewGuid();
            Add(cash, -830, t => { t.TransferAccountId = savings; t.TransferPairId = three; });
            Add(savings, 830, t => { t.TransferAccountId = cash; t.TransferPairId = three; });
            Add(savings, 830, t => { t.TransferAccountId = cash; t.TransferPairId = three; });
            await db.SaveChangesAsync();
            db.Add(new BankMatch { TransactionId = matched.Id, TypedDate = Day, BankDate = Day, BankAmountCents = -2_100 });
            await db.SaveChangesAsync();
        });

        var compared = 0;
        await ImportKit.InScopeAsync(app.Services, async (sp, _) =>
        {
            var queries = sp.GetRequiredService<TransactionQueries>();
            foreach (var account in accounts)
                foreach (var row in (await queries.ListAsync(account, null, null, null)).Transactions)
                {
                    Assert.Equal(JsonSerializer.Serialize(row), JsonSerializer.Serialize(await queries.GetAsync(row.Id)));
                    compared++;
                }
        });
        Assert.True(compared > 25, $"Only {compared} rows compared.");
    }

    [Theory]
    [InlineData("tick")]
    [InlineData("memo")]
    public async Task A_write_to_one_row_reads_as_many_rows_on_a_long_account_as_on_a_short_one(string kind)
    {
        async Task<int> ReadsAsync(int length)
        {
            var read = new RowsRead();
            using var app = new FixedDateApp("2026-12-10", read);
            var cash = await app.Api.CreateAccount("Everyday", openingCents: 100_000);
            var food = await app.Api.NewCategory("Groceries");
            var row = (await app.Api.CreateTransaction(new { accountId = cash, date = "2026-12-05", amountCents = -100, categoryId = food, payeeName = "Corner Store" })).Id();
            await RegisterScale.AddAsync(app, cash, food, length);
            read.Start();
            await app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", kind == "tick" ? new { state = "cleared" } : new { memo = "changed" }));
            return read.Rows;
        }

        var few = await ReadsAsync(20);
        Assert.Equal(few, await ReadsAsync(600));
    }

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
}

/// <summary>An invented account of many rows over several years.</summary>
internal static class RegisterScale
{
    public static Task AddAsync(FixedDateApp app, Guid account, Guid category, int rows) => app.WithDbAsync(async db =>
    {
        var payees = Enumerable.Range(0, Math.Min(rows, 300)).Select(i => new Payee { Name = $"Payee {i}" }).ToList();
        db.AddRange(payees);
        await db.SaveChangesAsync();
        await AddRowsAsync(db, account, category, payees, rows);
    });

    public static async Task AddRowsAsync(Budgeting.Api.Data.AppDbContext db, Guid account, Guid category, IReadOnlyList<Payee> payees, int rows)
    {
        db.ChangeTracker.Clear();
        var newest = new DateOnly(2026, 12, 4);
        for (var i = 0; i < rows; i++)
            db.Add(new Transaction
            {
                AccountId = account, AmountCents = -100 - i % 900, Date = newest.AddDays(-i / 3), CategoryId = category, PayeeId = payees[i % payees.Count].Id,
                State = i < 20 ? TransactionState.Uncleared : i < 60 ? TransactionState.Cleared : TransactionState.Reconciled,
                CreatedAt = new DateTimeOffset(2026, 12, 4, 0, 0, 0, TimeSpan.Zero).AddMinutes(-i), Memo = i % 5 == 0 ? "an invented note" : "",
            });
        await db.SaveChangesAsync();
    }
}

/// <summary>
/// What the registers cost on an account of 5,000 rows (docs/SPEC.md 4.26). Skipped unless REGISTER_MEASURE=1; asserts no timing.
/// </summary>
public sealed class RegisterMeasurement(ITestOutputHelper output)
{
    [MeasurementFact("REGISTER_MEASURE")]
    public async Task Measure_a_register_of_5000_rows()
    {
        using var app = new FixedDateApp("2026-12-10");
        var cash = await app.Api.CreateAccount("Everyday", openingCents: 100_000);
        var food = await app.Api.NewCategory("Groceries");
        var row = (await app.Api.CreateTransaction(new { accountId = cash, date = "2026-12-05", amountCents = -100, categoryId = food, payeeName = "Corner Store" })).Id();
        await RegisterScale.AddAsync(app, cash, food, 5000);

        async Task Time(string what, Func<int, Task> act)
        {
            var times = new List<double>();
            for (var i = 0; i < 12; i++)
            {
                var clock = Stopwatch.StartNew();
                await act(i);
                // The first two warm it up.
                if (i >= 2) times.Add(clock.Elapsed.TotalMilliseconds);
            }
            times.Sort();
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{what}: median {times[times.Count / 2]:F0} ms, least {times[0]:F0} ms"));
        }

        var bytes = 0;
        await Time("GET register", async _ => bytes = (await (await app.Api.GetResponse($"/api/accounts/{cash}/transactions")).Content.ReadAsByteArrayAsync()).Length);
        output.WriteLine($"register answer {bytes:N0} bytes");
        await Time("PATCH tick", i => app.Api.Ok(app.Api.Patch($"/api/transactions/{row}", new { state = i % 2 == 0 ? "cleared" : "uncleared" })));
        await Time("bulk clear of one", i => app.Api.Ok(app.Api.Post("/api/transactions/bulk", new { ids = new[] { row }, action = i % 2 == 0 ? "clear" : "unclear" })));
        await Time("GET accounts", _ => app.Api.Get("/api/accounts"));
        await Time("GET budget month", _ => app.Api.Get("/api/budget/2026-12"));
    }
}
