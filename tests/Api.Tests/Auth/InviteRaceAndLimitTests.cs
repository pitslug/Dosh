using System.Net;
using System.Net.Http.Json;
using Budgeting.Api.Auth;
using Microsoft.EntityFrameworkCore;
using static Budgeting.Api.Tests.Auth.AuthTestKit;
using static Budgeting.Api.Tests.Auth.InviteKit;

namespace Budgeting.Api.Tests.Auth;

/// <summary>
/// Invites under load and in races (docs/SPEC.md 4.1b): what the invite throttle counts, what costs a password
/// hash, and demotion and cancelling interleaved by hand with another request.
/// </summary>
public class InviteRaceAndLimitTests
{
    private const string TwoPassword = "admin-two-likes-limes";

    [Fact]
    public async Task Repeated_accepts_and_join_starts_from_a_signed_in_browser_never_limit_a_later_valid_accept_from_the_same_address()
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc());
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var (_, token) = await CreateInviteAsync(admin);

        for (var i = 0; i < InviteThrottle.MaxInvalidPerAddress * 2; i++)
        {
            Assert.Equal(HttpStatusCode.Conflict, (await Accept(admin, token, "while.signed.in")).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await JoinStart(admin, token, "while.signed.in")).StatusCode);
        }

        var invitee = app.Client();
        Assert.Equal(HttpStatusCode.OK, (await Lookup(invitee, token)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Accept(invitee, token, "real.invitee")).StatusCode);
    }

    [Fact]
    public async Task An_accept_with_a_taken_username_never_runs_a_password_hash()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var (_, token) = await CreateInviteAsync(admin);
        var gate = app.Service<PasswordHashingGate>();
        var before = gate.Admitted;

        Assert.Equal(HttpStatusCode.Conflict, (await Accept(app.Client(), token, AdminUsername)).StatusCode);

        Assert.Equal(before, gate.Admitted);
        Assert.Equal(HttpStatusCode.OK, (await Lookup(app.Client(), token)).StatusCode);
    }

    [Fact]
    public async Task Repeated_accepts_with_a_valid_token_and_a_taken_username_are_limited_after_five_and_never_limit_password_sign_in()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var (_, token) = await CreateInviteAsync(admin);
        var looper = app.Client();

        for (var i = 0; i < InviteThrottle.MaxInvalidPerAddress; i++)
            Assert.Equal(HttpStatusCode.Conflict, (await Accept(looper, token, AdminUsername)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await Accept(looper, token, AdminUsername)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await Login(app.Client(), AdminUsername, AdminPassword)).StatusCode);
    }

    [Fact]
    public async Task Passwords_refused_before_any_hashing_never_limit_a_valid_invite_and_an_invalid_one_is_limited_all_the_same()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var (_, token) = await CreateInviteAsync(admin);
        var browser = app.Client();

        for (var i = 0; i < InviteThrottle.MaxInvalidPerAddress; i++)
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await Accept(browser, token, "new.person", "Password2026!")).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await Accept(browser, token, "new.person", "short")).StatusCode);
        }

        // The token is judged first: with one that is not valid a refusable password says nothing and gives nothing back.
        for (var i = 0; i < InviteThrottle.MaxInvalidPerAddress; i++)
            Assert.Equal(HttpStatusCode.NotFound, (await Accept(browser, "not-an-invite", "new.person", "short")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await Accept(browser, "not-an-invite", "new.person", "short")).StatusCode);
    }

    [Fact]
    public async Task Repeated_join_starts_with_a_valid_token_and_a_taken_username_are_limited_after_five()
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc());
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var (_, token) = await CreateInviteAsync(admin);
        var looper = app.Client();

        for (var i = 0; i < InviteThrottle.MaxInvalidPerAddress; i++)
            Assert.Equal(HttpStatusCode.Conflict, (await JoinStart(looper, token, AdminUsername)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await JoinStart(looper, token, AdminUsername)).StatusCode);
    }

    [Fact]
    public async Task A_join_start_that_starts_the_round_trip_gives_its_reservation_back()
    {
        await using var app = AuthApp.Start(settings: AuthApp.EnvOidc());
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var (_, token) = await CreateInviteAsync(admin);
        var browser = app.Client();

        for (var i = 0; i < InviteThrottle.MaxInvalidPerAddress * 2; i++)
            Assert.Equal(HttpStatusCode.OK, (await JoinStart(browser, token, "free.name")).StatusCode);
    }

    [Fact]
    public async Task A_lookup_with_a_valid_token_still_gives_its_reservation_back()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var (_, token) = await CreateInviteAsync(admin);
        var browser = app.Client();

        for (var i = 0; i < InviteThrottle.MaxInvalidPerAddress * 3; i++)
            Assert.Equal(HttpStatusCode.OK, (await Lookup(browser, token)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await Accept(browser, token, "page.loader")).StatusCode);
    }

    [Fact]
    public async Task Demoting_an_admin_while_another_admin_renews_one_of_their_invites_keeps_the_renewed_invite()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var twoId = await CreateUserAsync(admin, "admin.two", TwoPassword, isAdmin: true);
        var two = app.Client();
        await Login(two, "admin.two", TwoPassword);
        var (renewedId, _) = await CreateInviteFromAsync(two, "Renewed by one");
        var (_, plainToken) = await CreateInviteFromAsync(two, "Left with two");
        string? renewedToken = null;

        // The demotion has loaded admin.two's invites; admin one renews one of them before the demotion saves.
        await WithRaceBeforeSaveAsync(app,
            race: async () => renewedToken = await RenewAsync(admin, renewedId),
            act: async (_, db) =>
            {
                var user = await db.Set<User>().SingleAsync(u => u.Id == twoId);
                user.IsAdmin = false;
                await InviteService.SaveRemovingInvitesOfAsync(db, twoId, default);
                return true;
            });

        await app.Db(async db =>
        {
            Assert.False((await db.Set<User>().SingleAsync(u => u.Id == twoId)).IsAdmin);
            Assert.Equal(["Renewed by one"], await db.Set<Invite>().Select(i => i.DisplayName).ToListAsync());
        });
        Assert.Equal(HttpStatusCode.NotFound, (await Lookup(app.Client(), plainToken)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Accept(app.Client(), renewedToken, "via.renewed")).StatusCode);
    }

    [Fact]
    public async Task Demoting_an_admin_whose_invite_is_accepted_mid_save_still_succeeds()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var twoId = await CreateUserAsync(admin, "admin.two", TwoPassword, isAdmin: true);
        var two = app.Client();
        await Login(two, "admin.two", TwoPassword);
        var (_, acceptedToken) = await CreateInviteFromAsync(two, "Accepted meanwhile");
        var (_, otherToken) = await CreateInviteFromAsync(two, "Still to delete");

        // Throws (a 500 at the endpoint) if the retry in SaveRemovingInvitesAsync does not drop the vanished invite.
        await WithRaceBeforeSaveAsync(app,
            race: async () => Assert.Equal(HttpStatusCode.NoContent, (await Accept(app.Client(), acceptedToken, "quick.one")).StatusCode),
            act: async (_, db) =>
            {
                var user = await db.Set<User>().SingleAsync(u => u.Id == twoId);
                user.IsDisabled = true;
                await InviteService.SaveRemovingInvitesOfAsync(db, twoId, default);
                return true;
            });

        await app.Db(async db =>
        {
            Assert.True((await db.Set<User>().SingleAsync(u => u.Id == twoId)).IsDisabled);
            Assert.False(await db.Set<Invite>().AnyAsync());
            Assert.True(await db.Set<User>().AnyAsync(u => u.Username == "quick.one"));
        });
        Assert.Equal(HttpStatusCode.NotFound, (await Lookup(app.Client(), otherToken)).StatusCode);
    }

    [Fact]
    public async Task Demoting_through_the_endpoint_answers_200_and_deletes_only_that_admins_invites()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var twoId = await CreateUserAsync(admin, "admin.two", TwoPassword, isAdmin: true);
        var two = app.Client();
        await Login(two, "admin.two", TwoPassword);
        var (renewedId, _) = await CreateInviteFromAsync(two, "Renewed by one");
        await RenewAsync(admin, renewedId); // now admin one's
        await CreateInviteFromAsync(two, "Two's own");

        Assert.Equal(HttpStatusCode.OK, (await PatchJson(admin, $"/api/users/{twoId}", new { isAdmin = false })).StatusCode);

        await app.Db(async db => Assert.Equal(["Renewed by one"], await db.Set<Invite>().Select(i => i.DisplayName).ToListAsync()));
    }

    [Fact]
    public async Task A_cancel_that_loses_a_race_to_an_accept_answers_not_found()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var (id, token) = await CreateInviteAsync(admin);

        var cancelled = await WithRaceBeforeSaveAsync(app,
            race: async () => Assert.Equal(HttpStatusCode.NoContent, (await Accept(app.Client(), token, "got.there.first")).StatusCode),
            act: service => service.CancelAsync(id, default));

        Assert.False(cancelled); // the endpoint answers 404 for false
        await app.Db(async db => Assert.True(await db.Set<User>().AnyAsync(u => u.Username == "got.there.first")));
        Assert.Equal(HttpStatusCode.NotFound, (await admin.DeleteAsync($"/api/users/invites/{id}")).StatusCode);
    }

    [Fact]
    public async Task A_join_sets_last_signed_in_on_the_created_user()
    {
        var clock = WholeSecondClock();
        await using var app = AuthApp.Start(clock: clock, settings: AuthApp.EnvOidc());
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var (_, token) = await CreateInviteAsync(admin);
        clock.Now += TimeSpan.FromMinutes(1);
        var joinedAt = clock.Now;

        Assert.Equal("/join", (await app.JoinAsync(app.Client(), token, "joiner.one", "joiner-subject")).Headers.Location!.OriginalString);

        var users = (await admin.GetFromJsonAsync<List<UserEndpoints.UserResponse>>("/api/users"))!;
        Assert.Equal(joinedAt, users.Single(u => u.Username == "joiner.one").LastSignedInAt);
    }

    private static async Task<(Guid Id, string Token)> CreateInviteFromAsync(HttpClient two, string displayName)
    {
        var response = await two.PostAsJsonAsync("/api/users/invites", new { displayName, isAdmin = false, currentPassword = TwoPassword });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = (await response.Content.ReadFromJsonAsync<InviteEndpoints.CreatedInviteResponse>())!;
        return (created.Invite.Id, created.Token);
    }
}
