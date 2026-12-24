using System.Net;
using System.Net.Http.Json;
using Budgeting.Api.Auth;
using static Budgeting.Api.Tests.Auth.AuthTestKit;

namespace Budgeting.Api.Tests.Auth;

public class UserManagementTests
{
    [Fact]
    public async Task An_admin_can_list_users_with_their_sign_in_methods()
    {
        await using var host = NewHost();
        var admin = NewClient(host);
        await SetUpAdminAsync(admin);
        await PostJson(admin, "/api/users", new { username = "no.password", displayName = "No Password", isAdmin = false, currentPassword = AdminPassword });

        var users = await admin.GetFromJsonAsync<List<UserEndpoints.UserResponse>>("/api/users");

        Assert.Collection(users!,
            u => Assert.Equal((AdminUsername, true, false, true, false), (u.Username, u.IsAdmin, u.IsDisabled, u.HasPassword, u.HasOidc)),
            u => Assert.Equal(("no.password", false, false, false, false), (u.Username, u.IsAdmin, u.IsDisabled, u.HasPassword, u.HasOidc)));
    }

    [Fact]
    public async Task An_admin_can_create_a_user_who_can_then_sign_in()
    {
        await using var host = NewHost();
        var admin = NewClient(host);
        await SetUpAdminAsync(admin);
        await CreateUserAsync(admin, "member.one", "member-likes-limes-1");

        var member = NewClient(host);
        Assert.Equal(HttpStatusCode.NoContent, (await Login(member, "member.one", "member-likes-limes-1")).StatusCode);
        var me = await member.GetFromJsonAsync<AuthEndpoints.MeResponse>("/api/auth/me");
        Assert.False(me!.IsAdmin);
    }

    [Fact]
    public async Task A_username_that_differs_only_in_case_is_refused()
    {
        await using var host = NewHost();
        var admin = NewClient(host);
        await SetUpAdminAsync(admin);
        var response = await PostJson(admin, "/api/users", new { username = AdminUsername.ToUpperInvariant(), displayName = "Copy", password = "copy-likes-limes-1", isAdmin = false, currentPassword = AdminPassword });
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task A_new_users_password_must_be_at_least_10_characters()
    {
        await using var host = NewHost();
        var admin = NewClient(host);
        await SetUpAdminAsync(admin);
        var response = await PostJson(admin, "/api/users", new { username = "short.one", displayName = "Short", password = "too-short", isAdmin = false, currentPassword = AdminPassword });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task The_last_enabled_admin_cannot_be_demoted()
    {
        await using var host = NewHost();
        var admin = NewClient(host);
        await SetUpAdminAsync(admin);
        var me = await admin.GetFromJsonAsync<AuthEndpoints.MeResponse>("/api/auth/me");

        var response = await PatchJson(admin, $"/api/users/{me!.Id}", new { isAdmin = false });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.True((await admin.GetFromJsonAsync<AuthEndpoints.MeResponse>("/api/auth/me"))!.IsAdmin);
    }

    [Fact]
    public async Task The_last_enabled_admin_cannot_be_disabled_even_when_a_disabled_admin_exists()
    {
        await using var host = NewHost();
        var admin = NewClient(host);
        await SetUpAdminAsync(admin);
        var other = await CreateUserAsync(admin, "other.admin", "other-likes-limes-1", isAdmin: true);
        Assert.Equal(HttpStatusCode.OK, (await PatchJson(admin, $"/api/users/{other}", new { isDisabled = true })).StatusCode);
        var me = await admin.GetFromJsonAsync<AuthEndpoints.MeResponse>("/api/auth/me");

        var response = await PatchJson(admin, $"/api/users/{me!.Id}", new { isDisabled = true });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task An_admin_can_be_demoted_when_another_enabled_admin_exists()
    {
        await using var host = NewHost();
        var admin = NewClient(host);
        await SetUpAdminAsync(admin);
        await CreateUserAsync(admin, "other.admin", "other-likes-limes-1", isAdmin: true);
        var me = await admin.GetFromJsonAsync<AuthEndpoints.MeResponse>("/api/auth/me");

        var response = await PatchJson(admin, $"/api/users/{me!.Id}", new { isAdmin = false, displayName = "Former Admin" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var updated = await response.Content.ReadFromJsonAsync<UserEndpoints.UserResponse>();
        Assert.Equal(("Former Admin", false), (updated!.DisplayName, updated.IsAdmin));
    }

    [Fact]
    public async Task An_admin_can_set_a_new_password_for_a_user()
    {
        await using var host = NewHost();
        var admin = NewClient(host);
        await SetUpAdminAsync(admin);
        var id = await CreateUserAsync(admin, "member.one", "member-likes-limes-1");

        Assert.Equal(HttpStatusCode.OK, (await PatchJson(admin, $"/api/users/{id}", new { password = "member-likes-limes-2", currentPassword = AdminPassword })).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await Login(NewClient(host), "member.one", "member-likes-limes-1")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Login(NewClient(host), "member.one", "member-likes-limes-2")).StatusCode);
    }

    [Fact]
    public async Task Updating_an_unknown_user_is_not_found()
    {
        await using var host = NewHost();
        var admin = NewClient(host);
        await SetUpAdminAsync(admin);
        var response = await PatchJson(admin, $"/api/users/{Guid.NewGuid()}", new { displayName = "Nobody" });
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
