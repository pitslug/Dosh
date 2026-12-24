using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Budgeting.Api.FileImport;
using Budgeting.Api.Infrastructure;
using Budgeting.Api.Tests.Auth;
using Budgeting.Api.Tests.Budgets;
using Budgeting.Api.Transactions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Budgeting.Api.Tests.Infrastructure;

/// <summary>
/// How large a request may be (docs/SPEC.md 4, "Request sizes"), on the real server on a loopback port: the in-memory test server
/// enforces no limit. A request is written by hand, its length named and its body held back, so an answer proves the body
/// was refused, or never asked for, rather than read.
/// </summary>
public sealed class BodyLimitTests : IDisposable
{
    private readonly TestHost _host;

    public BodyLimitTests() : this(testAuth: true) { }

    private BodyLimitTests(bool testAuth)
    {
        _host = new TestHost { UseTestAuth = testAuth };
        _host.UseKestrel(0);
        _host.StartServer();
    }

    public void Dispose() => _host.Dispose();

    private static string Budget(string path) => $"/api/budgets/{TestHost.DefaultBudgetId}{path}";

    private static string Ingest => Budget($"/ingest/accounts/{Guid.NewGuid()}/transactions");

    private static string FileImport => Budget($"/accounts/{Guid.NewGuid()}/file-import");

    /// <summary>
    /// Sends the head of a request naming a body of <paramref name="length"/> bytes (or a chunked one), then only
    /// <paramref name="sent"/>, and reads the answer's status and body. The wait is the test's own bound: only a hang reaches it.
    /// </summary>
    private static async Task<(int Status, string Body)> SendAsync(WebApplicationFactory<Program> host, string method, string path, long? length, byte[]? sent = null,
        string contentType = "application/json", string? headers = null)
    {
        var port = host.CreateClient().BaseAddress!.Port;
        using var bound = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, port, bound.Token);
        await using var stream = tcp.GetStream();
        var framing = length is null ? "Transfer-Encoding: chunked" : $"Content-Length: {length}";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(
            $"{method} {path} HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\nX-Requested-With: fetch\r\nContent-Type: {contentType}\r\n{headers}{framing}\r\n\r\n"), bound.Token);
        if (sent is not null) await stream.WriteAsync(sent, bound.Token);

        var answer = new StringBuilder();
        var buffer = new byte[8192];
        while (true)
        {
            var text = answer.ToString();
            var end = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            if (end >= 0 && Whole(text[..end], text[(end + 4)..])) return (int.Parse(text[9..12]), text[(end + 4)..]);
            int read;
            try { read = await stream.ReadAsync(buffer, bound.Token); }
            catch (IOException) when (end >= 0) { read = 0; }
            if (read == 0) return end >= 0 ? (int.Parse(text[9..12]), text[(end + 4)..]) : (0, "");
            answer.Append(Encoding.UTF8.GetString(buffer, 0, read));
        }

        static bool Whole(string head, string body)
        {
            if (head.Contains("chunked", StringComparison.OrdinalIgnoreCase)) return body.EndsWith("0\r\n\r\n", StringComparison.Ordinal);
            var at = head.IndexOf("Content-Length: ", StringComparison.OrdinalIgnoreCase);
            return at < 0 || Encoding.UTF8.GetByteCount(body) >= int.Parse(head[(at + 16)..].Split('\r')[0]);
        }
    }

    private static byte[] Chunk(int bytes) => Encoding.ASCII.GetBytes($"{bytes:x}\r\n{{\"username\":\"{new string('a', bytes - 13)}\r\n");

    private static void AssertTooLarge((int Status, string Body) answer)
    {
        Assert.Equal(413, answer.Status);
        var json = answer.Body[answer.Body.IndexOf('{')..(answer.Body.LastIndexOf('}') + 1)];
        var problem = JsonNode.Parse(json)!;
        Assert.Equal("request_too_large", (string?)problem["code"]);
        Assert.Equal("This request is too large. Send less at a time.", (string?)problem["detail"]);
        Assert.False(string.IsNullOrEmpty((string?)problem["traceId"]));
    }

    [Theory]
    [InlineData("/api/auth/setup")]
    [InlineData("/api/auth/login")]
    [InlineData("/api/auth/app/session")]
    [InlineData("/api/auth/invites/lookup")]
    [InlineData("/api/auth/invites/accept")]
    [InlineData("/api/auth/invites/oidc/start")]
    public async Task Before_sign_in_a_body_over_16_KB_is_refused_unread(string path)
    {
        using var real = new BodyLimitTests(testAuth: false);
        AssertTooLarge(await SendAsync(real._host, "POST", path, 16 * 1024 + 1));
    }

    [Fact]
    public async Task Before_sign_in_a_body_of_no_stated_length_is_cut_off_at_the_limit()
    {
        using var real = new BodyLimitTests(testAuth: false);
        AssertTooLarge(await SendAsync(real._host, "POST", "/api/auth/login", null, Chunk(17 * 1024)));
    }

    [Fact]
    public async Task The_longest_invite_answer_the_app_allows_is_read()
    {
        using var real = new BodyLimitTests(testAuth: false);
        // Every character as a six-byte escape, the longest JSON has.
        static string Escaped(int n) => string.Concat(Enumerable.Repeat("\\" + "u0101", n));
        var body = Encoding.ASCII.GetBytes($"{{\"token\":\"{Escaped(200)}\",\"username\":\"{Escaped(64)}\",\"displayName\":\"{Escaped(100)}\",\"password\":\"{Escaped(1024)}\"}}");

        var answer = await SendAsync(real._host, "POST", "/api/auth/invites/accept", body.Length, body);

        Assert.True(body.Length < BodyLimits.Anonymous);
        Assert.InRange(answer.Status, 400, 410); // refused for what it says, not for its size
    }

    [Fact]
    public async Task A_form_posted_to_the_single_sign_on_callback_is_held_to_the_small_limit()
    {
        using var host = AuthTestKit.NewHost(AuthApp.EnvOidc());
        var logs = new LogCapture();
        using var app = host.WithWebHostBuilder(b => b.ConfigureServices(services => services.AddSingleton<ILoggerProvider>(logs)));
        app.UseKestrel(0);
        app.StartServer();
        var form = Encoding.ASCII.GetBytes("state=" + new string('a', 17 * 1024));

        var (status, _) = await SendAsync(app, "POST", "/signin-oidc", form.Length, form, "application/x-www-form-urlencoded");

        // Sent back to the sign-in page as any failure is; the log says it was the server that stopped reading.
        Assert.Equal(302, status);
        Assert.Contains("Single sign-on failed at the callback (BadHttpRequestException)", logs.All);
    }

    [Theory]
    [InlineData("POST", "/transactions")]
    [InlineData("PATCH", "/transactions/00000000-0000-0000-0000-000000000001")] // read by hand (PatchBody)
    [InlineData("PUT", "/categories/order")]
    [InlineData("POST", "/transactions/bulk")]
    public async Task An_ordinary_body_over_1_MB_is_refused_unread(string method, string path) =>
        AssertTooLarge(await SendAsync(_host, method, Budget(path), BodyLimits.Default + 1));

    [Fact]
    public async Task The_largest_bulk_change_and_the_largest_split_fit_the_ordinary_limit()
    {
        var api = _host.CreateClient();
        var ids = Enumerable.Range(0, TransactionQueries.MaxPageSize).Select(_ => Guid.NewGuid()).ToList();
        var bulk = await api.PostAsJsonAsync(Budget("/transactions/bulk"), new { ids, action = "clear" });
        Assert.NotEqual(HttpStatusCode.RequestEntityTooLarge, bulk.StatusCode);

        // Three bytes a character, as a browser sends them.
        var memo = new string('\u4e00', Budgeting.Api.Accounts.FieldLimits.Memo);
        var lines = string.Join(",", Enumerable.Range(0, TransactionWriter.MaxSplitLines)
            .Select(_ => $"{{\"categoryId\":\"{Guid.NewGuid()}\",\"amountCents\":-1000000000000,\"memo\":\"{memo}\"}}"));
        var body = new StringContent($"{{\"accountId\":\"{Guid.NewGuid()}\",\"splits\":[{lines}]}}", Encoding.UTF8, "application/json");
        Assert.InRange(body.Headers.ContentLength!.Value, 600_000, BodyLimits.Default);
        Assert.Equal(HttpStatusCode.BadRequest, (await api.PostAsync(Budget("/transactions"), body)).StatusCode);
    }

    [Fact]
    public async Task An_ingest_batch_may_be_larger_than_an_ordinary_body()
    {
        var api = _host.CreateClient();
        var account = await api.PostAsJsonAsync(Budget("/accounts"), new { name = BudgetKit.Name("Everyday"), group = "cash", openingCents = 0, asAt = "2026-12-01" });
        var id = JsonNode.Parse(await account.Content.ReadAsStringAsync())!["id"]!.GetValue<Guid>();
        var rows = Enumerable.Range(0, 20_001).Select(i => new
        {
            importId = $"synthetic:2026-12-01:-1234:{i:x16}:0", date = "2026-12-01", amountCents = -1234, payeeName = "Corner shop 1234 Exampletown", memo = "Card purchase, a synthetic row of ordinary length",
        });

        var answer = await api.PostAsJsonAsync(Budget($"/ingest/accounts/{id}/transactions"), new { source = "test", transactions = rows });

        // One row too many: the whole batch was read and counted.
        Assert.Equal(HttpStatusCode.BadRequest, answer.StatusCode);
        Assert.Contains("at most 20,000 transactions", await answer.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task An_ingest_batch_over_8_MB_is_refused_unread() =>
        AssertTooLarge(await SendAsync(_host, "POST", Ingest, BodyLimits.IngestBatch + 1));

    [Theory]
    [InlineData("not json", "application/json", HttpStatusCode.BadRequest)]
    [InlineData("null", "application/json", HttpStatusCode.BadRequest)]
    [InlineData("", "application/json", HttpStatusCode.BadRequest)]
    [InlineData("{\"transactions\":7}", "application/json", HttpStatusCode.BadRequest)]
    [InlineData("{}", "text/plain", HttpStatusCode.UnsupportedMediaType)]
    public async Task An_ingest_batch_read_by_hand_refuses_what_binding_refused(string body, string type, HttpStatusCode expected)
    {
        var answer = await _host.CreateClient().PostAsync(Ingest, new StringContent(body, Encoding.UTF8, type));

        Assert.Equal(expected, answer.StatusCode);
        if (expected == HttpStatusCode.BadRequest)
            Assert.Equal("The request could not be read: something is missing, has the wrong type, or is not one of the choices its field takes.",
                (string?)JsonNode.Parse(await answer.Content.ReadAsStringAsync())!["detail"]);
    }

    [Fact]
    public async Task A_bank_file_over_an_ordinary_body_is_read_and_one_over_its_own_limit_is_refused_in_its_own_words()
    {
        var api = _host.CreateClient();
        var account = await api.PostAsJsonAsync(Budget("/accounts"), new { name = BudgetKit.Name("Everyday"), group = "cash", openingCents = 0, asAt = "2026-12-01" });
        var id = JsonNode.Parse(await account.Content.ReadAsStringAsync())!["id"]!.GetValue<Guid>();
        var path = Budget($"/accounts/{id}/file-import/preview");

        async Task<string?> CodeAsync(int bytes)
        {
            using var form = new MultipartFormDataContent { { new ByteArrayContent(new byte[bytes]), "file", "bank.csv" } };
            var answer = await api.PostAsync(path, form);
            Assert.Equal(HttpStatusCode.BadRequest, answer.StatusCode);
            return (string?)JsonNode.Parse(await answer.Content.ReadAsStringAsync())!["code"];
        }

        Assert.NotEqual(BankFileCodes.TooLarge, await CodeAsync(BankFileReader.MaxBytes));
        Assert.Equal(BankFileCodes.TooLarge, await CodeAsync(BankFileReader.MaxBytes + 1));
    }

    [Fact]
    public async Task Someone_not_signed_in_is_answered_401_without_a_raised_limits_body_being_asked_for()
    {
        using var real = new BodyLimitTests(testAuth: false);
        Assert.Equal(401, (await SendAsync(real._host, "POST", Ingest, BodyLimits.IngestBatch)).Status);
        Assert.Equal(401, (await SendAsync(real._host, "POST", FileImport, BankFileReader.MaxBytes, contentType: "multipart/form-data; boundary=x")).Status);
        Assert.Equal(401, (await SendAsync(real._host, "POST", FileImport + "/preview", BankFileReader.MaxBytes, contentType: "multipart/form-data; boundary=x")).Status);
    }

    [Fact]
    public async Task Someone_with_no_access_to_the_budget_is_answered_404_without_a_raised_limits_body_being_asked_for()
    {
        var outsider = await BudgetKit.AddUserAsync(_host.Services, "outsider");
        var header = $"{TestHost.UserHeader}: {outsider}\r\n";
        Assert.Equal(404, (await SendAsync(_host, "POST", Ingest, BodyLimits.IngestBatch, headers: header)).Status);
        Assert.Equal(404, (await SendAsync(_host, "POST", FileImport, BankFileReader.MaxBytes, contentType: "multipart/form-data; boundary=x", headers: header)).Status);
    }

    // ---- What each endpoint carries ----

    /// <summary>
    /// The only endpoints that read more than <see cref="BodyLimits.Default"/>. One that joins them reads its body by hand after
    /// <c>BudgetAccessFilter</c>, and its figure is worked out from the largest request its own caps allow (docs/SPEC.md 4).
    /// </summary>
    private static readonly Dictionary<string, long> Raised = new()
    {
        ["/api/budgets/{budgetId}/ingest/accounts/{id:guid}/transactions"] = 8 * 1024 * 1024,
        ["/api/budgets/{budgetId}/accounts/{id:guid}/file-import"] = 5 * 1024 * 1024 + 64 * 1024,
        ["/api/budgets/{budgetId}/accounts/{id:guid}/file-import/preview"] = 5 * 1024 * 1024 + 64 * 1024,
    };

    private List<RouteEndpoint> Endpoints() =>
        [.. _host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().Where(e => e.Order != int.MaxValue)];

    private static bool TakesABody(RouteEndpoint e) =>
        e.Metadata.GetMetadata<IHttpMethodMetadata>() is not { HttpMethods: var methods } || methods.Any(m => m is not ("GET" or "HEAD"));

    [Fact]
    public void Only_the_listed_endpoints_read_more_than_the_ordinary_limit()
    {
        var raised = Endpoints().Select(e => (Path: e.RoutePattern.RawText!, Limit: e.Metadata.GetMetadata<IRequestSizeLimitMetadata>()))
            .Where(e => e.Limit is not null && e.Limit.MaxRequestBodySize is null or > BodyLimits.Default);

        Assert.Equal(Raised.OrderBy(r => r.Key, StringComparer.Ordinal).Select(r => (r.Key, (long?)r.Value)),
            raised.Select(r => (r.Path, r.Limit!.MaxRequestBodySize)).OrderBy(r => r.Path, StringComparer.Ordinal));
    }

    [Fact]
    public void A_raised_limits_endpoint_needs_sign_in_and_binds_no_body()
    {
        foreach (var endpoint in Endpoints().Where(e => Raised.ContainsKey(e.RoutePattern.RawText!)))
        {
            Assert.NotEmpty(endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>());
            Assert.Null(endpoint.Metadata.GetMetadata<IAllowAnonymous>());
            // A bound body leaves this; one read by hand does not.
            Assert.Null(endpoint.Metadata.GetMetadata<IAcceptsMetadata>());
        }
    }

    [Fact]
    public void Every_endpoint_that_answers_before_sign_in_and_takes_a_body_has_the_small_limit()
    {
        var anonymous = Endpoints().Where(e => e.Metadata.GetMetadata<IAllowAnonymous>() is not null && TakesABody(e)).ToList();
        Assert.True(anonymous.Count >= 9);
        foreach (var endpoint in anonymous)
        {
            // The AI assistant's address checks its key before it reads a byte, and holds itself to 64 KB.
            var most = endpoint.RoutePattern.RawText == "/mcp" ? 64 * 1024 : BodyLimits.Anonymous;
            Assert.True(endpoint.Metadata.GetMetadata<IRequestSizeLimitMetadata>()?.MaxRequestBodySize <= most,
                $"{endpoint.RoutePattern.RawText} answers before sign-in, so it needs WithBodyLimit(BodyLimits.Anonymous).");
        }
    }
}
