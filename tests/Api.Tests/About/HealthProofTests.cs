using System.Net;

namespace Budgeting.Api.Tests.About;

/// <summary>
/// The Windows app's health proof (docs/SPEC.md 4.34 "Starting and stopping"): <c>/api/health</c> echoes the tray's
/// <c>HEALTH_PROOF</c> in <c>X-Health-Proof</c> only on the Windows app and only for a value of the tray's shape, so the tray
/// can tell its own server from another program holding the port. A server never sends it.
/// </summary>
public class HealthProofTests
{
    private const string Proof = "0123456789abcdef0123456789abcdef";

    private static async Task<HttpResponseMessage> HealthAsync(params (string Key, string Value)[] settings)
    {
        await using var host = new TestHost { UseTestAuth = false };
        foreach (var (key, value) in settings) host.Settings[key] = value;
        return await host.CreateClient().GetAsync("/api/health");
    }

    private static string[]? ProofOf(HttpResponseMessage answer) =>
        answer.Headers.TryGetValues("X-Health-Proof", out var values) ? values.ToArray() : null;

    [Fact]
    public async Task The_windows_app_echoes_the_trays_proof()
    {
        var answer = await HealthAsync(("INSTALL_KIND", "windows"), ("HEALTH_PROOF", Proof));

        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.Equal(new[] { Proof }, ProofOf(answer));
    }

    [Fact]
    public async Task With_no_proof_set_nothing_is_echoed()
    {
        var answer = await HealthAsync(("INSTALL_KIND", "windows"));

        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.Null(ProofOf(answer));
    }

    [Fact]
    public async Task A_server_never_echoes_one_even_when_it_is_set()
    {
        var answer = await HealthAsync(("HEALTH_PROOF", Proof));

        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.Null(ProofOf(answer));
    }

    [Theory]
    [InlineData("0123456789ABCDEF0123456789ABCDEF")]
    [InlineData("0123456789abcdef")]
    [InlineData("0123456789abcdef0123456789abcdef0")]
    [InlineData("0123456789abcdef0123456789abcdeg")]
    public async Task A_value_not_of_the_trays_shape_is_never_echoed(string value)
    {
        var answer = await HealthAsync(("INSTALL_KIND", "windows"), ("HEALTH_PROOF", value));

        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.Null(ProofOf(answer));
    }
}
