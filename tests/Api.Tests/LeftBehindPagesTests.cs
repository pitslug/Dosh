using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Budgeting.Api.Auth;
using Budgeting.Api.Tests.Auth;
using Budgeting.Api.WebClient;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Budgeting.Api.Tests;

/// <summary>
/// The app's address may have been another program's before (docs/SPEC.md 4.34 "Pages left behind"): a request for a service
/// worker's script always gets the one that removes itself, and on the Windows app the page the tray opens, and a password
/// sign-in, empty the browser's cache for the address.
/// </summary>
public sealed class LeftBehindPagesTests : IDisposable
{
    private const string ClearCache = "\"cache\"";

    private readonly string _webRoot = Path.Combine(Path.GetTempPath(), "left-behind-" + Guid.NewGuid().ToString("N"));

    public LeftBehindPagesTests()
    {
        Directory.CreateDirectory(Path.Combine(_webRoot, "assets"));
        Directory.CreateDirectory(Path.Combine(_webRoot, "phone"));
        File.WriteAllText(Path.Combine(_webRoot, "index.html"), "<!DOCTYPE html><html><body>web client</body></html>");
        File.WriteAllText(Path.Combine(_webRoot, "assets", "index-B4x9Qz1a.js"), "console.log(1);");
        File.WriteAllText(Path.Combine(_webRoot, "phone", "index.html"), "<!DOCTYPE html><html><body>phone</body></html>");
    }

    public void Dispose()
    {
        try { Directory.Delete(_webRoot, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private TestHost Host(string kind = "server", bool useTestAuth = true)
    {
        var host = new TestHost { UseTestAuth = useTestAuth };
        host.Settings[WebHostDefaults.WebRootKey] = _webRoot;
        host.Settings["INSTALL_KIND"] = kind;
        return host;
    }

    private static string? One(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) || response.Content.Headers.TryGetValues(name, out values) ? string.Join(", ", values) : null;

    private static async Task<HttpResponseMessage> AskAsync(HttpClient client, string path, string? serviceWorker = "script", string method = "GET")
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (serviceWorker is not null) request.Headers.Add("Service-Worker", serviceWorker);
        return await client.SendAsync(request);
    }

    private static void AssertTheRemovingScriptsHeaders(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/javascript; charset=utf-8", One(response, "Content-Type"));
        Assert.Equal("no-store", One(response, "Cache-Control"));
        Assert.Equal(ClearCache, One(response, "Clear-Site-Data")); // naming storage would take the worker away before it had its pages load again
        Assert.Equal("/", One(response, "Service-Worker-Allowed")); // or a worker whose reach is wider than its folder is never replaced
        Assert.Equal(SecurityHeadersFeature.ContentSecurityPolicy, One(response, "Content-Security-Policy"));
        Assert.Equal("nosniff", One(response, "X-Content-Type-Options"));
        Assert.Equal("same-origin", One(response, "Referrer-Policy"));
        Assert.Equal("DENY", One(response, "X-Frame-Options"));
    }

    [Theory]
    [InlineData("server")]
    [InlineData("windows")]
    public async Task Any_path_asked_for_as_a_service_worker_is_the_script_that_removes_it(string kind)
    {
        using var host = Host(kind, useTestAuth: false); // nobody is signed in
        using var client = host.CreateClient();
        foreach (var path in new[] { "/", "/sw.js", "/index.html", "/assets/index-B4x9Qz1a.js", "/assets/gone-00000000.js", "/phone/", "/api/health", "/api/auth/me", "/api/no-such-thing", "/mcp", "/budget?x=1" })
        {
            using var response = await AskAsync(client, path);
            AssertTheRemovingScriptsHeaders(response);
            Assert.Equal(ServiceWorkerFeature.Script, await response.Content.ReadAsStringAsync());

            using var head = await AskAsync(client, path, method: "HEAD");
            AssertTheRemovingScriptsHeaders(head);
            Assert.Equal(ServiceWorkerFeature.Script.Length, head.Content.Headers.ContentLength);
            Assert.Equal("", await head.Content.ReadAsStringAsync());
        }
    }

    [Theory]
    [InlineData("server")]
    [InlineData("windows")]
    public async Task The_script_has_the_addresss_storage_emptied_and_never_its_cookies(string kind)
    {
        Assert.Contains("fetch('/', { headers: { 'Service-Worker': 'removed' } })", ServiceWorkerFeature.Script, StringComparison.Ordinal);
        using var host = Host(kind, useTestAuth: false);
        using var response = await AskAsync(host.CreateClient(), "/", "removed");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal("\"cache\", \"storage\"", One(response, "Clear-Site-Data"));
        Assert.Equal("no-store", One(response, "Cache-Control"));
        Assert.Equal(SecurityHeadersFeature.ContentSecurityPolicy, One(response, "Content-Security-Policy"));
    }

    /// <summary>A worker that is gone before its pages load again cannot meet them; the other way round could go on for ever.</summary>
    [Fact]
    public void The_script_takes_over_at_once_and_is_removed_before_its_pages_load_again()
    {
        var script = ServiceWorkerFeature.Script;
        int At(string text)
        {
            Assert.Single(Regex.Matches(script, Regex.Escape(text)));
            return script.IndexOf(text, StringComparison.Ordinal);
        }
        Assert.True(At("skipWaiting()") < At("await self.registration.unregister()"));
        Assert.True(At("await self.registration.unregister()") < At(".navigate("));
        Assert.True(At(".navigate(") < At("await empty()")); // emptying the storage may end the worker
        Assert.True(At("setTimeout(empty, 3000)") < At("'activate'")); // an old worker that does not let go is removed all the same
        Assert.DoesNotContain("'fetch'", script, StringComparison.Ordinal); // it never answers a page
        Assert.All(script, c => Assert.True(char.IsAscii(c)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("scripts")]
    public async Task A_request_that_is_not_for_a_service_worker_is_untouched(string? header)
    {
        using var host = Host();
        using var client = host.CreateClient();
        using var page = await AskAsync(client, "/", header);
        using var file = await AskAsync(client, "/assets/index-B4x9Qz1a.js", header);

        Assert.Contains("web client", await page.Content.ReadAsStringAsync());
        Assert.Equal("console.log(1);", await file.Content.ReadAsStringAsync());
        foreach (var response in new[] { page, file })
        {
            Assert.Null(One(response, "Clear-Site-Data"));
            Assert.Null(One(response, "Service-Worker-Allowed"));
        }
    }

    /// <summary>A browser only ever gets a worker's script, and a write answered with one would seem to have been made.</summary>
    [Theory]
    [InlineData("POST", "script")]
    [InlineData("DELETE", "script")]
    [InlineData("POST", "removed")]
    public async Task A_write_with_the_header_is_judged_as_any_other(string method, string header)
    {
        using var host = Host();
        using var client = host.CreateClient();
        using var response = await AskAsync(client, "/api/no-such-thing", header, method);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Null(One(response, "Clear-Site-Data"));
    }

    [Theory]
    [InlineData("windows", "/?opened=0123456789abcdef", ClearCache)]
    [InlineData("windows", "/?opened=", ClearCache)]
    [InlineData("windows", "/", null)]
    [InlineData("windows", "/?other=1", null)]
    [InlineData("windows", "/api/health?opened=1", null)]
    [InlineData("server", "/?opened=0123456789abcdef", null)]
    public async Task Only_the_page_the_tray_opens_empties_the_cache(string kind, string address, string? expected)
    {
        using var host = Host(kind);
        using var response = await host.CreateClient().GetAsync(address);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(expected, One(response, "Clear-Site-Data"));
        if (expected is not null) Assert.Contains("web client", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("windows", ClearCache)]
    [InlineData("server", null)]
    public async Task A_password_sign_in_empties_the_cache_on_the_Windows_app_once_it_succeeds(string kind, string? expected)
    {
        await using var app = AuthApp.Start(settings: ("INSTALL_KIND", kind));
        await AuthTestKit.SetUpAdminAsync(app.Client());
        var client = app.Client();

        using var wrong = await client.PostAsJsonAsync("/api/auth/login", new { username = AuthTestKit.AdminUsername, password = "not-the-password-1" });
        using var right = await client.PostAsJsonAsync("/api/auth/login", new { username = AuthTestKit.AdminUsername, password = AuthTestKit.AdminPassword });

        Assert.Equal((HttpStatusCode.Unauthorized, HttpStatusCode.NoContent), (wrong.StatusCode, right.StatusCode));
        Assert.Null(One(wrong, "Clear-Site-Data"));
        Assert.Equal(expected, One(right, "Clear-Site-Data"));
    }

    /// <summary>
    /// A worker's script may be asked for through the browser's cache, where another program's copy could still be. A page kept
    /// open never opens the tray's address, so each session's first signed-in answer after a start empties the cache too.
    /// </summary>
    [Fact]
    public async Task Each_sessions_first_signed_in_answer_after_a_start_empties_the_cache_on_the_Windows_app()
    {
        await using var app = AuthApp.Start(settings: ("INSTALL_KIND", "windows"));
        await AuthTestKit.SetUpAdminAsync(app.Client());
        var cookies = await SessionKit.SignedInBeforeStartAsync(app, 2);

        using var refused = await app.Client().GetAsync("/api/auth/me");
        using var page = await SessionKit.Get(app, cookies[0], "/");
        using var first = await SessionKit.Get(app, cookies[0]);
        using var second = await SessionKit.Get(app, cookies[0]);
        using var other = await SessionKit.Get(app, cookies[1]);

        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK), (first.StatusCode, second.StatusCode, other.StatusCode));
        Assert.Equal(new[] { null, null, ClearCache, null, ClearCache }, new[] { refused, page, first, second, other }.Select(r => One(r, "Clear-Site-Data")));
    }

    /// <summary>A cookie whose session is gone, or was ended for everyone, is refused as one that never was, and keeps no session noted.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_cookie_that_is_refused_empties_nothing_on_the_Windows_app(bool rowGone)
    {
        await using var app = AuthApp.Start(settings: ("INSTALL_KIND", "windows"));
        await AuthTestKit.SetUpAdminAsync(app.Client());
        var cookie = (await SessionKit.SignedInBeforeStartAsync(app, 1))[0];
        await app.Db(async db =>
        {
            if (rowGone) db.RemoveRange(await db.Set<Session>().ToListAsync());
            else (await db.Set<User>().SingleAsync()).EndAllSessions();
            return await db.SaveChangesAsync();
        });

        using var refused = await SessionKit.Get(app, cookie);

        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Null(One(refused, "Clear-Site-Data"));
    }

    /// <summary>An error is written in place of the answer begun, whose headers are cleared first.</summary>
    [Fact]
    public async Task A_first_answer_that_is_an_error_empties_it_too()
    {
        await using var app = AuthApp.Start(settings: ("INSTALL_KIND", "windows"));
        var list = new BrokenBudgetList();
        app.Host.Interceptors.Add(list);
        await AuthTestKit.SetUpAdminAsync(app.Client());
        var cookie = (await SessionKit.SignedInBeforeStartAsync(app, 1))[0];
        list.Broken = true;
        using var broken = await SessionKit.Get(app, cookie, "/api/budgets");
        using var next = await SessionKit.Get(app, cookie);

        Assert.Equal((HttpStatusCode.InternalServerError, HttpStatusCode.OK), (broken.StatusCode, next.StatusCode));
        Assert.Equal((ClearCache, null), (One(broken, "Clear-Site-Data"), One(next, "Clear-Site-Data")));
    }

    private sealed class BrokenBudgetList : DbCommandInterceptor
    {
        public bool Broken { get; set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default) =>
            Broken && command.CommandText.Contains("FROM \"Budgets\"", StringComparison.Ordinal)
                ? throw new InvalidOperationException("The test breaks this read.")
                : ValueTask.FromResult(result);
    }

    [Fact]
    public async Task On_a_server_a_signed_in_answer_never_empties_the_cache()
    {
        await using var app = AuthApp.Start(settings: ("INSTALL_KIND", "server"));
        await AuthTestKit.SetUpAdminAsync(app.Client());
        using var answer = await SessionKit.Get(app, (await SessionKit.SignedInBeforeStartAsync(app, 1))[0]);

        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.Null(One(answer, "Clear-Site-Data"));
    }

    /// <summary>The sign-in's own answer has just emptied it.</summary>
    [Fact]
    public async Task After_a_password_sign_in_the_next_answer_does_not_empty_it_again()
    {
        await using var app = AuthApp.Start(settings: ("INSTALL_KIND", "windows"));
        await AuthTestKit.SetUpAdminAsync(app.Client());
        var client = app.Client();
        using var signIn = await client.PostAsJsonAsync("/api/auth/login", new { username = AuthTestKit.AdminUsername, password = AuthTestKit.AdminPassword });
        using var next = await client.GetAsync("/api/auth/me");

        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.OK), (signIn.StatusCode, next.StatusCode));
        Assert.Equal((ClearCache, null), (One(signIn, "Clear-Site-Data"), One(next, "Clear-Site-Data")));
    }

    private static IEnumerable<string> Sources(string folder) =>
        from file in Directory.EnumerateFiles(Path.Combine(BankFeed.BankFeedApp.RepoRoot(), "src", folder), "*", new EnumerationOptions { RecurseSubdirectories = true })
        let parts = Path.GetRelativePath(BankFeed.BankFeedApp.RepoRoot(), file).Split(Path.DirectorySeparatorChar)
        where !parts.Any(p => p is "node_modules" or "dist" or "dist-web" or "android" or ".expo" or "bin" or "obj" or "wwwroot")
        where Path.GetExtension(file) is ".ts" or ".tsx" or ".js" or ".jsx" or ".mjs" or ".html" or ".json" or ".cs"
        select file;

    /// <summary>A worker of the app's own would be removed at every start, and would hide one that is not.</summary>
    [Fact]
    public void Nothing_in_the_website_or_the_phone_version_registers_a_service_worker()
    {
        var files = Sources("web").Concat(Sources("phone")).ToList();
        foreach (var known in new[] { "main.tsx", "index.html", "App.tsx", "package.json" }) Assert.Contains(files, f => Path.GetFileName(f) == known);
        foreach (var file in files)
            Assert.False(Regex.IsMatch(File.ReadAllText(file), "serviceWorker|service-worker|workbox|vite-plugin-pwa", RegexOptions.IgnoreCase), file + " names a service worker.");
    }

    /// <summary>Cookies are shared by every port of an address, so clearing them would sign the person out of other programs.</summary>
    [Fact]
    public void Clear_Site_Data_is_named_in_one_file_and_never_with_cookies()
    {
        var file = Assert.Single(Sources("Api"), f => File.ReadAllText(f).Contains("Clear-Site-Data\"", StringComparison.Ordinal));
        Assert.Equal("ServiceWorkerFeature.cs", Path.GetFileName(file));
        Assert.DoesNotContain("\\\"cookies", File.ReadAllText(file), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\\\"*", File.ReadAllText(file), StringComparison.Ordinal);
    }
}
