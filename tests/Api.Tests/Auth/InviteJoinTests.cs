using System.Net;
using System.Net.Http.Json;
using Budgeting.Api.Auth;
using Budgeting.Api.Tests.Budgets;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using static Budgeting.Api.Tests.Auth.AuthTestKit;
using static Budgeting.Api.Tests.Auth.InviteKit;

namespace Budgeting.Api.Tests.Auth;

/// <summary>Accepting an invite with single sign-on: the <c>Join</c> round trip (docs/SPEC.md 4.1b).</summary>
public class InviteJoinTests
{
    private static async Task<(AuthApp App, HttpClient Admin)> StartAsync()
    {
        var app = AuthApp.Start(settings: AuthApp.EnvOidc());
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        return (app, admin);
    }

    [Fact]
    public async Task Join_start_asks_for_a_fresh_sign_in_and_carries_the_invite_and_names_in_the_protected_state()
    {
        var (app, admin) = await StartAsync();
        await using var _ = app;
        var (id, token) = await CreateInviteAsync(admin, "Sam Person");

        var start = await JoinStart(app.Client(), token, "sam.p", "Sam P");

        Assert.Equal(HttpStatusCode.OK, start.StatusCode);
        var url = new Uri((await start.Content.ReadFromJsonAsync<InviteEndpoints.JoinStartResponse>())!.Url);
        var query = QueryHelpers.ParseQuery(url.Query);
        Assert.Equal("0", query["max_age"]);
        var state = app.Service<IOptionsMonitor<OpenIdConnectOptions>>().Get(AuthNames.OidcScheme).StateDataFormat.Unprotect(query["state"])!;
        Assert.Equal(OidcFlowMode.Join, OidcFlow.ModeOf(state));
        Assert.Equal(new JoinRequest(id, InviteService.HashToken(token)!, "sam.p", "Sam P"), OidcFlow.JoinOf(state));
        Assert.Equal("/join", state.RedirectUri);
        Assert.DoesNotContain(token, url.ToString());
    }

    [Fact]
    public async Task The_join_round_trip_creates_the_user_linked_to_the_identity_and_signs_them_in_with_auto_create_off()
    {
        var (app, admin) = await StartAsync();
        await using var _ = app;
        Assert.False(app.Service<SignInSettingsService>().Current.AutoCreate.Value);
        var (id, token) = await CreateInviteAsync(admin, "Sam Person", isAdmin: true);
        var browser = app.Client();

        var callback = await app.JoinAsync(browser, token, "sam.p", "sam-subject");

        Assert.Equal("/join", callback.Headers.Location!.OriginalString);
        var me = (await browser.GetFromJsonAsync<AuthEndpoints.MeResponse>("/api/auth/me"))!;
        Assert.Equal(("sam.p", "Sam Person", true, false, true), (me.Username, me.DisplayName, me.IsAdmin, me.HasPassword, me.HasOidc));
        Assert.NotNull(me.LastSignedInAt);
        await app.Db(async db =>
        {
            var user = await db.Set<User>().SingleAsync(u => u.Username == "sam.p");
            Assert.Equal((StubProvider.Issuer, "sam-subject"), (user.OidcIssuer, user.OidcSubject));
            Assert.False(await db.Set<Invite>().AnyAsync(i => i.Id == id));
        });
        // From now on the person signs in normally.
        var later = app.Client();
        await app.RoundTripAsync(later, "/api/auth/oidc/start", "sam-subject");
        Assert.Equal("sam.p", (await later.GetFromJsonAsync<AuthEndpoints.MeResponse>("/api/auth/me"))!.Username);
    }

    /// <summary>The single sign-on half of "invites carry access" (docs/SPEC.md 4.39); the password half is in BudgetAdminTests.</summary>
    [Fact]
    public async Task The_join_round_trip_gives_each_budget_with_the_access_the_invite_holds()
    {
        var (app, admin) = await StartAsync();
        await using var _ = app;
        Guid looked = await BudgetKit.CreateBudgetAsync(admin, "Looked at"), shared = await BudgetKit.CreateBudgetAsync(admin, "Shared");
        var made = await admin.PostAsJsonAsync("/api/users/invites",
            new { displayName = "Sam Person", isAdmin = false, currentPassword = AdminPassword, budgets = new[] { BudgetKit.View(looked), BudgetKit.Edit(shared) } });
        Assert.Equal(HttpStatusCode.Created, made.StatusCode);
        var token = (await made.Content.ReadFromJsonAsync<InviteEndpoints.CreatedInviteResponse>(BudgetKit.Json))!.Token;
        var browser = app.Client();

        Assert.Equal("/join", (await app.JoinAsync(browser, token, "sam.p", "sam-subject")).Headers.Location!.OriginalString);

        Assert.Equal([("Looked at", false), ("Shared", true)], (await BudgetKit.BudgetsAsync(browser)).Select(b => (b.Name, b.CanEdit)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Join_refuses_an_identity_that_already_has_an_account_and_leaves_the_invite(bool holderDisabled)
    {
        var (app, admin) = await StartAsync();
        await using var _ = app;
        var memberId = await CreateUserAsync(admin, "member.one", "member-likes-limes-1");
        var member = app.Client();
        await Login(member, "member.one", "member-likes-limes-1");
        await app.LinkAsync(member, "member-likes-limes-1", "taken-subject");
        if (holderDisabled) Assert.Equal(HttpStatusCode.OK, (await PatchJson(admin, $"/api/users/{memberId}", new { isDisabled = true })).StatusCode);
        var (_, token) = await CreateInviteAsync(admin);
        var browser = app.Client();

        var callback = await app.JoinAsync(browser, token, "second.account", "taken-subject");

        Assert.Equal("/join?error=oidc_link_in_use", callback.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync("/api/auth/me")).StatusCode);
        await app.Db(async db => Assert.False(await db.Set<User>().AnyAsync(u => u.Username == "second.account")));
        Assert.Equal(HttpStatusCode.OK, (await Lookup(app.Client(), token)).StatusCode);
    }

    [Fact]
    public async Task Join_returns_invite_username_taken_when_the_name_went_during_the_trip_and_the_invite_stays_usable()
    {
        var (app, admin) = await StartAsync();
        await using var _ = app;
        var (_, token) = await CreateInviteAsync(admin);
        var browser = app.Client();

        var callback = await app.JoinAsync(browser, token, "wanted.name", "new-subject",
            beforeCallback: () => CreateUserAsync(admin, "wanted.name", "member-likes-limes-1"));

        Assert.Equal("/join?error=invite_username_taken", callback.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.OK, (await Lookup(app.Client(), token)).StatusCode);
        Assert.Equal("/join", (await app.JoinAsync(browser, token, "other.name", "new-subject")).Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Join_start_refuses_a_username_already_in_use()
    {
        var (app, admin) = await StartAsync();
        await using var _ = app;
        var (_, token) = await CreateInviteAsync(admin);

        Assert.Equal(HttpStatusCode.Conflict, (await JoinStart(app.Client(), token, AdminUsername)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await JoinStart(app.Client(), token, "bad name")).StatusCode);
    }

    [Fact]
    public async Task Join_is_refused_when_the_settings_changed_mid_trip()
    {
        var (app, admin) = await StartAsync();
        await using var _ = app;
        var (_, token) = await CreateInviteAsync(admin);

        var callback = await app.JoinAsync(app.Client(), token, "late.joiner", "late-subject",
            beforeCallback: () => AuthTestKit.PutSettings(admin, new { oidc = new { label = "Changed meanwhile" } }));

        Assert.Equal("/join?error=oidc_settings_changed", callback.Headers.Location!.OriginalString);
        await app.Db(async db => Assert.False(await db.Set<User>().AnyAsync(u => u.Username == "late.joiner")));
        Assert.Equal(HttpStatusCode.OK, (await Lookup(app.Client(), token)).StatusCode);
    }

    [Fact]
    public async Task Join_is_refused_when_the_invite_was_cancelled_mid_trip()
    {
        var (app, admin) = await StartAsync();
        await using var _ = app;
        var (id, token) = await CreateInviteAsync(admin);

        var callback = await app.JoinAsync(app.Client(), token, "too.late", "late-subject",
            beforeCallback: () => admin.DeleteAsync($"/api/users/invites/{id}"));

        Assert.Equal("/join?error=invite_invalid", callback.Headers.Location!.OriginalString);
        await app.Db(async db => Assert.False(await db.Set<User>().AnyAsync(u => u.OidcSubject == "late-subject")));
    }

    [Fact]
    public async Task Join_is_refused_when_the_invite_was_renewed_mid_trip()
    {
        var (app, admin) = await StartAsync();
        await using var _ = app;
        var (id, token) = await CreateInviteAsync(admin);

        var callback = await app.JoinAsync(app.Client(), token, "old.link", "old-subject", beforeCallback: () => RenewAsync(admin, id));

        Assert.Equal("/join?error=invite_invalid", callback.Headers.Location!.OriginalString);
        await app.Db(async db => Assert.False(await db.Set<User>().AnyAsync(u => u.OidcSubject == "old-subject")));
    }

    [Fact]
    public async Task Join_is_refused_when_someone_signed_in_in_that_browser_mid_trip_and_their_session_is_left_alone()
    {
        var (app, admin) = await StartAsync();
        await using var _ = app;
        var (_, token) = await CreateInviteAsync(admin);
        var browser = app.Client();

        var callback = await app.JoinAsync(browser, token, "joiner.one", "joiner-subject",
            beforeCallback: () => Login(browser, AdminUsername, AdminPassword));

        Assert.Equal("/join?error=oidc_session_mismatch", callback.Headers.Location!.OriginalString);
        Assert.Equal(AdminUsername, (await browser.GetFromJsonAsync<AuthEndpoints.MeResponse>("/api/auth/me"))!.Username);
        await app.Db(async db => Assert.False(await db.Set<User>().AnyAsync(u => u.OidcSubject == "joiner-subject")));
        Assert.Equal(HttpStatusCode.OK, (await Lookup(app.Client(), token)).StatusCode);
    }

    [Fact]
    public async Task Join_start_is_404_when_single_sign_on_is_not_set_up()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var (_, token) = await CreateInviteAsync(admin);

        var response = await JoinStart(app.Client(), token, "some.one");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.DoesNotContain(InviteEndpoints.InvalidDetail, await response.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, (await Lookup(app.Client(), token)).StatusCode);
    }

    [Fact]
    public async Task Join_start_is_502_when_the_provider_cannot_be_used()
    {
        var (app, admin) = await StartAsync();
        await using var _ = app;
        var (_, token) = await CreateInviteAsync(admin);
        app.Stub.DiscoveryIssuerOverride = "https://impostor.example.test";

        Assert.Equal(HttpStatusCode.BadGateway, (await JoinStart(app.Client(), token, "some.one")).StatusCode);
    }

    [Fact]
    public void The_new_refusal_codes_are_fixed_and_known()
    {
        Assert.Equal("invite_invalid", OidcSetup.ErrorCodeFor(OidcRefusal.InviteInvalid));
        Assert.Equal("invite_username_taken", OidcSetup.ErrorCodeFor(OidcRefusal.InviteUsernameTaken));
        Assert.Equal("/join?error=oidc_failed", OidcSetup.FailureTarget(OidcFlowMode.Join, "/elsewhere", OidcSetup.ErrorFailed));
    }
}
