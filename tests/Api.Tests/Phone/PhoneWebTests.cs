using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Budgeting.Api.Tests.Phone;

/// <summary>
/// The phone version on the web (docs/SPEC.md 4.44, "What the server serves"): the export under <c>wwwroot/phone/</c>, its
/// page answered for <c>/phone</c> and every path under it that names no file, a missing file under it a 404 (never the
/// website's page or the phone page), no phone version at all (the Windows app ships none) a 404, and the manifest a home
/// screen reads. Each test runs on a temporary web root of its own.
/// </summary>
public sealed class PhoneWebTests : IDisposable
{
    private const string WebsiteMarker = "website-page";
    private const string PhoneMarker = "phone-page";
    private const string ManifestPath = "/phone/manifest.webmanifest";

    private readonly string _webRoot = Path.Combine(Path.GetTempPath(), "phone-web-" + Guid.NewGuid().ToString("N"));

    public PhoneWebTests()
    {
        Directory.CreateDirectory(Path.Combine(_webRoot, "assets"));
        File.WriteAllText(Path.Combine(_webRoot, "index.html"), $"<!DOCTYPE html><html><body>{WebsiteMarker}</body></html>");
    }

    public void Dispose()
    {
        try { Directory.Delete(_webRoot, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private void AddPhoneVersion()
    {
        Directory.CreateDirectory(Path.Combine(_webRoot, "phone", "_expo", "static", "js", "web"));
        File.WriteAllText(Path.Combine(_webRoot, "phone", "index.html"), $"<!DOCTYPE html><html><body>{PhoneMarker}</body></html>");
        File.WriteAllText(Path.Combine(_webRoot, "phone", "_expo", "static", "js", "web", "index-0123abcd.js"), "console.log(1);");
    }

    private TestHost Host(string? appName = null)
    {
        var host = new TestHost();
        host.Settings[WebHostDefaults.WebRootKey] = _webRoot;
        if (appName is not null) host.Settings["APP_NAME"] = appName;
        return host;
    }

    private async Task<(HttpStatusCode Status, string Body)> GetAsync(string path)
    {
        using var host = Host();
        using var client = host.CreateClient();
        using var response = await client.GetAsync(path);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("/phone/")]
    [InlineData("/phone/budget/x")]
    public async Task Every_path_under_the_phone_address_naming_no_file_answers_the_phone_page(string path)
    {
        AddPhoneVersion();
        var (status, body) = await GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains(PhoneMarker, body);
        Assert.DoesNotContain(WebsiteMarker, body);
    }

    [Fact]
    public async Task A_file_of_the_phone_version_is_served_as_itself()
    {
        AddPhoneVersion();
        var (status, body) = await GetAsync("/phone/_expo/static/js/web/index-0123abcd.js");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("console.log(1);", body);
    }

    [Theory]
    [InlineData("/phone/_expo/static/js/web/missing-abc.js")]
    [InlineData("/phone/assets/missing-abc.png")]
    [InlineData("/phone/missing.png")]
    public async Task A_missing_file_under_the_phone_address_is_not_found_and_never_a_page(string path)
    {
        AddPhoneVersion();
        var (status, body) = await GetAsync(path);
        Assert.Equal(HttpStatusCode.NotFound, status);
        Assert.DoesNotContain(PhoneMarker, body);
        Assert.DoesNotContain(WebsiteMarker, body);
    }

    [Theory]
    [InlineData("GET", true)]
    [InlineData("HEAD", true)]
    [InlineData("GET", false)]
    public async Task The_phone_address_without_its_slash_is_sent_on_to_it_and_never_answers_the_page(string method, bool withPhoneVersion)
    {
        // The page is served only inside the manifest's scope (/phone/), so a home screen never opens it outside it.
        if (withPhoneVersion) AddPhoneVersion();
        using var host = Host();
        using var client = host.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        using var response = await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), "/phone"));

        Assert.Equal(HttpStatusCode.Found, response.StatusCode);
        Assert.Equal("/phone/", response.Headers.Location?.OriginalString);
        Assert.DoesNotContain(PhoneMarker, await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("/phone/")]
    [InlineData("/phone/budget/x")]
    public async Task With_no_phone_version_in_the_web_root_the_phone_address_is_not_found_and_never_the_website(string path)
    {
        var (status, body) = await GetAsync(path);
        Assert.Equal(HttpStatusCode.NotFound, status);
        Assert.DoesNotContain(WebsiteMarker, body);
    }

    [Fact]
    public async Task The_website_still_answers_its_own_routes_beside_the_phone_version()
    {
        AddPhoneVersion();
        var (status, body) = await GetAsync("/budget");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains(WebsiteMarker, body);
    }

    [Fact]
    public async Task The_manifest_names_the_app_and_sends_a_home_screen_to_the_phone_version()
    {
        AddPhoneVersion();
        using var host = Host();
        using var client = host.CreateClient();
        using var response = await client.GetAsync(ManifestPath);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/manifest+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("no-cache", response.Headers.CacheControl?.ToString());
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = json.RootElement;
        Assert.Equal("Dosh", root.GetProperty("name").GetString());
        Assert.Equal("Dosh", root.GetProperty("short_name").GetString());
        Assert.Equal("/phone/", root.GetProperty("start_url").GetString());
        Assert.Equal("/phone/", root.GetProperty("scope").GetString());
        Assert.Equal("standalone", root.GetProperty("display").GetString());
        Assert.Equal("#14262d", root.GetProperty("background_color").GetString());
        Assert.Equal("#14262d", root.GetProperty("theme_color").GetString());
        var icons = root.GetProperty("icons").EnumerateArray()
            .Select(i => (i.GetProperty("src").GetString(), i.GetProperty("sizes").GetString(), i.GetProperty("type").GetString()))
            .ToList();
        Assert.Equal(
            [("/phone/icon-192.png", "192x192", "image/png"), ("/phone/icon-512.png", "512x512", "image/png")],
            icons);
    }

    [Fact]
    public async Task The_manifests_colours_are_the_phone_apps_own()
    {
        // The colours are copied from src/phone/app.json; a change there must reach the manifest too.
        using var app = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "src", "phone", "app.json")));
        var colour = app.RootElement.GetProperty("expo").GetProperty("backgroundColor").GetString();

        AddPhoneVersion();
        using var host = Host();
        using var client = host.CreateClient();
        using var json = JsonDocument.Parse(await client.GetStringAsync(ManifestPath));
        Assert.Equal(colour, json.RootElement.GetProperty("background_color").GetString());
        Assert.Equal(colour, json.RootElement.GetProperty("theme_color").GetString());
    }

    [Fact]
    public async Task A_manifest_file_in_the_web_root_never_replaces_the_manifest_the_server_writes()
    {
        AddPhoneVersion();
        File.WriteAllText(Path.Combine(_webRoot, "phone", "manifest.webmanifest"), "{\"name\":\"from-a-file\"}");
        using var host = Host();
        using var client = host.CreateClient();
        using var json = JsonDocument.Parse(await client.GetStringAsync(ManifestPath));
        Assert.Equal("Dosh", json.RootElement.GetProperty("name").GetString());
    }

    [Fact]
    public async Task The_manifests_name_follows_the_app_name_setting()
    {
        AddPhoneVersion();
        using var host = Host(appName: "Kitty Jar");
        using var client = host.CreateClient();
        using var json = JsonDocument.Parse(await client.GetStringAsync(ManifestPath));
        Assert.Equal("Kitty Jar", json.RootElement.GetProperty("name").GetString());
        Assert.Equal("Kitty Jar", json.RootElement.GetProperty("short_name").GetString());
    }

    [Fact]
    public async Task HEAD_on_the_manifest_answers_its_headers_with_no_body()
    {
        AddPhoneVersion();
        using var host = Host();
        using var client = host.CreateClient();
        using var response = await client.SendAsync(new HttpRequestMessage(HttpMethod.Head, ManifestPath));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/manifest+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("no-cache", response.Headers.CacheControl?.ToString());
        Assert.Empty(await response.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task With_no_phone_version_the_manifest_is_not_found_with_a_problem_body()
    {
        using var host = Host();
        using var client = host.CreateClient();
        using var response = await client.GetAsync(ManifestPath);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain(WebsiteMarker, body);
    }

    [Fact]
    public async Task With_no_phone_version_HEAD_on_the_manifest_is_not_found_with_no_body()
    {
        using var host = Host();
        using var client = host.CreateClient();
        using var response = await client.SendAsync(new HttpRequestMessage(HttpMethod.Head, ManifestPath));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Empty(await response.Content.ReadAsByteArrayAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_sign_in_config_says_whether_this_server_holds_a_phone_version(bool withPhoneVersion)
    {
        // The website moves a phone to /phone/ only where there is one: never on the Windows app, which ships none.
        if (withPhoneVersion) AddPhoneVersion();
        using var host = Host();
        using var client = host.CreateClient();
        using var json = JsonDocument.Parse(await client.GetStringAsync("/api/auth/config"));
        Assert.Equal(withPhoneVersion, json.RootElement.GetProperty("phoneVersion").GetBoolean());
    }

    [Fact]
    public async Task With_no_phone_version_GET_on_the_phone_address_is_the_routes_own_not_found_with_a_problem_body()
    {
        using var host = Host();
        using var client = host.CreateClient();
        using var response = await client.GetAsync("/phone/");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.DoesNotContain(WebsiteMarker, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task With_no_phone_version_HEAD_on_the_phone_address_is_not_found_with_no_body()
    {
        using var host = Host();
        using var client = host.CreateClient();
        using var response = await client.SendAsync(new HttpRequestMessage(HttpMethod.Head, "/phone/"));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync());
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Budgeting.sln"))) dir = dir.Parent;
        Assert.True(dir is not null, "Could not find the repository root from " + AppContext.BaseDirectory);
        return dir!.FullName;
    }
}
