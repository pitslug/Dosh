using System.Data.Common;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Budgeting.Api.BankFeed;
using Budgeting.Api.Data;
using Budgeting.Api.Tests.Auth;
using Budgeting.Api.Tests.Budgets;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Budgeting.Api.Tests.BankFeed;

/// <summary>
/// One app for a bank feed test (docs/SPEC.md 4.17): its own database, its own DATA_DIR (kept by
/// default, so bank feed keys can be made), a temporary web root holding an <c>index.html</c> (so a root route that falls
/// through to the web client would answer 200 with <see cref="WebClientMarker"/>), captured logs, and a counting
/// protector for the bank feed purpose. With <c>testAuth</c> the test sign-in is on (admin and member clients through
/// <see cref="TestHost.UserHeader"/>); without it nobody is signed in, for the anonymous routes. All values are synthetic.
/// </summary>
internal sealed class BankFeedApp : IAsyncDisposable
{
    public const string WebClientMarker = "web-client-marker-7f3c";
    public const string AdminPassword = "bank-feed-admin-likes-limes";

    private readonly string _dataDir;
    private readonly string _webRoot;
    private Guid? _adminId;

    private BankFeedApp(TestHost host, string dataDir, string webRoot, TimeProvider? clock)
    {
        Host = host;
        _dataDir = dataDir;
        _webRoot = webRoot;
        Host.Interceptors.Add(Queries);
        Host.Interceptors.Add(BeforeSave);
        Host.Interceptors.Add(Transactions);
        Factory = host.WithWebHostBuilder(b => b.ConfigureServices(s =>
        {
            s.AddSingleton<ILoggerProvider>(Logs);
            s.AddSingleton<BankFeedHttpHandlerFactory>(Handlers);
            if (clock is not null) s.AddSingleton(clock);
            s.AddSingleton<IStartupFilter>(new AbortWatch(RequestAborted));
            var original = s.Last(d => d.ServiceType == typeof(IDataProtectionProvider));
            s.Remove(original);
            s.AddSingleton<IDataProtectionProvider>(sp => new CountingProvider(Inner(original, sp), Unprotects));
        }));
    }

    public TestHost Host { get; }
    public WebApplicationFactory<Program> Factory { get; }
    public LogCapture Logs { get; } = new();

    /// <summary>The handler factory the app gets, which hands out <see cref="Openfeed"/>.</summary>
    public StubOpenfeedFactory Handlers => _handlers ??= new StubOpenfeedFactory(Openfeed);

    private StubOpenfeedFactory? _handlers;
    public UnprotectCounter Unprotects { get; } = new();
    public QueryCounter Queries { get; } = new();

    /// <summary>Runs another request once, inside the first save that matches, for races interleaved by hand.</summary>
    public OnceBeforeSave BeforeSave { get; } = new();

    /// <summary>The isolation level of every database transaction the app begins.</summary>
    public TransactionLevels Transactions { get; } = new();

    /// <summary>Completed when the server sees any request aborted (its <c>RequestAborted</c> fires): a client that cancelled reached it.</summary>
    public TaskCompletionSource RequestAborted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed class AbortWatch(TaskCompletionSource aborted) : IStartupFilter
    {
        public Action<Microsoft.AspNetCore.Builder.IApplicationBuilder> Configure(Action<Microsoft.AspNetCore.Builder.IApplicationBuilder> next) => app =>
        {
            app.Use(following => async context =>
            {
                using var _ = context.RequestAborted.Register(() => aborted.TrySetResult());
                await following(context);
            });
            next(app);
        };
    }

    /// <summary>openfeed, as the app sees it: every request to it lands here.</summary>
    public StubOpenfeed Openfeed { get; } = new();

    public static BankFeedApp Start(bool testAuth = true, bool keysKept = true, TimeProvider? clock = null, params (string Key, string Value)[] settings)
    {
        var dataDir = Path.Combine(Path.GetTempPath(), "bankfeed-data-" + Guid.NewGuid().ToString("N"));
        if (keysKept) Directory.CreateDirectory(dataDir);
        var webRoot = Path.Combine(Path.GetTempPath(), "bankfeed-web-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(webRoot);
        File.WriteAllText(Path.Combine(webRoot, "index.html"), $"<!DOCTYPE html><html><body>{WebClientMarker}</body></html>");
        var host = new TestHost { UseTestAuth = testAuth };
        host.Settings["DATA_DIR"] = dataDir;
        host.Settings[WebHostDefaults.WebRootKey] = webRoot;
        host.Settings[BankFeedOptions.IssuerKey] = StubOpenfeed.Issuer;
        host.Settings[BankFeedOptions.ApiKey] = StubOpenfeed.Api;
        host.Settings[BankFeedOptions.ConsentKey] = StubOpenfeed.Consent;
        foreach (var (key, value) in settings) host.Settings[key] = value;
        return new BankFeedApp(host, dataDir, webRoot, clock);
    }

    private static IDataProtectionProvider Inner(ServiceDescriptor d, IServiceProvider sp) =>
        (IDataProtectionProvider)(d.ImplementationInstance
            ?? d.ImplementationFactory?.Invoke(sp)
            ?? ActivatorUtilities.CreateInstance(sp, d.ImplementationType!));

    /// <summary>A client with no cookie and no test user: signed in as nobody when the test sign-in is off.</summary>
    public HttpClient Client(string baseAddress = "https://localhost") =>
        Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false, BaseAddress = new Uri(baseAddress) });

    /// <summary>A client signed in (test sign-in) as an admin with a user row and a password, for fresh sign-in.</summary>
    public async Task<HttpClient> AdminAsync()
    {
        _adminId ??= await BudgetKit.AddUserAsync(Factory.Services, "bankfeed.admin", isAdmin: true, password: AdminPassword);
        return TestHost.As(Client(), _adminId.Value);
    }

    public Guid AdminId => _adminId ?? throw new InvalidOperationException("No admin yet.");

    public async Task<HttpClient> MemberAsync() =>
        TestHost.As(Client(), await BudgetKit.AddUserAsync(Factory.Services, "bankfeed.member." + Guid.NewGuid().ToString("N")[..6]));

    public T Service<T>() where T : notnull => Factory.Services.GetRequiredService<T>();

    public async Task Db(Func<AppDbContext, Task> action)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        await action(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    public async Task<string?> RowAsync(string key)
    {
        string? value = null;
        await Db(async db => value = (await db.Set<Setting>().AsNoTracking().SingleOrDefaultAsync(s => s.Key == key))?.Value);
        return value;
    }

    /// <summary>Sets Setting rows straight into the database (null removes one), as the API cannot make every shape.</summary>
    public Task SetRowsAsync(params (string Key, string? Value)[] rows) => Db(async db =>
    {
        foreach (var (key, value) in rows)
        {
            var row = await db.Set<Setting>().SingleOrDefaultAsync(s => s.Key == key);
            if (row is not null) db.Remove(row);
            if (value is not null) db.Add(new Setting { Key = key, Value = value });
        }
        await db.SaveChangesAsync();
    });

    /// <summary>A protected value for the bank feed purpose, stored as the feature stores one: base64url of the protected bytes.</summary>
    public string Protect(byte[] plain) => WebEncoders.Base64UrlEncode(Service<IDataProtectionProvider>().CreateProtector(BankFeedKeys.Purpose).Protect(plain));

    public byte[] Unprotect(string stored) => Service<IDataProtectionProvider>().CreateProtector(BankFeedKeys.Purpose).Unprotect(WebEncoders.Base64UrlDecode(stored));

    /// <summary>A pair of protected 2048-bit keys, as set-up stores them.</summary>
    public async Task SeedReadyKeysAsync()
    {
        using var client = RSA.Create(2048);
        using var dpop = RSA.Create(2048);
        await SetRowsAsync((BankFeedSettingKeys.ClientKey, Protect(client.ExportPkcs8PrivateKey())), (BankFeedSettingKeys.DpopKey, Protect(dpop.ExportPkcs8PrivateKey())));
    }

    /// <summary>The stored pair loaded for signing; seeds a ready pair first when none is stored.</summary>
    public async Task<BankFeedSigning> SigningAsync()
    {
        if (await RowAsync(BankFeedSettingKeys.ClientKey) is null) await SeedReadyKeysAsync();
        var signing = Service<BankFeedKeys>().LoadSigning(await RowAsync(BankFeedSettingKeys.ClientKey), await RowAsync(BankFeedSettingKeys.DpopKey));
        Assert.NotNull(signing);
        return signing!;
    }

    /// <summary>Runs <paramref name="action"/> with an <see cref="OpenfeedClient"/> from a fresh scope, as a request would.</summary>
    public async Task<T> WithClientAsync<T>(Func<OpenfeedClient, Task<T>> action)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<OpenfeedClient>());
    }

    public Task SetAppIdsAsync(string? clientId, string? appId) =>
        SetRowsAsync((BankFeedSettingKeys.ClientId, clientId), (BankFeedSettingKeys.AppId, appId));

    /// <summary>The modulus (base64url) of the private key stored under <paramref name="key"/>.</summary>
    public async Task<string> ModulusAsync(string key)
    {
        using var rsa = RSA.Create();
        rsa.ImportPkcs8PrivateKey(Unprotect((await RowAsync(key))!), out _);
        return WebEncoders.Base64UrlEncode(rsa.ExportParameters(false).Modulus!);
    }

    public async Task<RSA> PrivateKeyAsync(string key)
    {
        var rsa = RSA.Create();
        rsa.ImportPkcs8PrivateKey(Unprotect((await RowAsync(key))!), out _);
        return rsa;
    }

    // ---------- the connect flow (docs/SPEC.md 4.18, package B) ----------

    /// <summary>The authorisation code the stub's callback carries: invented, and searched for in every answer and log line.</summary>
    public const string AuthCode = "invented-auth-code-5c7d1e";

    /// <summary>A bank feed path in a budget: <c>/api/budgets/{id}/bank-feed{rest}</c> (<c>bank-feed</c> is also an instance root, so not a <c>TestApi</c> budget root).</summary>
    public static string FeedPath(Guid budgetId, string rest) => $"/api/budgets/{budgetId}/bank-feed{rest}";

    public static string FeedPath(string rest) => FeedPath(TestHost.DefaultBudgetId, rest);

    /// <summary>Keys ready and both app IDs stored: what Connect needs.</summary>
    public async Task SetUpConnectAsync()
    {
        if (await RowAsync(BankFeedSettingKeys.ClientKey) is null) await SeedReadyKeysAsync();
        await SetAppIdsAsync(StubOpenfeed.ClientId, StubOpenfeed.AppId);
    }

    /// <summary>Every answer a test kept with <see cref="Keep"/>: status, Location and body, for the search for tokens.</summary>
    public List<string> Answers { get; } = [];

    public async Task<HttpResponseMessage> Keep(Task<HttpResponseMessage> sending)
    {
        var response = await sending;
        Answers.Add($"{(int)response.StatusCode} {response.Headers.Location} {await response.Content.ReadAsStringAsync()}");
        return response;
    }

    /// <summary>POST connect; returns the response.</summary>
    public Task<HttpResponseMessage> ConnectAsync(HttpClient client, string? returnTo, Guid? budgetId = null) =>
        Keep(client.PostAsJsonAsync(FeedPath(budgetId ?? TestHost.DefaultBudgetId, "/connect"), new { returnTo }));

    /// <summary>Connects and returns the state the PAR carried.</summary>
    public async Task<string> StartAsync(HttpClient client, string? returnTo = null, Guid? budgetId = null)
    {
        var id = budgetId ?? TestHost.DefaultBudgetId;
        var response = await ConnectAsync(client, returnTo ?? $"/b/{id}/accounts/x", id);
        await Json(response);
        return Openfeed.To(new Uri(StubOpenfeed.ParEndpoint).AbsolutePath).Last().Form["state"];
    }

    /// <summary>The callback as openfeed's redirect would make it.</summary>
    public Task<HttpResponseMessage> CallbackAsync(HttpClient client, string? state, string? iss = StubOpenfeed.Issuer, string? code = AuthCode,
        Guid? budgetId = null, string? error = null)
    {
        var query = new List<string>();
        if (code is not null) query.Add("code=" + Uri.EscapeDataString(code));
        if (state is not null) query.Add("state=" + Uri.EscapeDataString(state));
        if (iss is not null) query.Add("iss=" + Uri.EscapeDataString(iss));
        if (error is not null) query.Add("error=" + Uri.EscapeDataString(error));
        return Keep(client.GetAsync(FeedPath(budgetId ?? TestHost.DefaultBudgetId, "/callback?" + string.Join("&", query))));
    }

    /// <summary>The consent return as openfeed's redirect would make it.</summary>
    public Task<HttpResponseMessage> ConsentReturnAsync(HttpClient client, string handle, string query, Guid? budgetId = null) =>
        Keep(client.GetAsync(FeedPath(budgetId ?? TestHost.DefaultBudgetId, "/consent-return/" + handle + "?" + query)));

    /// <summary>Runs <paramref name="action"/> with a context whose current budget is set (the default budget if omitted), so budget data can be saved.</summary>
    public Task DbIn(Func<AppDbContext, Task> action, Guid? budgetId = null) => TestHost.InBudgetAsync(Factory.Services, action, budgetId);

    /// <summary>Every connection in every budget, read past the budget filter.</summary>
    /// <summary>
    /// Waits until a connection matching <paramref name="done"/> is stored: the server goes on after its client has gone, so a
    /// test of what a cancelled request still saves waits on the saved row. Fails after 15 seconds.
    /// </summary>
    public async Task<BankConnection> ConnectionSavedAsync(Func<BankConnection, bool> done)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(15);
        while (true)
        {
            if ((await AllConnectionsAsync()).FirstOrDefault(done) is { } saved) return saved;
            if (DateTimeOffset.UtcNow > deadline) throw new Xunit.Sdk.XunitException("No connection was saved.");
            await Task.Delay(20);
        }
    }

    public async Task<List<BankConnection>> AllConnectionsAsync()
    {
        List<BankConnection> rows = [];
        await Db(async db => rows = await db.Set<BankConnection>().IgnoreQueryFilters().AsNoTracking().ToListAsync());
        return rows;
    }

    public async Task<List<BankFeedStart>> AllStartsAsync()
    {
        List<BankFeedStart> rows = [];
        await Db(async db => rows = await db.Set<BankFeedStart>().IgnoreQueryFilters().AsNoTracking().ToListAsync());
        return rows;
    }

    /// <summary>The handle at the end of a consent redirect's <c>redirectUri</c>.</summary>
    public static string HandleIn(Uri consentRedirect)
    {
        var redirect = QueryHelpers.ParseQuery(consentRedirect.Query)["redirectUri"].ToString();
        return redirect[(redirect.LastIndexOf('/') + 1)..];
    }

    /// <summary>Asserts no kept answer, no address the stub was sent to and no log line holds a token or the code.</summary>
    public void AssertNoSecretsShown()
    {
        var addresses = string.Join(" ", Openfeed.Requests.Select(r => r.Uri.ToString()));
        foreach (var secret in new[] { StubOpenfeed.RefreshToken, StubOpenfeed.RotatedRefreshToken, StubOpenfeed.AccessToken, AuthCode })
        {
            foreach (var answer in Answers) Assert.DoesNotContain(secret, answer);
            Assert.DoesNotContain(secret, Logs.All);
            Assert.DoesNotContain(secret, addresses);
        }
    }

    /// <summary>The repository root, found from the test binaries.</summary>
    public static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Budgeting.sln"))) dir = dir.Parent;
        Assert.True(dir is not null, "Could not find the repository root from " + AppContext.BaseDirectory);
        return dir!.FullName;
    }

    public static async Task<HttpResponseMessage> Head(HttpClient client, string path) => await client.SendAsync(new HttpRequestMessage(HttpMethod.Head, path));

    public static async Task<JsonObject> Json(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {text}");
        return JsonNode.Parse(text)!.AsObject();
    }

    public static async Task<string?> Code(HttpResponseMessage response) =>
        (string?)JsonNode.Parse(await response.Content.ReadAsStringAsync())?["code"];

    public static async Task<string?> Detail(HttpResponseMessage response) =>
        (string?)JsonNode.Parse(await response.Content.ReadAsStringAsync())?["detail"];

    /// <summary>POST /api/bank-feed/keys with the admin's password unless told otherwise.</summary>
    public static Task<HttpResponseMessage> PostKeys(HttpClient admin, bool replace, string? password = AdminPassword) =>
        admin.PostAsJsonAsync("/api/bank-feed/keys", new { replace, currentPassword = password });

    /// <summary>RFC 7638: SHA-256 over the required members in lexical order, no whitespace, base64url.</summary>
    public static string Thumbprint(string n, string e) =>
        WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.UTF8.GetBytes($"{{\"e\":\"{e}\",\"kty\":\"RSA\",\"n\":\"{n}\"}}")));

    public async ValueTask DisposeAsync()
    {
        await Factory.DisposeAsync();
        await Host.DisposeAsync();
        foreach (var dir in new[] { _dataDir, _webRoot })
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}

/// <summary>
/// Counts unprotects of the bank feed purpose, by the value unprotected. While <see cref="Fail"/> is set every unprotect
/// throws, as a key ring that cannot read the value would.
/// </summary>
internal sealed class UnprotectCounter
{
    public volatile bool Fail;

    private readonly object _lock = new();
    private readonly List<string> _values = new();

    public void Add(byte[] value)
    {
        lock (_lock) _values.Add(Convert.ToBase64String(value));
    }

    public int Count
    {
        get { lock (_lock) return _values.Count; }
    }

    public void Reset()
    {
        lock (_lock) _values.Clear();
    }
}

internal sealed class CountingProvider(IDataProtectionProvider inner, UnprotectCounter counter) : IDataProtectionProvider
{
    public IDataProtector CreateProtector(string purpose)
    {
        var created = inner.CreateProtector(purpose);
        return purpose == BankFeedKeys.Purpose ? new CountingProtector(created, counter) : created;
    }
}

internal sealed class CountingProtector(IDataProtector inner, UnprotectCounter counter) : IDataProtector
{
    public IDataProtector CreateProtector(string purpose) => inner.CreateProtector(purpose);
    public byte[] Protect(byte[] plaintext) => inner.Protect(plaintext);

    public byte[] Unprotect(byte[] protectedData)
    {
        counter.Add(protectedData);
        if (counter.Fail) throw new CryptographicException("Synthetic key ring failure.");
        return inner.Unprotect(protectedData);
    }
}

/// <summary>
/// Once armed, runs its action inside the first save its test matches, before that save writes anything: the other request
/// of a race interleaved by hand (AGENTS: never by timing). It disarms before the action, so the other request's own saves pass.
/// </summary>
internal sealed class OnceBeforeSave : SaveChangesInterceptor
{
    private Func<DbContext, bool>? _when;
    private Func<Task>? _action;
    private int _armed;

    public bool Ran { get; private set; }

    public void Arm(Func<DbContext, bool> when, Func<Task> action)
    {
        _when = when;
        _action = action;
        Interlocked.Exchange(ref _armed, 1);
    }

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _armed) == 1 && eventData.Context is { } db && _when!(db) && Interlocked.Exchange(ref _armed, 0) == 1)
        {
            await _action!();
            Ran = true;
        }
        return result;
    }

    /// <summary>A save that deletes a connect attempt.</summary>
    public static bool DeletesAStart(DbContext db) => db.ChangeTracker.Entries<BankFeedStart>().Any(e => e.State == EntityState.Deleted);
}

/// <summary>Records the isolation level of every database transaction begun (the way to show a serialisable path on sqlite).</summary>
internal sealed class TransactionLevels : DbTransactionInterceptor
{
    private readonly List<System.Data.IsolationLevel> _seen = [];

    public List<System.Data.IsolationLevel> Seen
    {
        get { lock (_seen) return [.. _seen]; }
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

/// <summary>Counts database commands while switched on; <see cref="Reads"/> counts only those that are a SELECT (no write).</summary>
internal sealed class QueryCounter : DbCommandInterceptor
{
    private int _count;
    private int _reads;
    public volatile bool On;

    public int Count => _count;
    public int Reads => _reads;

    public void Start()
    {
        Interlocked.Exchange(ref _count, 0);
        Interlocked.Exchange(ref _reads, 0);
        _texts.Clear();
        On = true;
    }

    private void Note()
    {
        if (On) Interlocked.Increment(ref _count);
    }

    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _texts = new();

    /// <summary>The text of every read since <see cref="Start"/>, for a test of what a read asks for.</summary>
    public IReadOnlyList<string> Texts => _texts.ToList();

    private void NoteRead(DbCommand command)
    {
        if (!On || !command.CommandText.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase)) return;
        Interlocked.Increment(ref _reads);
        _texts.Enqueue(command.CommandText);
    }

    public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    {
        Note();
        NoteRead(command);
        return result;
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        Note();
        NoteRead(command);
        return ValueTask.FromResult(result);
    }

    public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
    {
        Note();
        return ValueTask.FromResult(result);
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Note();
        return ValueTask.FromResult(result);
    }
}

/// <summary>
/// Pulling (docs/SPEC.md 4.18, package C): a working connection made with the current keys and client ID, holding the stub's
/// refresh token protected as the feature protects it; links stored directly (linking is package D); a pull run in a scope
/// with the budget set, as the schedule runs it. All values are synthetic.
/// </summary>
internal static class PullKit
{
    public static readonly DateOnly Start = new(2026, 11, 1);

    public static async Task<Guid> SeedConnectionAsync(BankFeedApp app, BankConnectionState state = BankConnectionState.Working, string? clientId = null,
        string? thumbprint = null, DateTimeOffset? troubleSince = null, DateTimeOffset? stateSince = null, Guid? budgetId = null,
        string grant = StubOpenfeed.GrantId, string refreshToken = StubOpenfeed.RefreshToken)
    {
        await app.SetUpConnectAsync();
        using var signing = await app.SigningAsync();
        var tokens = app.Service<BankFeedTokens>();
        var id = Guid.Empty;
        await app.DbIn(async db =>
        {
            var connection = new BankConnection
            {
                GrantId = state == BankConnectionState.AwaitingConsent ? null : grant, ClientId = clientId ?? StubOpenfeed.ClientId,
                DpopThumbprint = thumbprint ?? signing.DpopThumbprint, RefreshTokenProtected = tokens.Protect(refreshToken), State = state,
                StateSince = stateSince ?? DateTimeOffset.UtcNow, TroubleSince = troubleSince, Institutions = "Example Bank",
                ConsentHandle = state == BankConnectionState.AwaitingConsent ? "handle-" + Guid.NewGuid().ToString("N") : null,
                CreatedAt = DateTimeOffset.UtcNow,
            };
            db.Add(connection);
            await db.SaveChangesAsync();
            id = connection.Id;
        }, budgetId);
        return id;
    }

    /// <summary>A Dosh cash account with a starting balance, in the budget given (the default if omitted).</summary>
    public static Task<Guid> AccountAsync(BankFeedApp app, Guid? budgetId = null) =>
        new TestApi(app.Client(), budgetId).CreateAccount(BudgetKit.Name("Everyday"), openingCents: 10000);

    /// <summary>Lists <paramref name="bankAccountId"/> for the grant at the stub.</summary>
    public static void List(BankFeedApp app, string bankAccountId) => app.Openfeed.Accounts.Add(new JsonObject
    {
        ["accountId"] = bankAccountId, ["displayName"] = "Invented Everyday", ["maskedNumber"] = "xxxx1234", ["providerName"] = "Example Bank",
    });

    /// <summary>A link stored directly, its bank account listed at the stub unless told otherwise.</summary>
    public static async Task<Guid> LinkAsync(BankFeedApp app, Guid connectionId, Guid accountId, string bankAccountId, DateOnly? newest = null,
        DateTimeOffset? linkedAt = null, BankLinkState state = BankLinkState.Working, Guid? budgetId = null, bool listed = true,
        DateTimeOffset? lastPullAt = null)
    {
        if (listed) List(app, bankAccountId);
        var id = Guid.Empty;
        await app.DbIn(async db =>
        {
            var link = new BankLink
            {
                AccountId = accountId, ConnectionId = connectionId, BankAccountId = bankAccountId, BankAccountName = "Invented Everyday",
                MaskedNumber = "xxxx1234", Institution = "Example Bank", StartDate = Start, State = state, NewestPostedDate = newest,
                LinkedAt = linkedAt ?? DateTimeOffset.UtcNow, LastPullAt = lastPullAt,
            };
            db.Add(link);
            await db.SaveChangesAsync();
            id = link.Id;
        }, budgetId);
        return id;
    }

    public static async Task<PullSummary> PullAsync(BankFeedApp app, Guid connectionId, Guid? budgetId = null, CancellationToken ct = default)
    {
        await using var scope = app.Factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<CurrentBudget>().Set(budgetId ?? TestHost.DefaultBudgetId);
        return await scope.ServiceProvider.GetRequiredService<BankFeedPuller>().PullConnectionAsync(connectionId, ct);
    }

    /// <summary>The account's rows that came from the feed, read past the budget filter.</summary>
    public static async Task<List<Budgeting.Api.Transactions.Transaction>> RowsAsync(BankFeedApp app, Guid accountId)
    {
        List<Budgeting.Api.Transactions.Transaction> rows = [];
        await app.Db(async db => rows = (await db.Set<Budgeting.Api.Transactions.Transaction>().IgnoreQueryFilters().AsNoTracking()
            .Where(t => t.AccountId == accountId && t.ImportId != null).ToListAsync()).Where(t => t.ImportId!.StartsWith(FeedRows.ImportIdPrefix, StringComparison.Ordinal)).ToList());
        return rows;
    }

    public static async Task<BankConnection?> ConnectionAsync(BankFeedApp app, Guid id)
    {
        BankConnection? row = null;
        await app.Db(async db => row = await db.Set<BankConnection>().IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(c => c.Id == id));
        return row;
    }

    public static async Task<BankLink> LinkRowAsync(BankFeedApp app, Guid id)
    {
        BankLink? row = null;
        await app.Db(async db => row = await db.Set<BankLink>().IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(l => l.Id == id));
        return row!;
    }

    public static string DataPath(string bankAccountId, string rest) => $"/v1/banking/accounts/{bankAccountId}/{rest}";

    /// <summary>Every request the stub saw at the data API.</summary>
    public static List<StubOpenfeed.Seen> DataCalls(BankFeedApp app) =>
        app.Openfeed.Requests.Where(r => r.Uri.GetLeftPart(UriPartial.Authority) == StubOpenfeed.Api).ToList();

    public static int Refreshes(BankFeedApp app) =>
        app.Openfeed.To(new Uri(StubOpenfeed.TokenEndpoint).AbsolutePath).Count(r => r.Form.GetValueOrDefault("grant_type") == "refresh_token");

    /// <summary>POST Sync now for an account.</summary>
    public static Task<HttpResponseMessage> SyncAsync(BankFeedApp app, HttpClient client, Guid accountId) =>
        app.Keep(client.PostAsync($"/api/budgets/{TestHost.DefaultBudgetId}/accounts/{accountId}/bank-link/sync", null));
}
