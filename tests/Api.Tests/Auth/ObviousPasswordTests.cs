using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Budgeting.Api.Auth;
using static Budgeting.Api.Tests.Auth.AuthTestKit;

namespace Budgeting.Api.Tests.Auth;

/// <summary>
/// A password anyone would try first is refused wherever one is set, and never where one is checked (docs/SPEC.md 4.1).
/// The table of cases is the web client's fixtures' own, so both copies of the rule answer it.
/// </summary>
public class ObviousPasswordTests
{
    private const string Username = "robin.wattle";
    private const string DisplayName = "Robin Wattle";
    private const string Obvious = "Password2026!";
    private const string Good = "seven-crates-of-limes";

    private static JsonElement Table()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Budgeting.sln"))) dir = dir.Parent;
        using var file = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir!.FullName, "src", "web", "src", "api", "fixtures", "obviousPasswords.cases.json")));
        return file.RootElement.Clone();
    }

    public static TheoryData<string, string?> Cases()
    {
        var cases = new TheoryData<string, string?>();
        foreach (var one in Table().GetProperty("cases").EnumerateArray()) cases.Add(one.GetProperty("password").GetString()!, one.GetProperty("why").GetString());
        return cases;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Each_case_is_judged_as_the_table_says(string password, string? why)
    {
        Assert.Equal(why is null ? null : Table().GetProperty("words").GetProperty(why).GetString(), ObviousPasswords.Why(password, Username, DisplayName));
    }

    [Fact]
    public void A_name_is_only_a_reason_for_the_person_it_belongs_to()
    {
        Assert.Null(ObviousPasswords.Why("robin.wattle", "sam.quoll", "Sam Quoll"));
        Assert.Equal(ObviousPasswords.Name, ObviousPasswords.Why("samquoll-1", "s.q", "Sam Quoll"));
        Assert.Null(ObviousPasswords.Why("8274019365s", "s", "Q"));
        Assert.Null(ObviousPasswords.Why("mangoes-9", null, null));
    }

    [Fact]
    public void The_length_is_judged_first_and_the_longest_password_is_judged_at_once()
    {
        Assert.Equal("Use a password of at least 10 characters.", UsernameRules.ValidateNewPassword("password1", Username, DisplayName));
        Assert.Equal(ObviousPasswords.Repeat, UsernameRules.ValidateNewPassword(new string('a', UsernameRules.MaxPasswordLength), Username, DisplayName));
        Assert.Null(UsernameRules.ValidateNewPassword(Good, Username, DisplayName));
    }

    private static async Task AssertRefusedAsync(HttpResponseMessage response, string words = ObviousPasswords.Word)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(words, (string?)JsonNode.Parse(await response.Content.ReadAsStringAsync())!["detail"]);
    }

    [Fact]
    public async Task Set_up_refuses_an_obvious_first_password_and_makes_nobody()
    {
        await using var app = AuthApp.Start();
        var client = app.Client();
        Task<HttpResponseMessage> SetUp(string password) => client.PostAsJsonAsync("/api/auth/setup", new { username = Username, displayName = DisplayName, password });

        await AssertRefusedAsync(await SetUp(Obvious));
        await AssertRefusedAsync(await SetUp("wattle20261"), ObviousPasswords.Name);
        Assert.Equal(HttpStatusCode.NoContent, (await SetUp(Good)).StatusCode);
    }

    [Fact]
    public async Task Creating_a_person_and_setting_their_password_refuse_an_obvious_one()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        Task<HttpResponseMessage> Create(string password) =>
            admin.PostAsJsonAsync("/api/users", new { username = Username, displayName = DisplayName, password, isAdmin = false, currentPassword = AdminPassword });

        await AssertRefusedAsync(await Create(Obvious));
        await AssertRefusedAsync(await Create("robin-2026-1"), ObviousPasswords.Name);
        var created = await Create(Good);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (string?)JsonNode.Parse(await created.Content.ReadAsStringAsync())!["id"];

        Task<HttpResponseMessage> Set(object body) => admin.PatchAsJsonAsync($"/api/users/{id}", body);
        await AssertRefusedAsync(await Set(new { password = Obvious, currentPassword = AdminPassword }));
        await AssertRefusedAsync(await Set(new { password = "wattle20261", currentPassword = AdminPassword }), ObviousPasswords.Name);
        // The name being given in the same request counts, not the one it replaces.
        await AssertRefusedAsync(await Set(new { password = "numbat-2026", displayName = "Numbat", currentPassword = AdminPassword }), ObviousPasswords.Name);
        Assert.Equal(HttpStatusCode.OK, (await Set(new { password = "nine-crates-of-limes", currentPassword = AdminPassword })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Login(app.Client(), Username, "nine-crates-of-limes")).StatusCode);
    }

    [Fact]
    public async Task Changing_your_own_password_refuses_an_obvious_one()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        Task<HttpResponseMessage> Change(object body) => admin.PatchAsJsonAsync("/api/auth/me", body);

        await AssertRefusedAsync(await Change(new { password = Obvious, currentPassword = AdminPassword }));
        await AssertRefusedAsync(await Change(new { password = "admin.one.1", currentPassword = AdminPassword }), ObviousPasswords.Name);
        await AssertRefusedAsync(await Change(new { password = "numbat-2026", displayName = "Numbat", currentPassword = AdminPassword }), ObviousPasswords.Name);
        Assert.Equal(HttpStatusCode.NoContent, (await Login(app.Client(), AdminUsername, AdminPassword)).StatusCode);
    }

    [Fact]
    public async Task Accepting_an_invite_refuses_an_obvious_password_and_leaves_the_invite_usable()
    {
        await using var app = AuthApp.Start();
        var admin = app.Client();
        await AuthApp.SetUpAdminAsync(admin);
        var (_, token) = await InviteKit.CreateInviteAsync(admin, "Robin Wattle");

        await AssertRefusedAsync(await InviteKit.Accept(app.Client(), token, "r.w", Obvious));
        // The invite's own name counts when the person gives none.
        await AssertRefusedAsync(await InviteKit.Accept(app.Client(), token, "r.w", "wattle20261"), ObviousPasswords.Name);
        await AssertRefusedAsync(await InviteKit.Accept(app.Client(), token, "r.w", "numbat-2026", "Numbat"), ObviousPasswords.Name);
        Assert.Equal(HttpStatusCode.NoContent, (await InviteKit.Accept(app.Client(), token, "r.w", Good)).StatusCode);
    }

    [Fact]
    public async Task A_password_from_before_the_rule_still_signs_in_and_still_proves_who_you_are()
    {
        await using var app = AuthApp.Start();
        await AuthApp.SetUpAdminAsync(app.Client());
        await app.Db(async db =>
        {
            var user = db.Set<User>().Single(u => u.Username == AdminUsername);
            user.ChangePassword(app.Service<PasswordHasher>().Hash(Obvious));
            await db.SaveChangesAsync();
        });
        var admin = app.Client();

        Assert.Equal(HttpStatusCode.NoContent, (await Login(admin, AdminUsername, Obvious)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PatchAsJsonAsync("/api/auth/me", new { password = Good, currentPassword = Obvious })).StatusCode);
    }
}
