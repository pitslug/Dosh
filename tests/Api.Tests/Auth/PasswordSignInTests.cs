using System.Net;
using System.Net.Http.Json;
using Budgeting.Api.Auth;
using static Budgeting.Api.Tests.Auth.AuthTestKit;

namespace Budgeting.Api.Tests.Auth;

public class PasswordSignInTests
{
    [Fact]
    public async Task The_right_password_signs_in()
    {
        await using var host = NewHost();
        await SetUpAdminAsync(NewClient(host));

        var client = NewClient(host);
        var response = await Login(client, AdminUsername, AdminPassword);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/auth/me")).StatusCode);
    }

    [Fact]
    public async Task Usernames_are_matched_ignoring_case()
    {
        await using var host = NewHost();
        await SetUpAdminAsync(NewClient(host));
        var response = await Login(NewClient(host), AdminUsername.ToUpperInvariant(), AdminPassword);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Fact]
    public async Task A_wrong_password_and_an_unknown_username_get_identical_responses()
    {
        await using var host = NewHost();
        await SetUpAdminAsync(NewClient(host));

        var wrongPassword = await Login(NewClient(host), AdminUsername, "not-the-password");
        var unknownUser = await Login(NewClient(host), "nobody.here", "not-the-password");

        Assert.Equal(HttpStatusCode.Unauthorized, wrongPassword.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, unknownUser.StatusCode);
        Assert.Equal(await WithoutTraceId(wrongPassword), await WithoutTraceId(unknownUser));
        Assert.False(wrongPassword.Headers.Contains("Set-Cookie"));
    }

    /// <summary>The problem body minus its per-request trace id, which differs on every response.</summary>
    private static async Task<string> WithoutTraceId(HttpResponseMessage response)
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
        node.Remove("traceId");
        return node.ToJsonString();
    }

    [Fact]
    public async Task The_failure_response_contains_none_of_the_submitted_values()
    {
        await using var host = NewHost();
        await SetUpAdminAsync(NewClient(host));

        var response = await Login(NewClient(host), AdminUsername, "Submitted-Secret-Value");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Contains(AuthEndpoints.LoginFailedDetail, body);
        Assert.DoesNotContain(AdminUsername, body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Submitted-Secret-Value", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(AdminPassword, body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("argon2", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_disabled_user_cannot_sign_in_and_gets_the_same_failure()
    {
        await using var host = NewHost();
        var admin = NewClient(host);
        await SetUpAdminAsync(admin);
        var id = await CreateUserAsync(admin, "member.one", "member-password-1");
        await PatchJson(admin, $"/api/users/{id}", new { isDisabled = true });

        var response = await Login(NewClient(host), "member.one", "member-password-1");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains(AuthEndpoints.LoginFailedDetail, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Repeated_failures_for_one_username_are_rate_limited_even_for_the_right_password()
    {
        await using var host = NewHost();
        await SetUpAdminAsync(NewClient(host));
        var client = NewClient(host);

        for (var i = 0; i < LoginThrottle.MaxFailuresPerUsername; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await Login(client, AdminUsername, "wrong-password-" + i)).StatusCode);

        var blocked = await Login(client, AdminUsername, AdminPassword);
        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
    }

    [Fact]
    public async Task Repeated_failures_from_one_address_are_rate_limited_across_usernames()
    {
        await using var host = NewHost();
        await SetUpAdminAsync(NewClient(host));
        var client = NewClient(host);

        for (var i = 0; i < LoginThrottle.MaxFailuresPerAddress; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await Login(client, $"guess{i}", "wrong-password")).StatusCode);

        var blocked = await Login(client, AdminUsername, AdminPassword);
        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
    }

    [Fact]
    public async Task Password_sign_in_is_refused_when_turned_off()
    {
        await using var host = NewHost(("AUTH_PASSWORD_ENABLED", "false"));
        var response = await Login(NewClient(host), "anyone", "any-password-at-all");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task The_app_starts_and_password_sign_in_works_with_no_oidc_settings()
    {
        await using var host = NewHost();
        var client = NewClient(host);
        await SetUpAdminAsync(client);
        var config = await client.GetFromJsonAsync<AuthEndpoints.ConfigResponse>("/api/auth/config");
        Assert.False(config!.OidcEnabled);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/auth/oidc/start")).StatusCode);
    }
}
