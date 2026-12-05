using System.Net;
using System.Reflection;
using System.Reflection.Emit;
using Budgeting.Api.About;
using System.Text.Json;
using Budgeting.Api.Tests.Logging;

namespace Budgeting.Api.Tests.About;

/// <summary>
/// The running version (docs/SPEC.md 4.16): baked into the image at build time (<c>APP_VERSION</c>), read at start-up and
/// served to signed-in people for the side panel. The read says the version and nothing else.
/// </summary>
public class VersionTests(TestHost host) : IClassFixture<TestHost>
{
    /// <summary>What a build that was given no version reports: a local build, or the test build here.</summary>
    private const string Unversioned = "0.0.0-dev";

    [Fact]
    public async Task A_signed_in_person_reads_the_version_and_nothing_else()
    {
        var response = await host.CreateClient().GetAsync("/api/version");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        var property = Assert.Single(body.EnumerateObject());
        Assert.Equal("version", property.Name);
        Assert.Equal(Unversioned, property.Value.GetString());
    }

    [Fact]
    public async Task The_version_read_is_the_assemblys_informational_version_the_build_was_given()
    {
        var built = typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;

        var body = JsonDocument.Parse(await host.CreateClient().GetStringAsync("/api/version")).RootElement;

        Assert.Equal(built, body.GetProperty("version").GetString());
    }

    [Fact]
    public void The_version_is_read_from_the_assemblys_informational_version_attribute()
    {
        var built = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("VersionedForTest"), AssemblyBuilderAccess.Run);
        built.SetCustomAttribute(new CustomAttributeBuilder(
            typeof(AssemblyInformationalVersionAttribute).GetConstructor([typeof(string)])!, ["1.2.4-dev.3+abc1234"]));

        Assert.Equal("1.2.4-dev.3+abc1234", AppVersion.From(built));
    }

    [Fact]
    public void An_assembly_given_no_version_reads_as_unversioned()
    {
        var bare = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("UnversionedForTest"), AssemblyBuilderAccess.Run);
        var blank = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("BlankVersionForTest"), AssemblyBuilderAccess.Run);
        blank.SetCustomAttribute(new CustomAttributeBuilder(
            typeof(AssemblyInformationalVersionAttribute).GetConstructor([typeof(string)])!, [""]));

        Assert.Equal(Unversioned, AppVersion.From(bare));
        Assert.Equal(Unversioned, AppVersion.From(blank));
    }

    [Fact]
    public async Task Someone_not_signed_in_cannot_read_the_version()
    {
        await using var anonymous = new TestHost { UseTestAuth = false };

        var response = await anonymous.CreateClient().GetAsync("/api/version");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task The_start_up_line_and_the_read_say_the_same_version()
    {
        using var app = new LoggedApp();
        var client = app.Client();

        var body = JsonDocument.Parse(await client.GetStringAsync("/api/version")).RootElement;

        var started = Assert.Single(app.Logs.Where("Started"));
        Assert.Equal(body.GetProperty("version").GetString(), (string?)started["Version"]);
    }
}
