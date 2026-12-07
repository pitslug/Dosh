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
    public const string AdminPassword = "bank-feed-admin-password";

    private readonly string _dataDir;
    private readonly string _webRoot;
    private Guid? _adminId;

    private BankFeedApp(TestHost host, string dataDir, string webRoot, TimeProvider? clock)
    {
        Host = host;
        _dataDir = dataDir;
        _webRoot = webRoot;
        Host.Interceptors.Add(Queries);
        Factory = host.WithWebHostBuilder(b => b.ConfigureServices(s =>
        {
            s.AddSingleton<ILoggerProvider>(Logs);
            s.AddSingleton<BankFeedHttpHandlerFactory>(new StubOpenfeedFactory(Openfeed));
            if (clock is not null) s.AddSingleton(clock);
            var original = s.Last(d => d.ServiceType == typeof(IDataProtectionProvider));
            s.Remove(original);
            s.AddSingleton<IDataProtectionProvider>(sp => new CountingProvider(Inner(original, sp), Unprotects));
        }));
    }

    public TestHost Host { get; }
    public WebApplicationFactory<Program> Factory { get; }
    public LogCapture Logs { get; } = new();
    public UnprotectCounter Unprotects { get; } = new();
    public QueryCounter Queries { get; } = new();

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

    public Task SetOperatorAsync(string? name, string? contact) =>
        SetRowsAsync((BankFeedSettingKeys.OperatorName, name), (BankFeedSettingKeys.OperatorContact, contact));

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

/// <summary>Counts database commands while switched on.</summary>
internal sealed class QueryCounter : DbCommandInterceptor
{
    private int _count;
    public volatile bool On;

    public int Count => _count;

    public void Start()
    {
        Interlocked.Exchange(ref _count, 0);
        On = true;
    }

    private void Note()
    {
        if (On) Interlocked.Increment(ref _count);
    }

    public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    {
        Note();
        return result;
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        Note();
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
