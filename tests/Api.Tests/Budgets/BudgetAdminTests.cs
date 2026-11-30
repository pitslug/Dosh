using System.Net;
using System.Net.Http.Json;
using Budgeting.Api.Auth;
using Budgeting.Api.Budgets;
using Budgeting.Api.Tests.Auth;
using Microsoft.EntityFrameworkCore;
using static Budgeting.Api.Tests.Auth.AuthTestKit;
using static Budgeting.Api.Tests.Auth.InviteKit;

namespace Budgeting.Api.Tests.Budgets;

/// <summary>
/// The instance endpoints for budgets, with real sign-in, so fresh sign-in is the real check (docs/SPEC.md 4.10).
/// </summary>
public class BudgetAdminTests
{
    private static Task<List<BudgetsFeature.BudgetView>> BudgetsAsync(HttpClient client) => BudgetKit.BudgetsAsync(client);

    private static async Task<HttpClient> SignedInAsync(AuthApp app, string username, string password)
    {
        var client = app.Client();
        Assert.Equal(HttpStatusCode.NoContent, (await Login(client, username, password)).StatusCode);
        return client;
    }

    private static Task<HttpResponseMessage> DeleteBudget(HttpClient client, Guid id, string? confirmName, string? currentPassword) =>
        client.SendAsync(new HttpRequestMessage(HttpMethod.Delete, $"/api/budgets/{id}")
        {
            Content = JsonContent.Create(new { confirmName, currentPassword }),
        });

    private static Task<HttpResponseMessage> PutBudgets(HttpClient client, Guid userId, Guid[] budgetIds, string? currentPassword = null) =>
        client.PutAsJsonAsync($"/api/users/{userId}/budgets", new { budgetIds, currentPassword });

    [Fact]
    public async Task First_run_setup_creates_one_budget_named_Budget()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);

        var budget = Assert.Single(await BudgetsAsync(admin));
        Assert.Equal("Budget", budget.Name);
        Assert.Equal(DayOfWeek.Friday, budget.WeekCountWeekday);
    }

    [Fact]
    public async Task A_budget_name_is_1_to_60_characters_and_unique_without_regard_to_case()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);

        var created = await admin.PostAsJsonAsync("/api/budgets", new { name = "  Holiday House  " });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var holiday = await BudgetKit.ReadBudgetAsync(created);
        Assert.Equal("Holiday House", holiday.Name);

        await TestApi.Problem(await admin.PostAsJsonAsync("/api/budgets", new { name = "HOLIDAY house" }), HttpStatusCode.Conflict);
        await TestApi.Problem(await admin.PostAsJsonAsync("/api/budgets", new { name = "   " }), HttpStatusCode.BadRequest);
        await TestApi.Problem(await admin.PostAsJsonAsync("/api/budgets", new { name = new string('x', 61) }), HttpStatusCode.BadRequest);
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/budgets", new { name = new string('y', 60) })).StatusCode);

        await TestApi.Problem(await admin.PatchAsJsonAsync($"/api/budgets/{holiday.Id}", new { name = "budget" }), HttpStatusCode.Conflict);
        var renamed = await admin.PatchAsJsonAsync($"/api/budgets/{holiday.Id}", new { name = "Beach House" });
        Assert.Equal("Beach House", (await BudgetKit.ReadBudgetAsync(renamed)).Name);
        Assert.Equal(["Beach House", "Budget", new string('y', 60)], (await BudgetsAsync(admin)).Select(b => b.Name));
    }

    [Fact]
    public async Task A_member_sees_only_their_own_budgets_and_cannot_manage_budgets()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var memberId = await CreateUserAsync(admin, "member.one", "member-password-1");
        var shared = await BudgetKit.CreateBudgetAsync(admin, "Shared");
        Assert.Equal(HttpStatusCode.OK, (await PutBudgets(admin, memberId, [shared], AdminPassword)).StatusCode);
        var member = await SignedInAsync(app, "member.one", "member-password-1");

        Assert.Equal(["Shared"], (await BudgetsAsync(member)).Select(b => b.Name));
        Assert.Equal(HttpStatusCode.Forbidden, (await member.PostAsJsonAsync("/api/budgets", new { name = "Mine" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.PatchAsJsonAsync($"/api/budgets/{shared}", new { name = "Mine" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await DeleteBudget(member, shared, "Shared", "member-password-1")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PutBudgets(member, memberId, [], "member-password-1")).StatusCode);
    }

    [Fact]
    public async Task Removing_admin_rights_from_someone_with_no_rows_leaves_them_seeing_nothing_on_their_next_request()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var budget = Assert.Single(await BudgetsAsync(admin)).Id;
        var otherId = await CreateUserAsync(admin, "admin.two", "admin-two-password", isAdmin: true);
        var other = await SignedInAsync(app, "admin.two", "admin-two-password");
        Assert.Single(await BudgetsAsync(other));
        Assert.Equal(HttpStatusCode.OK, (await other.GetAsync($"/api/budgets/{budget}/accounts")).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await PatchJson(admin, $"/api/users/{otherId}", new { isAdmin = false })).StatusCode);

        Assert.Empty(await BudgetsAsync(other));
        var refused = await other.GetAsync($"/api/budgets/{budget}/accounts");
        Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
        Assert.Contains(BudgetAccessFilter.NotFoundCode, await refused.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Giving_a_person_a_budget_needs_a_fresh_sign_in_and_taking_one_away_does_not()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var memberId = await CreateUserAsync(admin, "member.one", "member-password-1");
        var first = await BudgetKit.CreateBudgetAsync(admin, "First");
        var second = await BudgetKit.CreateBudgetAsync(admin, "Second");

        var refused = await PutBudgets(admin, memberId, [first]);
        await TestApi.Problem(refused, HttpStatusCode.Forbidden);
        Assert.Empty(await UserBudgetsAsync(admin, memberId));

        var added = await PutBudgets(admin, memberId, [first, second], AdminPassword);
        Assert.Equal(HttpStatusCode.OK, added.StatusCode);
        Assert.Equal(new[] { first, second }.Order(), (await added.Content.ReadFromJsonAsync<UserEndpoints.UserResponse>())!.BudgetIds);
        Assert.Equal(new[] { first, second }.Order(), await UserBudgetsAsync(admin, memberId));

        var removed = await PutBudgets(admin, memberId, [second]); // takes away only: no proof needed
        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        Assert.Equal([second], await UserBudgetsAsync(admin, memberId));

        // Swapping one budget for another adds one, so it needs the proof.
        await TestApi.Problem(await PutBudgets(admin, memberId, [first]), HttpStatusCode.Forbidden);
        Assert.Equal([second], await UserBudgetsAsync(admin, memberId));
    }

    [Fact]
    public async Task Setting_a_persons_budgets_with_an_unknown_id_is_400_and_changes_nothing()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var memberId = await CreateUserAsync(admin, "member.one", "member-password-1");
        var known = await BudgetKit.CreateBudgetAsync(admin, "Known");
        Assert.Equal(HttpStatusCode.OK, (await PutBudgets(admin, memberId, [known], AdminPassword)).StatusCode);

        await TestApi.Problem(await PutBudgets(admin, memberId, [Guid.NewGuid()], AdminPassword), HttpStatusCode.BadRequest);
        await TestApi.Problem(await PutBudgets(admin, memberId, [known, Guid.NewGuid()], AdminPassword), HttpStatusCode.BadRequest);
        Assert.Equal([known], await UserBudgetsAsync(admin, memberId));
    }

    private static async Task<List<Guid>> UserBudgetsAsync(HttpClient admin, Guid userId) =>
        (await admin.GetFromJsonAsync<List<UserEndpoints.UserResponse>>("/api/users"))!.Single(u => u.Id == userId).BudgetIds.ToList();

    [Fact]
    public async Task Deleting_a_budget_needs_its_exact_name_and_a_fresh_sign_in()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var doomed = await BudgetKit.CreateBudgetAsync(admin, "Doomed Budget");

        await TestApi.Problem(await DeleteBudget(admin, doomed, "doomed budget", AdminPassword), HttpStatusCode.BadRequest);
        await TestApi.Problem(await DeleteBudget(admin, doomed, null, AdminPassword), HttpStatusCode.BadRequest);
        await TestApi.Problem(await DeleteBudget(admin, doomed, "Doomed Budget", null), HttpStatusCode.Forbidden);
        await TestApi.Problem(await DeleteBudget(admin, doomed, "Doomed Budget", "not-the-password"), HttpStatusCode.Forbidden);
        Assert.Contains(await BudgetsAsync(admin), b => b.Id == doomed);

        Assert.Equal(HttpStatusCode.NoContent, (await DeleteBudget(admin, doomed, "Doomed Budget", AdminPassword)).StatusCode);
        Assert.DoesNotContain(await BudgetsAsync(admin), b => b.Id == doomed);
        Assert.Equal(HttpStatusCode.NotFound, (await DeleteBudget(admin, doomed, "Doomed Budget", AdminPassword)).StatusCode);
    }

    [Fact]
    public async Task The_last_budget_can_be_deleted_and_then_a_new_one_created()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var only = Assert.Single(await BudgetsAsync(admin));

        Assert.Equal(HttpStatusCode.NoContent, (await DeleteBudget(admin, only.Id, "Budget", AdminPassword)).StatusCode);
        Assert.Empty(await BudgetsAsync(admin));
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/budgets", new { name = "Fresh Start" })).StatusCode);
        Assert.Equal(["Fresh Start"], (await BudgetsAsync(admin)).Select(b => b.Name));
    }

    // ---- Invites ----

    private static async Task<(Guid Id, string Token, List<Guid> BudgetIds)> InviteWithBudgetsAsync(HttpClient admin, string displayName, params Guid[] budgetIds)
    {
        var response = await admin.PostAsJsonAsync("/api/users/invites", new { displayName, isAdmin = false, currentPassword = AdminPassword, budgetIds });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = (await response.Content.ReadFromJsonAsync<InviteEndpoints.CreatedInviteResponse>())!;
        return (created.Invite.Id, created.Token, created.Invite.BudgetIds.ToList());
    }

    [Fact]
    public async Task Budgets_on_an_invite_become_the_new_persons_access_when_it_is_accepted()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var given = await BudgetKit.CreateBudgetAsync(admin, "Given");
        await BudgetKit.CreateBudgetAsync(admin, "Not given");

        var (_, token, budgetIds) = await InviteWithBudgetsAsync(admin, "New Person", given);
        Assert.Equal([given], budgetIds);
        Assert.Equal([given], (await admin.GetFromJsonAsync<List<InviteEndpoints.InviteResponse>>("/api/users/invites"))!.Single().BudgetIds);

        var joiner = app.Client();
        Assert.Equal(HttpStatusCode.NoContent, (await Accept(joiner, token, "new.person")).StatusCode);
        Assert.Equal(["Given"], (await BudgetsAsync(joiner)).Select(b => b.Name));
        Assert.Equal(HttpStatusCode.OK, (await joiner.GetAsync($"/api/budgets/{given}/accounts")).StatusCode);
    }

    [Fact]
    public async Task An_invite_with_an_unknown_budget_is_400()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var response = await admin.PostAsJsonAsync("/api/users/invites",
            new { displayName = "New Person", isAdmin = false, currentPassword = AdminPassword, budgetIds = new[] { Guid.NewGuid() } });
        await TestApi.Problem(response, HttpStatusCode.BadRequest);
        Assert.Empty((await admin.GetFromJsonAsync<List<InviteEndpoints.InviteResponse>>("/api/users/invites"))!);
    }

    [Fact]
    public async Task A_budget_deleted_before_an_invite_is_accepted_is_skipped()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var kept = await BudgetKit.CreateBudgetAsync(admin, "Kept");
        var gone = await BudgetKit.CreateBudgetAsync(admin, "Gone");
        var (_, token, _) = await InviteWithBudgetsAsync(admin, "New Person", kept, gone);
        Assert.Equal(HttpStatusCode.NoContent, (await DeleteBudget(admin, gone, "Gone", AdminPassword)).StatusCode);

        var joiner = app.Client();
        Assert.Equal(HttpStatusCode.NoContent, (await Accept(joiner, token, "new.person")).StatusCode);
        Assert.Equal(["Kept"], (await BudgetsAsync(joiner)).Select(b => b.Name));
    }

    [Fact]
    public async Task Renewing_an_invite_keeps_its_budgets()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var given = await BudgetKit.CreateBudgetAsync(admin, "Given");
        var (id, _, _) = await InviteWithBudgetsAsync(admin, "New Person", given);

        var renewed = await admin.PostAsJsonAsync($"/api/users/invites/{id}/renew", new { currentPassword = AdminPassword });
        var body = (await renewed.Content.ReadFromJsonAsync<InviteEndpoints.CreatedInviteResponse>())!;
        Assert.Equal([given], body.Invite.BudgetIds);
        var token = body.Token;

        var joiner = app.Client();
        Assert.Equal(HttpStatusCode.NoContent, (await Accept(joiner, token, "new.person")).StatusCode);
        Assert.Equal([given], (await BudgetsAsync(joiner)).Select(b => b.Id));
    }

    [Fact]
    public async Task Demoting_an_admin_deletes_their_invites_with_the_budgets_on_them()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var given = await BudgetKit.CreateBudgetAsync(admin, "Given");
        var otherId = await CreateUserAsync(admin, "admin.two", "admin-two-password", isAdmin: true);
        var other = await SignedInAsync(app, "admin.two", "admin-two-password");
        var response = await other.PostAsJsonAsync("/api/users/invites",
            new { displayName = "Their Invitee", isAdmin = false, currentPassword = "admin-two-password", budgetIds = new[] { given } });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.True(await app.Db(db => db.Set<InviteBudget>().AnyAsync(b => b.BudgetId == given)));

        Assert.Equal(HttpStatusCode.OK, (await PatchJson(admin, $"/api/users/{otherId}", new { isAdmin = false })).StatusCode);

        Assert.False(await app.Db(db => db.Set<Invite>().AnyAsync(i => i.CreatedByUserId == otherId)));
        Assert.False(await app.Db(db => db.Set<InviteBudget>().AnyAsync(b => b.BudgetId == given)));
    }

    [Fact]
    public async Task An_invite_whose_budget_is_deleted_as_it_is_accepted_asks_to_try_again_and_stays_usable()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var racing = await BudgetKit.CreateBudgetAsync(admin, "Racing");
        var (id, token, _) = await InviteWithBudgetsAsync(admin, "New Person", racing);

        var result = await WithRaceBeforeSaveAsync(app,
            async () => Assert.Equal(HttpStatusCode.NoContent, (await DeleteBudget(admin, racing, "Racing", AdminPassword)).StatusCode),
            service => service.CreateAccountAsync(id, InviteService.HashToken(token)!, "new.person", "New Person", "not-a-real-hash", identity: null, default));

        Assert.Equal(InviteOutcome.TryAgain, result.Outcome);
        Assert.False(await app.Db(db => db.Set<User>().AnyAsync(u => u.NormalisedUsername == "NEW.PERSON")));
        var joiner = app.Client();
        Assert.Equal(HttpStatusCode.NoContent, (await Accept(joiner, token, "new.person")).StatusCode);
        Assert.Empty(await BudgetsAsync(joiner));
    }
}
