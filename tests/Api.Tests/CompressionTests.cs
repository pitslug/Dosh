using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using Budgeting.Api.Tests.Budgets;
using Budgeting.Api.WebClient;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.ResponseCompression;

namespace Budgeting.Api.Tests;

/// <summary>
/// What is sent compressed (docs/SPEC.md 7, <c>CompressionFeature</c>): a budget's reads and the web client's hashed files,
/// over HTTPS too, to a client that asks. Everything else is sent as it is, so nothing that carries a secret (sign-in, keys,
/// invites, the AI assistant) ever has a length that depends on it.
/// </summary>
public sealed class CompressionTests : IDisposable
{
    private static readonly string Script = string.Concat(Enumerable.Repeat("console.log('the web client');\n", 200));
    private readonly string _webRoot = Path.Combine(Path.GetTempPath(), "compression-" + Guid.NewGuid().ToString("N"));

    public CompressionTests()
    {
        foreach (var folder in new[] { "assets", "phone/_expo", "phone/assets" }) Directory.CreateDirectory(Path.Combine(_webRoot, folder));
        File.WriteAllText(Path.Combine(_webRoot, "index.html"), "<!DOCTYPE html><html><body>web client</body></html>");
        File.WriteAllText(Path.Combine(_webRoot, "phone", "index.html"), "<!DOCTYPE html><html><body>phone</body></html>");
        File.WriteAllText(Path.Combine(_webRoot, "assets", "index-B4x9Qz1a.js"), Script);
        File.WriteAllText(Path.Combine(_webRoot, "phone", "_expo", "index-0123abcd.js"), Script);
        File.WriteAllBytes(Path.Combine(_webRoot, "phone", "assets", "font.0123abcd.woff2"), new byte[4000]);
        File.WriteAllBytes(Path.Combine(_webRoot, "phone", "assets", "font.0123abcd.ttf"), new byte[4000]);
    }

    public void Dispose()
    {
        try { Directory.Delete(_webRoot, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private TestHost Host()
    {
        var host = new TestHost();
        host.Settings[WebHostDefaults.WebRootKey] = _webRoot;
        return host;
    }

    /// <summary>A client on HTTPS, as a server behind a proxy is reached, that takes what <paramref name="accepts"/> names.</summary>
    private static HttpClient Client(TestHost host, string? accepts = "gzip")
    {
        var client = host.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        if (accepts is not null) client.DefaultRequestHeaders.Add("Accept-Encoding", accepts);
        return client;
    }

    private static readonly string Budget = $"/api/budgets/{TestHost.DefaultBudgetId}";

    private static async Task<string> UnzipAsync(HttpResponseMessage response)
    {
        Assert.Equal("gzip", Assert.Single(response.Content.Headers.ContentEncoding));
        await using var unzipped = new GZipStream(await response.Content.ReadAsStreamAsync(), CompressionMode.Decompress);
        using var reader = new StreamReader(unzipped, Encoding.UTF8);
        return await reader.ReadToEndAsync();
    }

    [Fact]
    public async Task A_budgets_read_is_compressed_over_https_and_says_the_same()
    {
        using var host = Host();
        var plain = await Client(host, accepts: null).GetStringAsync(Budget + "/categories");
        using var response = await Client(host).GetAsync(Budget + "/categories");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(plain, await UnzipAsync(response));
        Assert.Contains("Accept-Encoding", response.Headers.Vary);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
    }

    [Theory]
    [InlineData("/assets/index-B4x9Qz1a.js")]
    [InlineData("/phone/_expo/index-0123abcd.js")]
    public async Task A_hashed_file_of_the_web_client_is_compressed_and_still_kept_for_a_year(string path)
    {
        using var host = Host();
        using var response = await Client(host).GetAsync(path);

        Assert.Equal(Script, await UnzipAsync(response));
        Assert.Equal("public, max-age=31536000, immutable", response.Headers.CacheControl?.ToString());
        Assert.Contains("nosniff", response.Headers.GetValues("X-Content-Type-Options"));
    }

    [Fact]
    public async Task A_browser_that_takes_brotli_gets_it()
    {
        using var host = Host();
        using var response = await Client(host, "gzip, deflate, br, zstd").GetAsync("/assets/index-B4x9Qz1a.js");

        Assert.Equal("br", Assert.Single(response.Content.Headers.ContentEncoding));
    }

    [Theory]
    [InlineData("/api/budgets/00000000-0000-0000-0000-00000000b0d6/categories")]
    [InlineData("/assets/index-B4x9Qz1a.js")]
    public async Task A_client_that_asks_for_no_compression_gets_none(string path)
    {
        using var host = Host();
        using var response = await Client(host, accepts: null).GetAsync(path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty(response.Content.Headers.ContentEncoding);
    }

    /// <summary>Each answers 200 with a kind of content that would be compressed if its address were named, so none passes for another reason.</summary>
    [Theory]
    [InlineData("/api/auth/config")]
    [InlineData("/api/auth/me")]
    [InlineData("/api/users")]
    [InlineData("/api/users/invites")]
    [InlineData("/api/bank-feed")]
    [InlineData("/")]
    [InlineData("/budget")]
    [InlineData("/phone/")]
    public async Task Anything_else_is_sent_as_it_is(string path)
    {
        using var host = Host();
        var admin = await BudgetKit.AddUserAsync(host.Services, "compression.admin", isAdmin: true);
        using var response = await TestHost.As(Client(host), admin).GetAsync(path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains(response.Content.Headers.ContentType?.MediaType, ResponseCompressionDefaults.MimeTypes);
        Assert.Empty(response.Content.Headers.ContentEncoding);
    }

    [Theory]
    [InlineData("GET", "/api/budgets", true)]
    [InlineData("GET", "/api/budgets/1/accounts", true)]
    [InlineData("GET", "/assets/index.js", true)]
    [InlineData("GET", "/phone/_expo/index.js", true)]
    [InlineData("GET", "/phone/assets/font.ttf", true)]
    [InlineData("HEAD", "/api/budgets", false)]
    [InlineData("POST", "/api/budgets/1/assistant/key", false)]
    [InlineData("PUT", "/api/budgets/1/assistant/payees", false)]
    [InlineData("GET", "/api/budgets-elsewhere", false)]
    [InlineData("GET", "/api/assets/index.js", false)]
    [InlineData("GET", "/mcp", false)]
    [InlineData("POST", "/mcp", false)]
    [InlineData("GET", "/app-sign-in", false)]
    [InlineData("GET", "/.well-known/jwks.json", false)]
    [InlineData("GET", "/api/auth/settings", false)]
    [InlineData("GET", "/phone/manifest.webmanifest", false)]
    public void What_may_be_compressed_is_named_and_nothing_else_is(string method, string path, bool may)
    {
        var request = new DefaultHttpContext().Request;
        request.Method = method;
        request.Path = path;

        Assert.Equal(may, CompressionFeature.MayCompress(request));
    }

    [Fact]
    public async Task The_phone_versions_fonts_are_compressed_and_a_font_already_compressed_is_not()
    {
        using var host = Host();
        using var plain = await Client(host).GetAsync("/phone/assets/font.0123abcd.ttf");
        using var packed = await Client(host).GetAsync("/phone/assets/font.0123abcd.woff2");

        Assert.Equal("gzip", Assert.Single(plain.Content.Headers.ContentEncoding));
        Assert.Equal(HttpStatusCode.OK, packed.StatusCode);
        Assert.Empty(packed.Content.Headers.ContentEncoding);
    }

    [Fact]
    public async Task A_budgets_write_is_answered_as_it_is_since_one_of_them_makes_a_key()
    {
        using var host = Host();
        using var response = await Client(host).PostAsJsonAsync(Budget + "/category-groups", new { name = "Compression" });

        Assert.True(response.IsSuccessStatusCode, response.StatusCode.ToString());
        Assert.Empty(response.Content.Headers.ContentEncoding);
    }

    [Fact]
    public async Task A_refused_read_keeps_its_problem_body_readable()
    {
        using var host = Host();
        using var response = await Client(host).GetAsync("/api/budgets/00000000-0000-0000-0000-00000000abcd/accounts");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Empty(response.Content.Headers.ContentEncoding);
        Assert.Contains("budget_not_found", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }
}
