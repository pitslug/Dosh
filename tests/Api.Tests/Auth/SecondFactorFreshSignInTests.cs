using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Budgeting.Api.Auth;
using Microsoft.EntityFrameworkCore;
using static Budgeting.Api.Tests.Auth.AuthTestKit;
using static Budgeting.Api.Tests.Auth.SecondFactorKit;

namespace Budgeting.Api.Tests.Auth;

/// <summary>
/// A fresh sign-in for someone with two-step sign-in on (docs/SPEC.md 4.45): the code from the header, never the password
/// alone, at every endpoint that asks for one.
/// </summary>
public class SecondFactorFreshSignInTests
{
    private const string NeedsCode = "Enter the code from your authenticator app to make this change.";
    private const string NeedsBoth = "Enter your current password and the code from your authenticator app to make this change.";
    private const string WrongWords = "That code is not right. Codes change every 30 seconds and work once.";
    private const string UnreadableWords =
        "Codes from your authenticator app cannot be checked: this server has lost the key that protects them. Use a backup code, or ask an administrator to turn two-step sign-in off.";

    /// <summary>One request that reaches the fresh sign-in of the method it is named for, when made with the right password alone.</summary>
    private sealed record Caller(string Method, FreshStrength Strength, HttpMethod Http, Func<World, string> Path, Func<World, object> Body);

    /// <summary>What the requests need to exist: another person linked to nothing, an invite, a budget, an assistant's key.</summary>
    private sealed record World(Guid AdminId, Guid MemberId, Guid InviteId, Guid BudgetId, Guid PlainKeyId, Guid PlainKeyBudgetId, Guid PayeesKeyId, Guid PayeesKeyBudgetId);

    /// <summary>A change that asks for the code alone.</summary>
    private static readonly object SomeInvite = new { displayName = "Someone", isAdmin = false };

    private static readonly HttpMethod Post = HttpMethod.Post, Put = HttpMethod.Put, Patch = HttpMethod.Patch, Delete = HttpMethod.Delete;

    private static readonly Caller[] Callers =
    [
        new("AssistantEndpoints.MakeAsync", FreshStrength.Fresh, Post, w => $"/api/budgets/{w.BudgetId}/assistant/key",
            _ => new { includePayees = false, mayChange = false, currentPassword = AdminPassword }),
        new("AssistantEndpoints.SetPayeesAsync", FreshStrength.Fresh, Put, w => $"/api/budgets/{w.PlainKeyBudgetId}/assistant/payees",
            w => new { keyId = w.PlainKeyId, includePayees = true, currentPassword = AdminPassword }),
        new("AssistantEndpoints.SetChangesAsync", FreshStrength.Fresh, Put, w => $"/api/budgets/{w.PayeesKeyBudgetId}/assistant/changes",
            w => new { keyId = w.PayeesKeyId, mayChange = true, currentPassword = AdminPassword }),
        new("AuthEndpoints.UpdateMeAsync", FreshStrength.Both, Patch, _ => "/api/auth/me", _ => new { password = "another-likes-limes-2", currentPassword = AdminPassword }),
        new("BankFeedEndpoints.PostKeysAsync", FreshStrength.Fresh, Post, _ => "/api/bank-feed/keys", _ => new { replace = false, currentPassword = AdminPassword }),
        new("BudgetsFeature.DeleteAsync", FreshStrength.Fresh, Delete, w => $"/api/budgets/{w.BudgetId}", _ => new { confirmName = "Spare budget", currentPassword = AdminPassword }),
        new("BudgetsFeature.SetUserBudgetsAsync", FreshStrength.Fresh, Put, w => $"/api/users/{w.MemberId}/budgets",
            w => new { budgets = new[] { new { budgetId = w.BudgetId, access = "edit" } }, currentPassword = AdminPassword }),
        new("InviteEndpoints.CreateAsync", FreshStrength.Fresh, Post, _ => "/api/users/invites", _ => new { displayName = "Someone", isAdmin = false, currentPassword = AdminPassword }),
        new("InviteEndpoints.RenewAsync", FreshStrength.Fresh, Post, w => $"/api/users/invites/{w.InviteId}/renew", _ => new { currentPassword = AdminPassword }),
        new("OidcLinkEndpoints.LinkStartAsync", FreshStrength.Fresh, Post, _ => "/api/auth/oidc/link/start", _ => new { currentPassword = AdminPassword }),
        new("OidcLinkEndpoints.UnlinkAsync", FreshStrength.Fresh, Post, _ => "/api/auth/oidc/unlink", _ => new { currentPassword = AdminPassword }),
        new("SecondFactorEndpoints.NewBackupCodesAsync", FreshStrength.Both, Post, _ => Base + "/backup-codes", _ => new { currentPassword = AdminPassword }),
        new("SecondFactorEndpoints.OffAsync", FreshStrength.Both, Post, _ => Base + "/off", _ => new { currentPassword = AdminPassword }),
        new("SecondFactorEndpoints.OffForAsync", FreshStrength.Fresh, Post, w => $"/api/users/{w.MemberId}/second-factor/off", _ => new { currentPassword = AdminPassword }),
        new("SignInSettingsEndpoints.PutAsync", FreshStrength.Fresh, Put, _ => "/api/auth/settings", _ => new { oidc = new { autoCreate = true }, currentPassword = AdminPassword }),
        new("UserEndpoints.CreateAsync", FreshStrength.Fresh, Post, _ => "/api/users",
            _ => new { username = "newcomer", displayName = "Newcomer", password = "newcomer-likes-limes-1", currentPassword = AdminPassword }),
        new("UserEndpoints.UpdateAsync", FreshStrength.Fresh, Patch, w => $"/api/users/{w.MemberId}", _ => new { isAdmin = true, currentPassword = AdminPassword }),
        new("UserEndpoints.UpdateAsync", FreshStrength.Both, Patch, w => $"/api/users/{w.AdminId}", _ => new { password = "another-likes-limes-2", currentPassword = AdminPassword }),
    ];

    /// <summary>The one caller that is never reached with two-step sign-in on: Start answers 409 first.</summary>
    private const string OnlyWhileOff = "SecondFactorEndpoints.StartAsync Fresh";

    private static string SourceRoot() => Path.Combine(BankFeed.BankFeedApp.RepoRoot(), "src", "Api");

    /// <summary>Every method in <c>src/Api</c>, as (file.method, its text from its declaration to the next one's).</summary>
    private static IEnumerable<(string Name, string Text)> Methods(string mark) =>
        from file in Directory.EnumerateFiles(SourceRoot(), "*.cs", SearchOption.AllDirectories)
        where !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
        let text = File.ReadAllText(file)
        where text.Contains(mark, StringComparison.Ordinal)
        let starts = Regex.Matches(text, @"^    (?:private|internal|public|protected)[^=;\r\n]*?\b(\w+)(?:<\w+>)?\(", RegexOptions.Multiline).ToList()
        from i in Enumerable.Range(0, starts.Count)
        let end = i + 1 < starts.Count ? starts[i + 1].Index : text.Length
        select ($"{Path.GetFileNameWithoutExtension(file)}.{starts[i].Groups[1].Value}", text[starts[i].Index..end]);

    private static readonly Regex Asks = new(@"(?:\bRequireFreshSignInAsync|\bfresh\.RequireAsync)\((?<args>http,[^;{]*?)\) is \{ \} \w+\)", RegexOptions.Singleline);

    [Fact]
    public void Every_caller_of_the_fresh_sign_in_names_its_strength_and_is_tried_here()
    {
        var found = new List<string>();
        var calls = 0;
        foreach (var (name, text) in Methods("RequireAsync(").Concat(Methods("RequireFreshSignInAsync(")).DistinctBy(m => m.Name))
        {
            calls += Regex.Count(text, @"\bRequireFreshSignInAsync\(http|\bfresh\.RequireAsync\(http");
            foreach (Match ask in Asks.Matches(text))
            {
                var strengths = Regex.Matches(ask.Groups["args"].Value, @"FreshStrength\.(Fresh|Both)\b").Select(m => m.Groups[1].Value).ToList();
                Assert.True(strengths.Count > 0, $"{name} names no strength.");
                found.AddRange(strengths.Select(s => $"{name} {s}"));
            }
        }
        // One call is the shared helper's own hand-over, which passes on the strength it is given.
        Assert.Equal(found.Select(f => f[..f.IndexOf(' ')]).Distinct().Count() + 1, calls);
        Assert.Equal(Callers.Select(c => $"{c.Method} {c.Strength}").Append(OnlyWhileOff).Order(StringComparer.Ordinal), found.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void No_caller_asks_inside_a_transaction()
    {
        foreach (var (name, text) in Methods("RequireAsync(").Concat(Methods("RequireFreshSignInAsync(")).DistinctBy(m => m.Name))
        {
            var asks = Asks.Matches(text);
            if (asks.Count == 0) continue;
            var opens = Regex.Match(text, @"BeginTransaction|Serialisable");
            Assert.True(!opens.Success || opens.Index > asks[^1].Index, $"{name} asks for a fresh sign-in after it opens a transaction.");
        }
        // The same for a code spent at sign-in.
        var login = Methods("SpendAsync(").Single(m => m.Name == "AuthEndpoints.LoginAsync").Text;
        Assert.DoesNotMatch("BeginTransaction|Serialisable", login);
    }

    [Fact]
    public void Codes_are_spent_only_at_sign_in_and_by_the_fresh_sign_in() =>
        Assert.Equal(["AuthEndpoints.LoginAsync", "FreshSignIn.JudgeCodeAsync"],
            Methods(".SpendAsync(").Where(m => m.Text.Contains(".SpendAsync(", StringComparison.Ordinal)).Select(m => m.Name).Distinct().Order(StringComparer.Ordinal));

    /// <summary>Every way a session starts, and why it needs no code beyond the one <c>LoginAsync</c> asks for.</summary>
    [Fact]
    public void A_session_starts_only_where_it_does_today()
    {
        Dictionary<string, string> why = new()
        {
            ["AuthEndpoints.SetupAsync 1"] = "the first account is new, so it has no two-step sign-in",
            ["AuthEndpoints.LoginAsync 1"] = "asks for the code itself",
            ["InviteService.CreateAccountAsync 1"] = "an accepted invite makes a new account",
            ["OidcAccountService.ResolveAsync 2"] = "single sign-on: the provider has its own second step",
            ["OidcAccountService.SignInExistingAsync 1"] = "single sign-on: the provider has its own second step",
        };
        var found = Methods("SessionStore.Start(").Select(m => (m.Name, Count: Regex.Count(m.Text, @"SessionStore\.Start\("))).Where(m => m.Count > 0).Select(m => $"{m.Name} {m.Count}");
        Assert.Equal(why.Keys.Order(StringComparer.Ordinal), found.Order(StringComparer.Ordinal));
    }

    public static TheoryData<int, string> EveryCaller()
    {
        var data = new TheoryData<int, string>();
        for (var i = 0; i < Callers.Length; i++) data.Add(i, $"{Callers[i].Method} {Callers[i].Strength}");
        return data;
    }

    /// <summary>An instance where every caller's request would go through but for the fresh sign-in.</summary>
    private static async Task<(AuthApp App, HttpClient Admin, Phone Phone, World World)> WorldAsync(string method)
    {
        var (app, admin, clock) = await StartAsync();
        await app.SetRowsAsync((AuthSettingKeys.OidcIssuer, StubProvider.Issuer), (AuthSettingKeys.OidcClientId, StubProvider.ClientId));
        var adminId = await SessionKit.UserIdAsync(app, AdminUsername);
        var memberId = await CreateUserAsync(admin, MemberName, MemberPassword);
        var member = app.Client();
        await Login(member, MemberName, MemberPassword);
        await TurnOnAsync(member, clock, MemberPassword);
        var (inviteId, _) = await InviteKit.CreateInviteAsync(admin);
        var (spare, plain, payees) = (await BudgetAsync("Spare budget"), await BudgetAsync("Plain key"), await BudgetAsync("Payees key"));
        var (plainKey, payeesKey) = (await KeyAsync(plain, false), await KeyAsync(payees, true));
        if (method == "OidcLinkEndpoints.UnlinkAsync")
            await app.Db(async db =>
            {
                var user = await db.Set<User>().SingleAsync(u => u.Id == adminId);
                (user.OidcIssuer, user.OidcSubject) = (StubProvider.Issuer, "admin-subject");
                await db.SaveChangesAsync();
            });
        var phone = await TurnOnAsync(admin, clock);
        return (app, admin, phone, new World(adminId, memberId, inviteId, spare, plainKey, plain, payeesKey, payees));

        async Task<Guid> BudgetAsync(string name) => (Guid)(await JsonAsync(await PostJson(admin, "/api/budgets", new { name })))["id"]!;
        async Task<Guid> KeyAsync(Guid budgetId, bool includePayees)
        {
            var made = await JsonAsync(await PostJson(admin, $"/api/budgets/{budgetId}/assistant/key", new { includePayees, mayChange = false, currentPassword = AdminPassword }));
            return (Guid)made["assistant"]!["keyId"]!;
        }
    }

    [Theory]
    [MemberData(nameof(EveryCaller))]
    public async Task The_right_password_alone_is_refused_and_the_code_makes_the_change(int index, string caller)
    {
        var (_, strength, http, path, body) = Callers[index];
        var (app, admin, phone, world) = await WorldAsync(Callers[index].Method);
        await using var _app = app;
        var version = (int)(await JsonAsync(await admin.GetAsync("/api/auth/settings")))["version"]!;
        Task<HttpResponseMessage> Ask(string? code) => SendAsync(admin, http, path(world), WithVersion(body(world)), code);
        object WithVersion(object sent) => caller.StartsWith("SignInSettings", StringComparison.Ordinal) ? new { oidc = new { autoCreate = true }, currentPassword = AdminPassword, version } : sent;

        await AssertRefusedAsync(await Ask(null), HttpStatusCode.Forbidden, null, strength == FreshStrength.Both ? NeedsBoth : NeedsCode,
            strength == FreshStrength.Both ? "password_and_code" : "code");
        await AssertRefusedAsync(await Ask(phone.Wrong()), HttpStatusCode.Forbidden, "second_factor_wrong", WrongWords,
            strength == FreshStrength.Both ? "password_and_code" : "code");

        var done = await Ask(phone.Next());
        Assert.True(done.IsSuccessStatusCode, $"{caller}: {(int)done.StatusCode} {await done.Content.ReadAsStringAsync()}");
    }

    [Fact]
    public async Task Changing_your_own_password_judges_the_password_first_so_a_wrong_one_spends_no_code()
    {
        var (app, admin, phone, _) = await StartWithItOnAsync();
        await using var _app = app;
        var code = phone.Next();
        await AssertRefusedAsync(await SendAsync(admin, HttpMethod.Patch, "/api/auth/me", new { password = "another-likes-limes-2", currentPassword = "wrong-password" }, code),
            HttpStatusCode.Forbidden, null, "That is not your current password.", "password_and_code");
        await AssertRefusedAsync(await SendAsync(admin, HttpMethod.Patch, "/api/auth/me", new { password = "another-likes-limes-2" }, code),
            HttpStatusCode.Forbidden, null, NeedsBoth, "password_and_code");
        Assert.Equal(HttpStatusCode.OK,
            (await SendAsync(admin, HttpMethod.Patch, "/api/auth/me", new { password = "another-likes-limes-2", currentPassword = AdminPassword }, code)).StatusCode);
    }

    [Fact]
    public async Task A_code_spent_by_a_request_that_is_then_refused_is_refused_when_sent_again()
    {
        var (app, admin, phone, _) = await StartWithItOnAsync();
        await using var _app = app;
        var code = phone.Next();
        var body = new { username = AdminUsername, displayName = "Twin", password = "twin-likes-limes-1" };
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(admin, HttpMethod.Post, "/api/users", body, code)).StatusCode); // the username is in use
        await AssertRefusedAsync(await SendAsync(admin, HttpMethod.Post, "/api/users", body with { username = "twin.two" }, code),
            HttpStatusCode.Forbidden, "second_factor_wrong", WrongWords, "code");
    }

    [Fact]
    public async Task A_backup_code_is_a_fresh_sign_in_too_once()
    {
        var (app, admin, phone, _) = await StartWithItOnAsync();
        await using var _app = app;
        var body = new { displayName = "Someone", isAdmin = false };
        Assert.Equal(HttpStatusCode.Created, (await SendAsync(admin, HttpMethod.Post, "/api/users/invites", body, phone.BackupCodes[0])).StatusCode);
        await AssertRefusedAsync(await SendAsync(admin, HttpMethod.Post, "/api/users/invites", body, phone.BackupCodes[0]),
            HttpStatusCode.Forbidden, "second_factor_wrong", WrongWords, "code");
    }

    [Fact]
    public async Task An_unreadable_secret_is_refused_with_words_that_say_so()
    {
        var (app, admin, phone, _) = await StartWithItOnAsync();
        await using var _app = app;
        await LoseTheKeysAsync(app);
        await AssertRefusedAsync(await SendAsync(admin, HttpMethod.Post, "/api/users/invites", SomeInvite, code: phone.Next()),
            HttpStatusCode.Forbidden, "second_factor_unreadable", UnreadableWords, "code");
    }

    [Fact]
    public async Task Codes_in_the_header_are_limited_by_address_too_and_use_up_none_of_the_tries_for_the_password()
    {
        var (app, admin, phone, _) = await StartWithItOnAsync();
        await using var _app = app;
        for (var i = 0; i < 19; i++) await SendAsync(admin, HttpMethod.Post, "/api/users/invites", SomeInvite, code: "0000-0000-0000-0000", from: "203.0.113.7");
        Assert.Equal(HttpStatusCode.NoContent, (await LoginAsync(app, phone.Next(), from: "203.0.113.7")).StatusCode); // the twentieth from there
        await AssertRefusedAsync(await SendAsync(admin, HttpMethod.Post, "/api/users/invites", SomeInvite, code: phone.Next(), from: "203.0.113.7"), HttpStatusCode.TooManyRequests, null);
        Assert.Equal(HttpStatusCode.Created, (await SendAsync(admin, HttpMethod.Post, "/api/users/invites", SomeInvite, code: phone.Now, from: "198.51.100.9")).StatusCode); // not spent by the refusal
    }

    [Fact]
    public async Task Too_many_wrong_codes_name_the_same_boxes_as_a_wrong_one_does()
    {
        const string codeAlone = "Too many wrong codes. Use a backup code, or try again later. If you did not enter them, someone may be using your account: sign out everywhere and change your password.";
        const string tries = "Too many wrong codes. Use a backup code, or try again later. If you did not enter them, someone knows your password: change it.";
        var (app, admin, phone, _) = await StartWithItOnAsync();
        await using var _app = app;
        for (var i = 0; i < CodeThrottle.MaxWrong; i++) await SendAsync(admin, HttpMethod.Post, "/api/users/invites", SomeInvite, code: phone.Wrong());
        await AssertRefusedAsync(await SendAsync(admin, HttpMethod.Post, "/api/users/invites", SomeInvite, code: phone.Next()),
            HttpStatusCode.TooManyRequests, "second_factor_tries", codeAlone, "code");
        await AssertRefusedAsync(await SendAsync(admin, HttpMethod.Post, Base + "/off", new { currentPassword = AdminPassword }, phone.Now),
            HttpStatusCode.TooManyRequests, "second_factor_tries", tries, "password_and_code");
    }

    [Theory]
    [InlineData(65)]
    [InlineData(4000)]
    public async Task A_long_header_is_only_a_wrong_code(int length)
    {
        var (app, admin, _, _) = await StartWithItOnAsync();
        await using var _app = app;
        await AssertRefusedAsync(await SendAsync(admin, HttpMethod.Post, "/api/users/invites", SomeInvite, code: new string('1', length)),
            HttpStatusCode.Forbidden, "second_factor_wrong", WrongWords, "code");
    }

    [Fact]
    public async Task With_password_sign_in_off_the_provider_is_the_fresh_sign_in_and_no_code_is_asked_for()
    {
        var (app, admin, phone, _) = await StartWithItOnAsync();
        await using var _app = app;
        await app.SetRowsAsync((AuthSettingKeys.OidcIssuer, StubProvider.Issuer), (AuthSettingKeys.OidcClientId, StubProvider.ClientId), (AuthSettingKeys.PasswordEnabled, "false"));

        Assert.Equal("unavailable", (await StateAsync(admin)).State);
        await AssertRefusedAsync(await SendAsync(admin, HttpMethod.Post, "/api/users/invites", new { displayName = "Someone", isAdmin = false }, phone.Next()),
            HttpStatusCode.Forbidden, null, freshSignIn: "oidc");

        await app.SetRowsAsync((AuthSettingKeys.PasswordEnabled, "true"));
        Assert.Equal(("on", 10), await StateAsync(admin)); // kept, and it applies again
        await AssertRefusedAsync(await LoginAsync(app), HttpStatusCode.Unauthorized, "second_factor_needed");
    }

    [Fact]
    public async Task Someone_with_it_off_proves_themselves_with_the_password_whatever_the_header_says()
    {
        var (app, admin, _) = await StartAsync();
        await using var _app = app;
        await AssertRefusedAsync(await SendAsync(admin, HttpMethod.Patch, "/api/auth/me", new { password = "another-likes-limes-2" }, "123456"),
            HttpStatusCode.Forbidden, null, "Enter your current password to make this change.", "password");
        Assert.Equal(HttpStatusCode.OK,
            (await SendAsync(admin, HttpMethod.Patch, "/api/auth/me", new { password = "another-likes-limes-2", currentPassword = AdminPassword }, "123456")).StatusCode);
    }
}
