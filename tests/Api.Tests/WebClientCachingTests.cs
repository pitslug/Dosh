using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;

namespace Budgeting.Api.Tests;

/// <summary>
/// The web client's files and caching (docs/SPEC.md 7, owner 18 December 2026). The page and every file without a build
/// hash in its name are checked with the server on every load, so after an update a browser fetches the new client
/// instead of guessing that its copy is still fresh; the hashed files Vite writes under <c>/assets/</c> never change, so
/// they are kept for a year.
/// </summary>
public sealed class WebClientCachingTests : IDisposable
{
    private const string Revalidate = "no-cache";
    private const string KeepForever = "public, max-age=31536000, immutable";

    private readonly string _webRoot = Path.Combine(Path.GetTempPath(), "webclient-cache-" + Guid.NewGuid().ToString("N"));

    public WebClientCachingTests()
    {
        Directory.CreateDirectory(Path.Combine(_webRoot, "assets"));
        File.WriteAllText(Path.Combine(_webRoot, "index.html"), "<!DOCTYPE html><html><body>web client</body></html>");
        File.WriteAllText(Path.Combine(_webRoot, "favicon.svg"), "<svg xmlns=\"http://www.w3.org/2000/svg\"/>");
        File.WriteAllText(Path.Combine(_webRoot, "assets", "index-B4x9Qz1a.js"), "console.log(1);");
        // The phone version on the web (docs/SPEC.md 4.44): Expo names every file under _expo/ and assets/ by its content.
        Directory.CreateDirectory(Path.Combine(_webRoot, "phone", "_expo", "static", "js", "web"));
        Directory.CreateDirectory(Path.Combine(_webRoot, "phone", "assets"));
        File.WriteAllText(Path.Combine(_webRoot, "phone", "index.html"), "<!DOCTYPE html><html><body>phone</body></html>");
        File.WriteAllText(Path.Combine(_webRoot, "phone", "icon-192.png"), "png");
        File.WriteAllText(Path.Combine(_webRoot, "phone", "_expo", "static", "js", "web", "index-0123abcd.js"), "console.log(2);");
        File.WriteAllText(Path.Combine(_webRoot, "phone", "assets", "font.0123abcd.ttf"), "font");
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

    private async Task<string?> CacheControlAsync(string path)
    {
        using var host = Host();
        using var client = host.CreateClient();
        using var response = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return response.Headers.CacheControl?.ToString();
    }

    [Fact]
    public async Task The_page_at_the_root_is_checked_with_the_server_on_every_load()
    {
        Assert.Equal(Revalidate, await CacheControlAsync("/"));
    }

    [Fact]
    public async Task The_page_asked_for_by_name_is_checked_with_the_server_on_every_load()
    {
        Assert.Equal(Revalidate, await CacheControlAsync("/index.html"));
    }

    [Fact]
    public async Task The_page_a_client_route_falls_back_to_is_checked_with_the_server_on_every_load()
    {
        Assert.Equal(Revalidate, await CacheControlAsync("/settings"));
    }

    [Fact]
    public async Task The_page_a_route_under_assets_falls_back_to_is_still_checked_on_every_load()
    {
        // The fallback rewrites the path to the page before the header is chosen, so a client route that happens to
        // start with /assets is the page, not a hashed file.
        Assert.Equal(Revalidate, await CacheControlAsync("/assets/whatever"));
    }

    [Fact]
    public async Task A_file_without_a_build_hash_is_checked_with_the_server_on_every_load()
    {
        Assert.Equal(Revalidate, await CacheControlAsync("/favicon.svg"));
    }

    [Fact]
    public async Task A_hashed_build_file_is_kept_for_a_year()
    {
        Assert.Equal(KeepForever, await CacheControlAsync("/assets/index-B4x9Qz1a.js"));
    }

    [Theory]
    [InlineData("/phone/")]
    [InlineData("/phone/budget/x")]
    [InlineData("/phone/index.html")]
    public async Task The_phone_page_is_checked_with_the_server_on_every_load(string path)
    {
        Assert.Equal(Revalidate, await CacheControlAsync(path));
    }

    [Theory]
    [InlineData("/phone/_expo/whatever")]
    [InlineData("/phone/assets/whatever")]
    public async Task The_phone_page_a_route_under_its_hashed_folders_falls_back_to_is_still_checked_on_every_load(string path)
    {
        Assert.Equal(Revalidate, await CacheControlAsync(path));
    }

    [Fact]
    public async Task A_phone_file_without_a_build_hash_is_checked_with_the_server_on_every_load()
    {
        Assert.Equal(Revalidate, await CacheControlAsync("/phone/icon-192.png"));
    }

    [Theory]
    [InlineData("/phone/_expo/static/js/web/index-0123abcd.js")]
    [InlineData("/phone/assets/font.0123abcd.ttf")]
    public async Task A_hashed_phone_build_file_is_kept_for_a_year(string path)
    {
        Assert.Equal(KeepForever, await CacheControlAsync(path));
    }

    [Theory]
    [InlineData("src/web/public/assets")]
    [InlineData("src/phone/public/_expo")]
    [InlineData("src/phone/public/assets")]
    public void Every_file_the_build_copies_into_a_folder_kept_for_a_year_is_named_by_its_content(string folder)
    {
        // Files under public/ are copied into the build as they are, into folders kept for a year (/assets/,
        // /phone/_expo/, /phone/assets/): one without a content hash in its name would never be fetched again after a change.
        var dir = Path.Combine(new[] { RepoRoot() }.Concat(folder.Split('/')).ToArray());
        if (!Directory.Exists(dir)) return;
        var hash = new Regex("[0-9a-fA-F]{16,}");
        foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            Assert.True(hash.IsMatch(Path.GetFileName(file)),
                $"{Path.GetRelativePath(RepoRoot(), file)} has no content hash in its name, but its folder is kept for a year.");
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Budgeting.sln"))) dir = dir.Parent;
        Assert.True(dir is not null, "Could not find the repository root from " + AppContext.BaseDirectory);
        return dir!.FullName;
    }

    [Fact]
    public async Task A_page_the_browser_already_has_is_answered_not_modified_and_still_checked_next_time()
    {
        using var host = Host();
        using var client = host.CreateClient();
        using var first = await client.GetAsync("/");
        using var again = new HttpRequestMessage(HttpMethod.Get, "/");
        again.Headers.IfNoneMatch.Add(first.Headers.ETag!);
        using var response = await client.SendAsync(again);

        Assert.Equal(HttpStatusCode.NotModified, response.StatusCode);
        Assert.Equal(Revalidate, response.Headers.CacheControl?.ToString());
    }
}
