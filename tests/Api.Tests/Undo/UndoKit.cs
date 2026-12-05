using System.Net;
using System.Text;
using System.Text.Json;
using Budgeting.Api.Accounts;
using Budgeting.Api.Categories;
using Budgeting.Api.Data;
using Budgeting.Api.Tests.Ingest;
using Budgeting.Api.Transactions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using System.Data.Common;

namespace Budgeting.Api.Tests.Undo;

/// <summary>
/// A clock that moves on a little (a millisecond and a few ticks, so sub-microsecond parts appear) every time it is read,
/// so steps made one after another are ordered by time. "Today" stays on one date unless <see cref="Advance"/> moves it.
/// </summary>
public sealed class SteppingClock(DateTimeOffset start) : TimeProvider
{
    private long _ticks = start.UtcTicks;

    public override DateTimeOffset GetUtcNow() => new(Interlocked.Add(ref _ticks, TimeSpan.TicksPerMillisecond + 3), TimeSpan.Zero);

    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

    public void Advance(TimeSpan by) => Interlocked.Add(ref _ticks, by.Ticks);
}

/// <summary>Records the isolation level of every database transaction the app begins.</summary>
public sealed class TransactionLevels : DbTransactionInterceptor
{
    private readonly List<System.Data.IsolationLevel> _seen = [];

    public IReadOnlyList<System.Data.IsolationLevel> Seen
    {
        get
        {
            lock (_seen) return _seen.ToList();
        }
    }

    public void Clear()
    {
        lock (_seen) _seen.Clear();
    }

    public override ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(DbConnection connection, TransactionStartingEventData eventData,
        InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
    {
        lock (_seen) _seen.Add(eventData.IsolationLevel);
        return ValueTask.FromResult(result);
    }
}

/// <summary>Makes every statement that deletes undo steps fail, as a database fault during pruning would.</summary>
public sealed class FailingPrune : DbCommandInterceptor
{
    public bool On { get; set; }

    public int Refused { get; private set; }

    private void Check(DbCommand command)
    {
        if (On && command.CommandText.Contains("DELETE", StringComparison.OrdinalIgnoreCase) && command.CommandText.Contains("UndoSteps", StringComparison.Ordinal))
        {
            Refused++;
            throw new InvalidOperationException("Pruning refused by the test.");
        }
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        Check(command);
        return ValueTask.FromResult(result);
    }

    public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
    {
        Check(command);
        return result;
    }
}

/// <summary>
/// A fresh API with its own database and a <see cref="SteppingClock"/> whose today is 20 November 2026. Every request is
/// the fixed test admin, whose user id is <see cref="TestHost.TestUserId"/>. All names and figures are invented.
/// </summary>
public sealed class UndoApp : IDisposable
{
    public const string Today = "2026-11-20";

    private readonly TestHost _host = new();
    private readonly WebApplicationFactory<Program> _factory;

    /// <param name="extra">More interceptors, for a test that counts what the app asks the database.</param>
    public UndoApp(params IInterceptor[] extra)
    {
        _host.Interceptors.Add(Race);
        _host.Interceptors.Add(Prune);
        _host.Interceptors.Add(BeforeTransaction);
        _host.Interceptors.Add(Levels);
        _host.Interceptors.AddRange(extra);
        _factory = _host.WithWebHostBuilder(b => b.ConfigureServices(s => s.AddSingleton<TimeProvider>(Clock)));
        Api = new TestApi(_factory.CreateClient());
    }

    public SteppingClock Clock { get; } = new(new DateTimeOffset(2026, 11, 20, 9, 0, 0, TimeSpan.Zero).AddTicks(1234567));
    public RaceBeforeSave Race { get; } = new();
    public FailingPrune Prune { get; } = new();

    /// <summary>Runs another request once, when the next database transaction starts (an allocation write's or an allocation undo's serialisable one).</summary>
    internal Import.RaceBeforeTransaction BeforeTransaction { get; } = new();

    /// <summary>The isolation level of every database transaction the app began, for tests whose race rests on one.</summary>
    public TransactionLevels Levels { get; } = new();
    public TestApi Api { get; }
    public IServiceProvider Services => _factory.Services;

    public HttpClient ClientAs(Guid userId) => TestHost.As(_factory.CreateClient(), userId);

    public Task WithDbAsync(Func<AppDbContext, Task> action, Guid? budgetId = null) => TestHost.InBudgetAsync(_factory.Services, action, budgetId);

    public Task<HttpResponseMessage> UndoResponse(Guid id, TestApi? api = null) => (api ?? Api).Post($"/api/undo-steps/{id}/undo", null);

    public Task<HttpResponseMessage> RedoResponse(Guid id, TestApi? api = null) => (api ?? Api).Post($"/api/undo-steps/{id}/redo", null);

    public async Task<JsonElement> Undo(Guid id)
    {
        var body = await Api.Ok(UndoResponse(id));
        Assert.True(body.GetProperty("isUndone").GetBoolean());
        return body;
    }

    public async Task<JsonElement> Redo(Guid id)
    {
        var body = await Api.Ok(RedoResponse(id));
        Assert.False(body.GetProperty("isUndone").GetBoolean());
        return body;
    }

    /// <summary>The step id a write's answer names; fails if it names none.</summary>
    public static Guid StepOf(JsonElement answer)
    {
        var step = answer.GetProperty("undoStepId");
        Assert.True(step.ValueKind == JsonValueKind.String, "The write recorded no undo step: " + answer.GetRawText());
        return step.GetGuid();
    }

    /// <summary>Asserts a refusal's status, code and detail; returns the detail.</summary>
    public static async Task<string> Refused(HttpResponseMessage response, HttpStatusCode status, string? code)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == status, $"Expected {(int)status}, got {(int)response.StatusCode}: {text}");
        var body = JsonDocument.Parse(text).RootElement;
        Assert.Equal(code, body.TryGetProperty("code", out var c) ? c.GetString() : null);
        return body.GetProperty("detail").GetString()!;
    }

    /// <summary>
    /// Everything a person can see, and every stored field of every row an undo may touch (revisions aside, which only
    /// rise): accounts, each register, three budget months, transactions, tombstones, reconciliations and allocations.
    /// </summary>
    public async Task<string> StateAsync()
    {
        var text = new StringBuilder();
        var accounts = await Api.Get("/api/accounts");
        text.AppendLine(accounts.GetRawText());
        foreach (var account in accounts.EnumerateArray())
            text.AppendLine((await Api.Get($"/api/accounts/{account.Id()}/transactions")).GetRawText());
        foreach (var month in new[] { "2026-10", "2026-11", "2026-12" })
            text.AppendLine((await Api.Get($"/api/budget/{month}")).GetRawText());
        await WithDbAsync(async db =>
        {
            foreach (var t in (await db.Set<Transaction>().AsNoTracking().ToListAsync()).OrderBy(t => t.Id))
                text.AppendLine(string.Join("|", t.Id, t.AccountId, t.Date, t.AmountCents, t.PayeeId, t.CategoryId, t.Memo, t.State, t.NeedsApproval,
                    t.IsIncome, t.IsStartingBalance, t.IsBalancing, t.ImportId, t.TransferAccountId, t.TransferPairId, t.SplitParentId,
                    t.CreatedAt.UtcTicks, t.ImportHash));
            foreach (var t in (await db.Set<ImportTombstone>().AsNoTracking().ToListAsync()).OrderBy(t => t.Id))
                text.AppendLine(string.Join("|", "tombstone", t.Id, t.AccountId, t.ImportId));
            foreach (var r in (await db.Set<Reconciliation>().AsNoTracking().ToListAsync()).OrderBy(r => r.Id))
                text.AppendLine(string.Join("|", "reconciliation", r.Id, r.AccountId, r.At.UtcTicks, r.BalanceCents));
            foreach (var a in (await db.Set<Allocation>().AsNoTracking().ToListAsync()).OrderBy(a => a.Month).ThenBy(a => a.CategoryId))
                text.AppendLine(string.Join("|", "allocation", a.Month, a.CategoryId, a.AmountCents));
        });
        return text.ToString();
    }

    /// <summary>
    /// The change, then undo (all as before), undo again (200, nothing changes), redo (all as after), redo again, and
    /// undo once more. Returns the step id.
    /// </summary>
    public async Task<Guid> RoundTripAsync(Func<Task<JsonElement>> change)
    {
        var before = await StateAsync();
        var step = StepOf(await change());
        var after = await StateAsync();
        Assert.NotEqual(before, after);

        await Undo(step);
        Assert.Equal(before, await StateAsync());
        await Undo(step);
        Assert.Equal(before, await StateAsync());
        await Redo(step);
        Assert.Equal(after, await StateAsync());
        await Redo(step);
        Assert.Equal(after, await StateAsync());
        await Undo(step);
        Assert.Equal(before, await StateAsync());
        return step;
    }

    public async Task<int> StepCountAsync()
    {
        var n = 0;
        await WithDbAsync(async db => n = await db.Set<Budgeting.Api.Undo.UndoStep>().CountAsync());
        return n;
    }

    public async Task<Transaction?> RowAsync(Guid id)
    {
        Transaction? row = null;
        await WithDbAsync(async db => row = await db.Set<Transaction>().AsNoTracking().SingleOrDefaultAsync(t => t.Id == id));
        return row;
    }

    /// <summary>A cash account with opening money, income in November and one spending category.</summary>
    public async Task<(Guid Cash, Guid Food)> HouseholdAsync(long openingCents = 500_000)
    {
        var cash = await Api.CreateAccount("Everyday", openingCents: openingCents, asAt: "2026-11-01");
        var food = await Api.NewCategory("Groceries");
        return (cash, food);
    }

    public void Dispose()
    {
        _factory.Dispose();
        _host.Dispose();
    }
}
