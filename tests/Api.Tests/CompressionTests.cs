using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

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

    [Theory]
    [InlineData("/api/auth/config")]
    [InlineData("/api/auth/me")]
    [InlineData("/api/budgets-elsewhere")]
    [InlineData("/api/users")]
    [InlineData("/api/invites")]
    [InlineData("/api/bank-feed")]
    [InlineData("/.well-known/jwks.json")]
    [InlineData("/mcp")]
    [InlineData("/")]
    [InlineData("/budget")]
    [InlineData("/phone/")]
    [InlineData("/phone/assets/font.0123abcd.woff2")]
    public async Task Anything_else_is_sent_as_it_is(string path)
    {
        using var host = Host();
        using var response = await Client(host).GetAsync(path);

        Assert.Empty(response.Content.Headers.ContentEncoding);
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
