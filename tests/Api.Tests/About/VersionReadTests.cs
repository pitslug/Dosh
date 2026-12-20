using System.Net;
using System.Text;
using System.Text.Json;
using Budgeting.Api.About;
using Microsoft.Extensions.DependencyInjection;

namespace Budgeting.Api.Tests.About;

/// <summary>
/// The version read with the newest release (docs/SPEC.md 4.36): <c>{ version, latest, releaseUrl, installKind }</c>.
/// On a server <c>latest</c> comes from what the release check holds; on Windows from <c>update.json</c> in the data
/// directory, read on each request. Each host runs as <c>1.0.0</c> (<see cref="FixedVersion"/>). All values are invented.
/// </summary>
public sealed class VersionReadTests : IDisposable
{
    private readonly string _dataDir = Path.Combine(Path.GetTempPath(), "version-read-" + Guid.NewGuid().ToString("N"));

    public VersionReadTests() => Directory.CreateDirectory(_dataDir);

    public void Dispose()
    {
        try { Directory.Delete(_dataDir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private TestHost Host(string kind, bool testAuth = true)
    {
        var host = new TestHost { UseTestAuth = testAuth, Running = new FixedVersion("1.0.0") };
        host.Settings["INSTALL_KIND"] = kind;
        host.Settings["UPDATE_REPOSITORY"] = "example/app";
        host.Settings["DATA_DIR"] = _dataDir;
        return host;
    }

    private static async Task<JsonElement> ReadAsync(TestHost host)
    {
        var response = await host.CreateClient().GetAsync("/api/version");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
    }

    private static string? Text(JsonElement body, string name) =>
        body.GetProperty(name).ValueKind == JsonValueKind.Null ? null : body.GetProperty(name).GetString();

    private void WriteUpdateFile(string text) => File.WriteAllText(Path.Combine(_dataDir, "update.json"), text, new UTF8Encoding(false));

    [Fact]
    public async Task On_a_server_with_nothing_held_latest_is_null_and_the_read_has_its_four_fields()
    {
        await using var host = Host("server");

        var body = await ReadAsync(host);

        Assert.Equal(new[] { "version", "latest", "releaseUrl", "installKind", "canInstall", "canCheck", "lastCheck", "oldestApp" }, body.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal("1.0.0", Text(body, "version"));
        Assert.Null(Text(body, "latest"));
        Assert.Null(Text(body, "releaseUrl"));
        Assert.Equal("server", Text(body, "installKind"));
        Assert.Equal(AppVersion.OldestPhoneApp, Text(body, "oldestApp"));
        Assert.True(ReleaseVersions.IsRelease(AppVersion.OldestPhoneApp)); // a plain X.Y.Z, the only shape the app judges
    }

    [Fact]
    public async Task On_a_server_a_newer_release_held_is_latest_with_its_address()
    {
        await using var host = Host("server");
        _ = host.CreateClient();
        host.Services.GetRequiredService<LatestRelease>().Set("1.0.1", "https://github.com/example/app/releases/tag/v1.0.1");

        var body = await ReadAsync(host);

        Assert.Equal("1.0.1", Text(body, "latest"));
        Assert.Equal("https://github.com/example/app/releases/tag/v1.0.1", Text(body, "releaseUrl"));
    }

    [Theory]
    [InlineData("1.0.0")]
    [InlineData("0.9.9")]
    public async Task On_a_server_a_release_not_above_the_running_one_is_no_update(string held)
    {
        await using var host = Host("server");
        _ = host.CreateClient();
        host.Services.GetRequiredService<LatestRelease>().Set(held, "https://github.com/example/app/releases/tag/v" + held);

        var body = await ReadAsync(host);

        Assert.Null(Text(body, "latest"));
        Assert.Null(Text(body, "releaseUrl"));
    }

    [Fact]
    public async Task On_windows_a_release_in_the_update_file_is_latest_with_its_tag_address()
    {
        await using var host = Host("windows");
        WriteUpdateFile("{\"version\":\"1.0.1\"}");

        var body = await ReadAsync(host);

        Assert.Equal("windows", Text(body, "installKind"));
        Assert.Equal("1.0.1", Text(body, "latest"));
        Assert.Equal("https://github.com/example/app/releases/tag/v1.0.1", Text(body, "releaseUrl"));
    }

    [Fact]
    public async Task On_windows_a_test_version_in_the_update_file_has_no_address()
    {
        await using var host = Host("windows");
        WriteUpdateFile("{\"version\":\"1.0.1-test.3\"}");

        var body = await ReadAsync(host);

        Assert.Equal("1.0.1-test.3", Text(body, "latest"));
        Assert.Null(Text(body, "releaseUrl"));
    }

    [Fact]
    public async Task On_windows_the_file_is_read_on_each_request()
    {
        await using var host = Host("windows");
        Assert.Null(Text(await ReadAsync(host), "latest"));

        WriteUpdateFile("{\"version\":\"1.0.2\"}");

        Assert.Equal("1.0.2", Text(await ReadAsync(host), "latest"));
    }

    public static TheoryData<string> BadFiles => new()
    {
        "{\"version\":\"1.0.1\"" + new string(' ', 2048) + "}",
        "{\"version\":\"1.0.1\"",
        "{\"version\":5}",
        "{\"version\":\"v1.0.1\"}",
        "{\"version\":\"1.0.1-dev.2+abc\"}",
        "{\"version\":\"1.0.1\\ud800\"}",
        "[\"1.0.1\"]",
        "",
    };

    [Theory]
    [MemberData(nameof(BadFiles))]
    public async Task On_windows_an_update_file_of_any_other_shape_is_no_update(string text)
    {
        await using var host = Host("windows");
        WriteUpdateFile(text);

        var body = await ReadAsync(host);

        Assert.Null(Text(body, "latest"));
        Assert.Null(Text(body, "releaseUrl"));
    }

    [Fact]
    public async Task On_windows_a_file_starting_with_a_byte_order_mark_is_read()
    {
        await using var host = Host("windows");
        File.WriteAllText(Path.Combine(_dataDir, "update.json"), "{\"version\":\"1.0.1\"}", new UTF8Encoding(true));

        Assert.Equal("1.0.1", Text(await ReadAsync(host), "latest"));
    }

    [Fact]
    public async Task On_windows_a_file_held_open_by_another_with_no_sharing_is_no_update()
    {
        await using var host = Host("windows");
        WriteUpdateFile("{\"version\":\"1.0.1\"}");
        using var held = new FileStream(Path.Combine(_dataDir, "update.json"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var body = await ReadAsync(host);

        Assert.Null(Text(body, "latest"));
    }

    [Fact]
    public async Task On_windows_a_file_of_exactly_1_KiB_is_read()
    {
        await using var host = Host("windows");
        var text = "{\"version\":\"1.0.1\"}";
        WriteUpdateFile(text.Insert(1, new string(' ', UpdateFile.MaxBytes - text.Length)));

        Assert.Equal("1.0.1", Text(await ReadAsync(host), "latest"));
    }

    [Fact]
    public async Task On_windows_what_the_release_check_holds_is_never_read()
    {
        await using var host = Host("windows");
        _ = host.CreateClient();
        host.Services.GetRequiredService<LatestRelease>().Set("1.0.1", "https://github.com/example/app/releases/tag/v1.0.1");

        Assert.Null(Text(await ReadAsync(host), "latest"));
    }

    [Fact]
    public async Task Someone_not_signed_in_still_cannot_read_it()
    {
        await using var host = Host("server", testAuth: false);

        var response = await host.CreateClient().GetAsync("/api/version");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}
