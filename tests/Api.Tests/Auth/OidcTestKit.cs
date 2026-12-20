using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Budgeting.Api.Auth;
using Budgeting.Api.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Budgeting.Api.Tests.Auth;

/// <summary>What the stub provider puts in the next ID token it issues.</summary>
internal sealed record StubSignIn(string Subject, string Nonce, DateTimeOffset? AuthTime, string? PreferredUsername = null);

/// <summary>
/// A pretend OpenID Connect provider answering discovery, key set and token requests with a real RSA-signed ID
/// token, so the whole callback can be driven without a live provider. It serves any host name, naming itself
/// <c>https://&lt;host&gt;</c> unless told to claim another issuer. All values are synthetic.
/// </summary>
internal sealed class StubProvider : HttpMessageHandler
{
    public const string Issuer = "https://id.example.test";
    public const string ClientId = "budget-client";

    /// <summary>Put in every discovery document and token error, to prove provider responses never reach a log or a response body.</summary>
    public const string Marker = "provider-marker-7f3a";

    private readonly RSA _rsa = RSA.Create(2048);

    /// <summary>When set, the discovery document claims this issuer instead of its own address.</summary>
    public string? DiscoveryIssuerOverride { get; set; }

    /// <summary>When set, ID tokens carry this <c>iss</c> instead of the provider's own address.</summary>
    public string? TokenIssuerOverride { get; set; }

    /// <summary>When true, the token endpoint answers with an error whose description is <see cref="Marker"/>.</summary>
    public bool TokenEndpointFails { get; set; }

    /// <summary>When true, the discovery document offers pushed authorisation requests.</summary>
    public bool OffersPushedRequests { get; set; }

    public StubSignIn? Next { get; set; }

    /// <summary>Claims put in every ID token over the usual ones, last of all: another nonce, say. Null leaves the claim out.</summary>
    public Dictionary<string, object?> ClaimChanges { get; } = [];

    /// <summary>Run once when the token endpoint is next called, so during the callback: interleaves another change by hand.</summary>
    public Func<Task>? BeforeToken
    {
        get => _beforeToken;
        set => _beforeToken = value;
    }

    private Func<Task>? _beforeToken;

    /// <summary>When above zero, the discovery document carries a field of this many characters, to test the size cap.</summary>
    public int DiscoveryPadding { get; set; }

    /// <summary>As <see cref="DiscoveryPadding"/>, for the key set and the token response.</summary>
    public int KeySetPadding { get; set; }

    public int TokenPadding { get; set; }

    public ConcurrentQueue<string> Requests { get; } = new();

    /// <summary>The form bodies sent to the token endpoint, to check what the server sends the provider.</summary>
    public ConcurrentQueue<string> TokenRequestBodies { get; } = new();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri!;
        var self = $"https://{uri.Authority}";
        Requests.Enqueue(uri.ToString());
        switch (uri.AbsolutePath)
        {
            case "/.well-known/openid-configuration":
                var discovery = new Dictionary<string, object>
                {
                    ["issuer"] = DiscoveryIssuerOverride ?? self,
                    ["authorization_endpoint"] = self + "/authorize",
                    ["token_endpoint"] = self + "/token",
                    ["jwks_uri"] = self + "/jwks",
                    ["response_types_supported"] = new[] { "code" },
                    ["subject_types_supported"] = new[] { "public" },
                    ["id_token_signing_alg_values_supported"] = new[] { "RS256" },
                    ["code_challenge_methods_supported"] = new[] { "S256" },
                    ["service_documentation"] = Marker,
                    ["x_padding"] = new string('p', DiscoveryPadding),
                };
                if (OffersPushedRequests) discovery["pushed_authorization_request_endpoint"] = self + "/pushed";
                return Json(discovery);
            case "/jwks":
                var key = _rsa.ExportParameters(false);
                return Json(new { keys = new[] { new { kty = "RSA", use = "sig", alg = "RS256", kid = "k1", n = Base64UrlEncoder.Encode(key.Modulus), e = Base64UrlEncoder.Encode(key.Exponent) } }, x_padding = new string('p', KeySetPadding) });
            case "/token" when request.Method == HttpMethod.Post:
                TokenRequestBodies.Enqueue(request.Headers.Authorization + " " + await request.Content!.ReadAsStringAsync(cancellationToken));
                if (Interlocked.Exchange(ref _beforeToken, null) is { } hook) await hook();
                if (TokenEndpointFails) return Json(new { error = "invalid_grant", error_description = Marker }, HttpStatusCode.BadRequest);
                var next = Next ?? throw new InvalidOperationException("The test did not say who signs in next.");
                var accessToken = "access-" + Guid.NewGuid().ToString("N");
                return Json(new { access_token = accessToken, token_type = "Bearer", expires_in = 300, id_token = IdToken(TokenIssuerOverride ?? self, next, accessToken), x_padding = new string('p', TokenPadding) });
            default:
                return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }

    private string IdToken(string issuer, StubSignIn who, string accessToken)
    {
        var hash = SHA256.HashData(Encoding.ASCII.GetBytes(accessToken));
        var claims = new Dictionary<string, object>
        {
            ["sub"] = who.Subject,
            ["nonce"] = who.Nonce,
            ["at_hash"] = Base64UrlEncoder.Encode(hash[..16]),
        };
        if (who.AuthTime is { } authTime) claims["auth_time"] = authTime.ToUnixTimeSeconds();
        if (who.PreferredUsername is not null) claims["preferred_username"] = who.PreferredUsername;
        foreach (var (name, value) in ClaimChanges)
        {
            if (value is null) claims.Remove(name);
            else claims[name] = value;
        }
        var now = DateTime.UtcNow;
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = ClientId,
            IssuedAt = now,
            NotBefore = now.AddMinutes(-1),
            Expires = now.AddMinutes(5),
            Claims = claims,
            SigningCredentials = new SigningCredentials(new RsaSecurityKey(_rsa) { KeyId = "k1" }, SecurityAlgorithms.RsaSha256),
        });
    }

    private static HttpResponseMessage Json(object body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };

    // The same instance is handed to several HttpClients; none of them may dispose it.
    protected override void Dispose(bool disposing) { }
}

internal sealed class StubHandlerFactory(StubProvider stub) : OidcHttpHandlerFactory
{
    public override HttpMessageHandler Create() => stub;
}

/// <summary>Collects every log line, with any exception, so tests can prove what is never logged.</summary>
internal sealed class LogCapture : ILoggerProvider
{
    public ConcurrentQueue<string> Lines { get; } = new();

    public string All => string.Join("\n", Lines);

    public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

    public void Dispose() { }

    private sealed class Logger(LogCapture owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            owner.Lines.Enqueue($"{logLevel} {category}: {formatter(state, exception)} {exception}");
    }
}

internal sealed class ManualClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>
/// One running app for a sign-in settings test: the stub provider wired in, logs captured, and (by default) a
/// private DATA_DIR so the signing keys really are kept there. <see cref="Restart"/> starts a second app on the
/// same database, as a container restart would.
/// </summary>
internal sealed class AuthApp : IAsyncDisposable
{
    public const string AdminUsername = AuthTestKit.AdminUsername;
    public const string AdminPassword = AuthTestKit.AdminPassword;

    private readonly string _dataDir;

    private AuthApp(TestHost host, string dataDir, StubProvider stub, LogCapture logs, TimeProvider? clock, IEnumerable<(string Key, string Value)> extra)
    {
        Host = host;
        _dataDir = dataDir;
        Stub = stub;
        Logs = logs;
        Factory = host.WithWebHostBuilder(b =>
        {
            foreach (var (key, value) in extra) b.UseSetting(key, value);
            b.ConfigureServices(s =>
            {
                s.AddSingleton<OidcHttpHandlerFactory>(new StubHandlerFactory(stub));
                // No test depends on the back channel's 10 second timeout being long enough: on a loaded machine a padded
                // discovery document or key set could take longer to read and fail the round trip for timing alone.
                s.PostConfigure<Microsoft.AspNetCore.Authentication.OpenIdConnect.OpenIdConnectOptions>(AuthNames.OidcScheme, o =>
                {
                    o.Backchannel.Timeout = Timeout.InfiniteTimeSpan;
                    o.BackchannelTimeout = Timeout.InfiniteTimeSpan;
                });
                s.AddSingleton<ILoggerProvider>(logs);
                if (clock is not null) s.AddSingleton(clock);
            });
        });
    }

    public TestHost Host { get; }
    public WebApplicationFactory<Program> Factory { get; }
    public StubProvider Stub { get; }
    public LogCapture Logs { get; }

    public static AuthApp Start(bool keysInDataDir = true, TimeProvider? clock = null, params (string Key, string Value)[] settings)
    {
        var host = new TestHost { UseTestAuth = false };
        foreach (var (key, value) in settings) host.Settings[key] = value;
        var dataDir = Path.Combine(Path.GetTempPath(), "auth-tests-" + Guid.NewGuid().ToString("N"));
        if (keysInDataDir) Directory.CreateDirectory(dataDir);
        host.Settings["DATA_DIR"] = dataDir;
        return new AuthApp(host, dataDir, new StubProvider(), new LogCapture(), clock, []);
    }

    /// <summary>Environment settings for a provider configured in the container's environment.</summary>
    public static (string, string)[] EnvOidc(params (string, string)[] more) =>
        [("OIDC_ISSUER", StubProvider.Issuer), ("OIDC_CLIENT_ID", StubProvider.ClientId), .. more];

    /// <summary>A second app on the same database and DATA_DIR, with extra settings, as after a restart.</summary>
    public WebApplicationFactory<Program> Restart(LogCapture logs, params (string Key, string Value)[] extra) =>
        new AuthApp(Host, _dataDir, Stub, logs, null, extra).Factory;

    public HttpClient Client() => Client(Factory);

    public static HttpClient Client(WebApplicationFactory<Program> factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true, BaseAddress = new Uri("https://localhost") });

    public T Service<T>() where T : notnull => Factory.Services.GetRequiredService<T>();

    public async Task Db(Func<AppDbContext, Task> action)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        await action(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    public async Task<T> Db<T>(Func<AppDbContext, Task<T>> action)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    /// <summary>Sets the Setting rows directly (as an earlier save would have) and reloads the effective settings.</summary>
    public async Task SetRowsAsync(params (string Key, string? Value)[] rows)
    {
        await Db(async db =>
        {
            foreach (var (key, value) in rows)
            {
                var row = db.Set<Setting>().SingleOrDefault(s => s.Key == key);
                if (row is not null) db.Remove(row);
                if (value is not null) db.Add(new Setting { Key = key, Value = value });
            }
            await db.SaveChangesAsync();
        });
        Service<OidcSchemeManager>().ReloadAndApply(Service<SignInSettingsService>());
    }

    /// <summary>Runs first-run setup on <paramref name="client"/>, leaving it signed in as the admin.</summary>
    public static Task SetUpAdminAsync(HttpClient client) => AuthTestKit.SetUpAdminAsync(client);

    /// <summary>
    /// Follows a whole single-sign-on round trip: the start endpoint, then the provider sending the browser back
    /// to the callback with a code, for which the stub issues an ID token for <paramref name="subject"/>.
    /// Returns the callback's response.
    /// </summary>
    public async Task<HttpResponseMessage> RoundTripAsync(HttpClient client, string startPath, string subject,
        DateTimeOffset? authTime = null, string? preferredUsername = null, Func<Task>? beforeCallback = null)
    {
        var start = await client.GetAsync(startPath);
        Assert.Equal(HttpStatusCode.Redirect, start.StatusCode);
        return await CompleteAsync(client, start.Headers.Location!, subject, authTime, preferredUsername, beforeCallback);
    }

    /// <summary>
    /// Connects the signed-in user on <paramref name="client"/>: <c>POST /auth/oidc/link/start</c> with the password
    /// as fresh-sign-in proof, then the round trip to the address it returns. Returns the callback's response.
    /// </summary>
    public async Task<HttpResponseMessage> LinkAsync(HttpClient client, string? currentPassword, string subject,
        string? returnUrl = null, Func<Task>? beforeCallback = null)
    {
        var start = await client.PostAsJsonAsync("/api/auth/oidc/link/start", new { currentPassword, returnUrl });
        Assert.Equal(HttpStatusCode.OK, start.StatusCode);
        var url = (await start.Content.ReadFromJsonAsync<OidcLinkEndpoints.LinkStartResponse>())!.Url;
        return await CompleteAsync(client, new Uri(url), subject, null, null, beforeCallback);
    }

    /// <summary>
    /// Accepts an invite with single sign-on: <c>POST /auth/invites/oidc/start</c>, then the round trip to the
    /// address it returns, signing in at the provider as <paramref name="subject"/>. Returns the callback's response.
    /// </summary>
    public async Task<HttpResponseMessage> JoinAsync(HttpClient client, string token, string username, string subject,
        string? displayName = null, Func<Task>? beforeCallback = null)
    {
        var start = await client.PostAsJsonAsync("/api/auth/invites/oidc/start", new { token, username, displayName });
        Assert.Equal(HttpStatusCode.OK, start.StatusCode);
        var url = (await start.Content.ReadFromJsonAsync<InviteEndpoints.JoinStartResponse>())!.Url;
        return await CompleteAsync(client, new Uri(url), subject, null, null, beforeCallback);
    }

    private async Task<HttpResponseMessage> CompleteAsync(HttpClient client, Uri authorize, string subject,
        DateTimeOffset? authTime, string? preferredUsername, Func<Task>? beforeCallback)
    {
        Assert.EndsWith("/authorize", authorize.GetLeftPart(UriPartial.Path));
        var query = QueryHelpers.ParseQuery(authorize.Query);
        Stub.Next = new StubSignIn(subject, query["nonce"]!, authTime ?? DateTimeOffset.UtcNow, preferredUsername);
        if (beforeCallback is not null) await beforeCallback();
        return await client.GetAsync($"/signin-oidc?code=test-code&state={Uri.EscapeDataString(query["state"]!)}");
    }

    public async ValueTask DisposeAsync()
    {
        await Host.DisposeAsync();
        if (Directory.Exists(_dataDir)) Directory.Delete(_dataDir, recursive: true);
    }
}
