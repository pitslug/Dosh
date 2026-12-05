using System.Collections.Concurrent;
using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Budgeting.Api.Data;
using Budgeting.Api.Import;
using Budgeting.Api.Import.Ynab;
using Budgeting.Api.Tests.Auth;
using Budgeting.Api.Tests.Budget;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Budgeting.Api.Tests.Import;

/// <summary>
/// Stands in for the source's API. Every request the importer makes lands here, so no test ever reaches the network.
/// Serves <c>/v1/plans</c> and <c>/v1/plans/{id}</c> from an invented export, and can answer with a status, a broken or
/// oversized body, a redirect or a throw, or hold one request until the test releases it.
/// </summary>
public sealed class StubYnab : HttpMessageHandler
{
    public const string Token = "invented-test-token_0000";

    public sealed record Seen(HttpMethod Method, Uri Uri, string? Authorization);

    public ConcurrentQueue<Seen> Requests { get; } = new();

    /// <summary>The export served; read on every request, so a test can change it between preview and apply.</summary>
    public Func<YnabPlan> Export { get; set; } = () => new ExportBuilder().Build();

    /// <summary>Extra plans listed beside the export's own.</summary>
    public List<YnabPlanSummary> ExtraPlans { get; } = [];

    /// <summary>When set, the plan list leaves out the export's own plan.</summary>
    public bool HideOwnPlan { get; set; }

    /// <summary>When set, the plan served carries this id instead of its own.</summary>
    public string? ServedPlanId { get; set; }

    public HttpStatusCode? Status { get; set; }
    public string? RawBody { get; set; }
    public long? ClaimedLength { get; set; }
    public string? RedirectTo { get; set; }
    public Exception? Throw { get; set; }

    /// <summary>
    /// Holds the next request inside the source fetch until <see cref="FetchHold.Release"/> completes. Release it in a
    /// <c>finally</c>: the importer's own client timeout is the only other thing that ends the wait.
    /// </summary>
    public FetchHold HoldNextRequest() => _hold = new FetchHold();

    private FetchHold? _hold;

    public sealed class FetchHold
    {
        public TaskCompletionSource Held { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Enqueue(new Seen(request.Method, request.RequestUri!, request.Headers.Authorization?.ToString()));
        if (Interlocked.Exchange(ref _hold, null) is { } hold)
        {
            hold.Held.TrySetResult();
            await hold.Release.Task.WaitAsync(cancellationToken);
        }
        if (Throw is { } ex) throw ex;
        if (RedirectTo is { } location)
            return new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new Uri(location) } };
        if (Status is { } status) return new HttpResponseMessage(status) { Content = new StringContent("{\"error\":\"invented provider text\"}") };
        if (RawBody is { } raw)
        {
            var content = new StringContent(raw, Encoding.UTF8, "application/json");
            if (ClaimedLength is long length) content.Headers.ContentLength = length;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        }

        var export = Export();
        var path = request.RequestUri!.AbsolutePath;
        if (path == "/v1/plans")
        {
            var plans = (HideOwnPlan ? [] : new List<YnabPlanSummary> { new() { Id = export.Id, Name = export.Name, FirstMonth = "2026-01-01", LastMonth = "2026-11-01" } })
                .Concat(ExtraPlans).ToList();
            return Json(new { data = new { plans, default_plan = (object?)null } });
        }
        if (path.StartsWith("/v1/plans/", StringComparison.Ordinal))
        {
            if (ServedPlanId is { } served)
                export = JsonSerializer.Deserialize<YnabPlan>(JsonSerializer.Serialize(export, YnabJson.Options), YnabJson.Options)!.With(served);
            return Json(new { data = new { plan = export, server_knowledge = 1 } });
        }
        return new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    private static HttpResponseMessage Json(object body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(body, YnabJson.Options), Encoding.UTF8, "application/json") };

    // The same instance is handed to every HttpClient the importer makes; none of them may dispose it.
    protected override void Dispose(bool disposing) { }
}

internal static class YnabPlanCopy
{
    public static YnabPlan With(this YnabPlan plan, string id)
    {
        typeof(YnabPlan).GetProperty(nameof(YnabPlan.Id))!.SetValue(plan, id);
        return plan;
    }
}

internal sealed class StubYnabFactory(StubYnab stub) : YnabHttpHandlerFactory
{
    public override HttpMessageHandler Create() => stub;
}

/// <summary>
/// Once armed with <see cref="ArmAfterFetch"/>, holds the first query after the source's plan was fetched (the start of
/// the snapshot read, inside the import lock) until <see cref="Release"/> completes or the request is aborted. Unlike a
/// gate on the stub, nothing times this wait out, so a test that is slow to send its next request still finds the
/// import running.
/// </summary>
internal sealed class HoldAfterFetch : DbCommandInterceptor
{
    private Func<bool>? _armed;
    private int _taken;

    public TaskCompletionSource Held { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void ArmAfterFetch(StubYnab stub) =>
        _armed = () => stub.Requests.Any(r => r.Uri.AbsolutePath.StartsWith("/v1/plans/", StringComparison.Ordinal));

    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
        InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        if (_armed is { } armed && armed() && Interlocked.Exchange(ref _taken, 1) == 0)
        {
            Held.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
        }
        return result;
    }
}

/// <summary>Runs <see cref="Race"/> once, just before the query tagged <see cref="ImportWriter.LoadTag"/>: after the snapshot, before the writer loads its rows.</summary>
internal sealed class RaceBeforeLoad : DbCommandInterceptor
{
    public Func<Task>? Race { get; set; }
    public bool Ran { get; private set; }

    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
        InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        if (!Ran && Race is not null && command.CommandText.Contains(ImportWriter.LoadTag, StringComparison.Ordinal))
        {
            Ran = true;
            await Race();
        }
        return result;
    }
}

/// <summary>Runs <see cref="Race"/> once, when the next database transaction starts: the writer's, after it loaded and held its rows.</summary>
internal sealed class RaceBeforeTransaction : DbTransactionInterceptor
{
    public Func<Task>? Race { get; set; }
    public bool Ran { get; private set; }

    public override async ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(DbConnection connection, TransactionStartingEventData eventData,
        InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
    {
        if (!Ran && Race is not null)
        {
            Ran = true;
            await Race();
        }
        return result;
    }
}

/// <summary>Throws once, at the next save that writes transactions: an exception inside the importer.</summary>
internal sealed class ThrowAtSave : SaveChangesInterceptor
{
    public bool Armed { get; set; }

    /// <summary>What to throw; an invented failure when null.</summary>
    public Exception? Exception { get; set; }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        if (Armed && eventData.Context!.ChangeTracker.Entries<Budgeting.Api.Transactions.Transaction>().Any())
        {
            Armed = false;
            throw Exception ?? new InvalidOperationException("invented failure inside the importer");
        }
        return ValueTask.FromResult(result);
    }
}

/// <summary>
/// A fresh API with its own database, a fixed today, the stub source wired in through <see cref="YnabHttpHandlerFactory"/>,
/// every log line captured at Trace, and hooks for interleaving another writer by hand.
/// </summary>
public sealed class ImportApp : IDisposable
{
    private readonly TestHost _host = new();
    private readonly WebApplicationFactory<Program> _factory;

    /// <param name="clock">Another clock than a fixed midday on <paramref name="today"/>, for tests of stored timestamps.</param>
    /// <param name="extra">More interceptors on every context the app makes (a command or change-detection counter).</param>
    /// <param name="quietLogs">Log at Warning and capture nothing, for measurements where capturing every line at Trace would dominate.</param>
    public ImportApp(string today = "2026-11-20", TimeProvider? clock = null, IEnumerable<IInterceptor>? extra = null, bool quietLogs = false)
    {
        foreach (var e in extra ?? []) _host.Interceptors.Add(e);
#pragma warning disable EF1001 // Counting walks over the tracked entities needs EF Core's state manager replaced.
        if (_host.Interceptors.OfType<ApplyCostCounter>().Any())
            _host.ContextOptions.Add(o => o.ReplaceService<Microsoft.EntityFrameworkCore.ChangeTracking.Internal.IStateManager, CountingStateManager>());
#pragma warning restore EF1001
        _host.Interceptors.Add(BeforeLoad);
        _host.Interceptors.Add(BeforeTransaction);
        _host.Interceptors.Add(Thrower);
        _host.Interceptors.Add(Hold);
        clock ??= new FixedClock(DateOnly.Parse(today, System.Globalization.CultureInfo.InvariantCulture));
        _factory = _host.WithWebHostBuilder(b =>
        {
            b.ConfigureLogging(l =>
            {
                if (quietLogs)
                {
                    l.ClearProviders();
                    l.SetMinimumLevel(LogLevel.Warning);
                    return;
                }
                l.SetMinimumLevel(LogLevel.Trace);
                l.AddProvider(Logs);
                l.AddFilter<LogCapture>(null, LogLevel.Trace);
                l.AddProvider(Records);
            });
            b.ConfigureServices(s =>
            {
                s.AddSingleton<TimeProvider>(clock);
                s.AddSingleton<YnabHttpHandlerFactory>(new StubYnabFactory(Stub));
            });
        });
        Api = new TestApi(_factory.CreateClient());
        Stub.Export = () => X.Build();
    }

    public StubYnab Stub { get; } = new();
    internal LogCapture Logs { get; } = new();

    /// <summary>The same log calls under the app's own level rules, with their structured values.</summary>
    internal Logging.RecordingLogs Records { get; } = new();
    internal RaceBeforeLoad BeforeLoad { get; } = new();
    internal RaceBeforeTransaction BeforeTransaction { get; } = new();
    internal ThrowAtSave Thrower { get; } = new();
    internal HoldAfterFetch Hold { get; } = new();
    public ExportBuilder X { get; set; } = new();
    public TestApi Api { get; }
    public IServiceProvider Services => _factory.Services;
    public Guid Budget => TestHost.DefaultBudgetId;

    public HttpClient ClientAs(Guid userId) => TestHost.As(_factory.CreateClient(), userId);

    public string Path(string action, Guid? budget = null) => $"/api/budgets/{budget ?? Budget}/import/ynab/{action}";

    public Task<HttpResponseMessage> Post(string action, object body, Guid? budget = null, CancellationToken ct = default) =>
        Api.Client.PostAsJsonAsync(Path(action, budget), body, ct);

    public Task<HttpResponseMessage> Preview(bool replaceAllocations = false, string? token = StubYnab.Token, string? planId = null, Guid? budget = null) =>
        Post("preview", new { token, planId = planId ?? X.PlanId, replaceAllocations }, budget);

    public Task<HttpResponseMessage> Apply(string planHash, bool replaceAllocations = false, string? token = StubYnab.Token, Guid? budget = null) =>
        Post("apply", new { token, planId = X.PlanId, planHash, replaceAllocations }, budget);

    public async Task<JsonElement> PreviewOk(bool replaceAllocations = false, Guid? budget = null) =>
        await Api.Ok(Preview(replaceAllocations, budget: budget));

    /// <summary>Previews, then applies with the preview's hash; returns the applied report.</summary>
    public async Task<JsonElement> ImportOk(bool replaceAllocations = false, Guid? budget = null)
    {
        var preview = await PreviewOk(replaceAllocations, budget);
        return await Api.Ok(Apply(preview.Str("planHash")!, replaceAllocations, budget: budget));
    }

    public Task WithDbAsync(Func<AppDbContext, Task> action, Guid? budgetId = null) => TestHost.InBudgetAsync(_factory.Services, action, budgetId);

    /// <summary>Every row of every table, as text, for "nothing changed" checks.</summary>
    public async Task<string> DumpAsync()
    {
        var text = new StringBuilder();
        await WithDbAsync(async db =>
        {
            var connection = db.Database.GetDbConnection();
            if (connection.State != System.Data.ConnectionState.Open) await connection.OpenAsync();
            foreach (var table in db.Model.GetEntityTypes().Select(e => e.GetTableName()).OfType<string>().Distinct().Order(StringComparer.Ordinal))
            {
                await using var command = connection.CreateCommand();
                command.CommandText = $"SELECT * FROM \"{table}\"";
                await using var reader = await command.ExecuteReaderAsync();
                var rows = new List<string>();
                while (await reader.ReadAsync())
                    rows.Add(string.Join("|", Enumerable.Range(0, reader.FieldCount).Select(i => reader.GetName(i) + "=" + reader.GetValue(i))));
                rows.Sort(StringComparer.Ordinal);
                text.Append(table).Append('\n');
                foreach (var row in rows) text.Append("  ").Append(row).Append('\n');
            }
        });
        return text.ToString();
    }

    public void Dispose()
    {
        _factory.Dispose();
        _host.Dispose();
    }
}

public static class ReportJson
{
    public static int Count(this JsonElement report, string kind, string what) =>
        report.GetProperty("counts").GetProperty(kind).GetProperty(what).GetInt32();

    public static IEnumerable<JsonElement> Items(this JsonElement report, string? code = null) =>
        report.GetProperty("items").EnumerateArray().Where(i => code is null || i.Str("code") == code);

    public static JsonElement Balance(this JsonElement report, string account) =>
        report.GetProperty("balances").EnumerateArray().Single(b => b.Str("account") == account);
}
