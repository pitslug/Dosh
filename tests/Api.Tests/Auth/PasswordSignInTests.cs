using System.Net;
using System.Net.Http.Json;
using Budgeting.Api.Auth;
using Microsoft.Extensions.DependencyInjection;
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
    public async Task An_empty_or_missing_password_gets_the_wrong_password_answer_and_counts_against_the_throttle()
    {
        await using var host = NewHost();
        await SetUpAdminAsync(NewClient(host));
        var client = NewClient(host);

        // The wrong-password answer, from a name that counts against nobody this test then signs in as.
        var wrong = await Login(NewClient(host), "nobody.here", "not-the-password");
        var answers = new List<HttpResponseMessage>
        {
            await PostJson(NewClient(host), "/api/auth/login", new { }),
            await PostJson(client, "/api/auth/login", new { username = AdminUsername }),
        };
        // Every attempt but the first is this person's at this address: the empty body names no one.
        answers.Add(await Login(client, AdminUsername, ""));
        for (var i = answers.Count - 1; i < LoginThrottle.MaxFailuresPerUsernameAndAddress; i++) answers.Add(await Login(client, AdminUsername, ""));
        var limited = await Login(client, AdminUsername, AdminPassword);

        foreach (var answer in answers)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, answer.StatusCode);
            Assert.Equal(await WithoutTraceId(wrong), await WithoutTraceId(answer));
        }
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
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

    [Fact]
    public async Task A_username_too_long_for_any_account_gets_the_wrong_password_answer_costs_no_hash_and_counts_against_the_address()
    {
        await using var host = NewHost();
        await SetUpAdminAsync(NewClient(host));
        var client = NewClient(host);
        var gate = host.Services.GetRequiredService<PasswordHashingGate>();
        var before = gate.Admitted;
        var wrongPassword = await Login(NewClient(host), AdminUsername, "not-the-password");

        for (var i = 0; i < LoginThrottle.MaxFailuresPerAddress - 1; i++)
        {
            var response = await Login(client, new string('a', UsernameRules.MaxLength + 1 + i), "not-the-password");
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal(await WithoutTraceId(wrongPassword), await WithoutTraceId(response));
        }

        Assert.Equal(before + 1, gate.Admitted); // only the wrong password's own check
        Assert.Equal(HttpStatusCode.TooManyRequests, (await Login(client, AdminUsername, AdminPassword)).StatusCode);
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
        var id = await CreateUserAsync(admin, "member.one", "member-likes-limes-1");
        await PatchJson(admin, $"/api/users/{id}", new { isDisabled = true });

        var response = await Login(NewClient(host), "member.one", "member-likes-limes-1");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains(AuthEndpoints.LoginFailedDetail, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Repeated_failures_for_one_username_from_one_address_are_rate_limited_even_for_the_right_password()
    {
        await using var host = NewHost();
        await SetUpAdminAsync(NewClient(host));
        var client = NewClient(host);

        for (var i = 0; i < LoginThrottle.MaxFailuresPerUsernameAndAddress; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await Login(client, AdminUsername, "wrong-password-" + i)).StatusCode);

        var blocked = await Login(client, AdminUsername, AdminPassword);
        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
    }

    [Fact]
    public async Task Case_and_surrounding_whitespace_variants_of_a_username_share_one_limit()
    {
        await using var host = NewHost();
        await SetUpAdminAsync(NewClient(host));
        var client = NewClient(host);
        string[] variants = ["ADMIN.ONE", " admin.one", "Admin.One  ", "\tadmin.ONE", "admin.one"];
        Assert.Equal(LoginThrottle.MaxFailuresPerUsernameAndAddress, variants.Length);

        foreach (var variant in variants)
            Assert.Equal(HttpStatusCode.Unauthorized, (await Login(client, variant, "wrong-password")).StatusCode);

        Assert.Equal(HttpStatusCode.TooManyRequests, (await Login(client, AdminUsername, AdminPassword)).StatusCode);
    }

    [Fact]
    public async Task A_stranger_using_up_the_limit_does_not_lock_the_user_out_from_their_own_address()
    {
        await using var host = NewHost();
        await SetUpAdminAsync(NewClient(host));
        // The test server reports no connection address, so the forwarded-headers middleware accepts these.
        var stranger = NewClient(host);
        stranger.DefaultRequestHeaders.Add("X-Forwarded-For", "198.51.100.1");
        var owner = NewClient(host);
        owner.DefaultRequestHeaders.Add("X-Forwarded-For", "198.51.100.2");

        for (var i = 0; i < LoginThrottle.MaxFailuresPerUsernameAndAddress; i++) await Login(stranger, AdminUsername, "wrong-password");
        Assert.Equal(HttpStatusCode.TooManyRequests, (await Login(stranger, AdminUsername, AdminPassword)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await Login(owner, AdminUsername, AdminPassword)).StatusCode);
    }

    [Fact]
    public async Task Parallel_wrong_passwords_for_one_username_cannot_reach_verification_more_often_than_the_limit()
    {
        await using var host = NewHost();
        // One slot and a long wait, so every request that gets past the throttle is verified rather than turned away as busy.
        var app = host.WithWebHostBuilder(b => b.ConfigureServices(s => s.AddSingleton(new PasswordHashingGate(1, TimeSpan.FromSeconds(60)))));
        await SetUpAdminAsync(app.CreateClient());
        var gate = app.Services.GetRequiredService<PasswordHashingGate>();
        var before = gate.Admitted;

        var client = app.CreateClient();
        var responses = await Task.WhenAll(Enumerable.Range(0, 50).Select(i => Login(client, AdminUsername, "wrong-password-" + i)));

        Assert.Equal(LoginThrottle.MaxFailuresPerUsernameAndAddress, gate.Admitted - before);
        Assert.Equal(LoginThrottle.MaxFailuresPerUsernameAndAddress, responses.Count(r => r.StatusCode == HttpStatusCode.Unauthorized));
        Assert.All(responses.Where(r => r.StatusCode != HttpStatusCode.Unauthorized), r => Assert.Equal(HttpStatusCode.TooManyRequests, r.StatusCode));
    }

    [Fact]
    public async Task Sign_in_answers_429_when_every_hashing_slot_is_busy()
    {
        await using var host = NewHost();
        await SetUpAdminAsync(NewClient(host));
        // No free slots: stands in for a gate saturated by other requests.
        var app = host.WithWebHostBuilder(b => b.ConfigureServices(s => s.AddSingleton(new PasswordHashingGate(0, TimeSpan.FromMilliseconds(50)))));

        var response = await Login(app.CreateClient(), AdminUsername, AdminPassword);

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal(0, app.Services.GetRequiredService<PasswordHashingGate>().Admitted);
    }

    [Fact]
    public async Task A_saturated_gate_holds_the_slot_count_it_was_given()
    {
        var gate = new PasswordHashingGate(2, TimeSpan.FromMilliseconds(50));
        var release = new TaskCompletionSource();
        var holders = Enumerable.Range(0, 2).Select(_ => gate.TryRunAsync(async () => { await release.Task; return 0; })).ToList();

        var (ran, _) = await gate.TryRunAsync(() => 1);

        Assert.False(ran);
        release.SetResult();
        Assert.All(await Task.WhenAll(holders), h => Assert.True(h.Ran));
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
        // Single sign-on is set up, since start-up refuses settings that leave no way to sign in.
        await using var host = NewHost(("AUTH_PASSWORD_ENABLED", "false"), ("OIDC_ISSUER", "https://id.example.test"), ("OIDC_CLIENT_ID", "budget-client"));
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
