using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Budgeting.Api.Assistant;
using Budgeting.Api.Auth;
using Budgeting.Api.Data;
using Budgeting.Api.Scheduled;
using Budgeting.Api.Tests.Auth;
using Budgeting.Api.Tests.Budgets;
using Budgeting.Api.Tests.Logging;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Budgeting.Api.Tests.Assistant.AssistantKit;

namespace Budgeting.Api.Tests.Assistant;

/// <summary>Making, changing and stopping the key, and which keys work (docs/SPEC.md 4.40).</summary>
public class AssistantKeyTests
{
    private static async Task<HttpStatusCode> PingAsync(HttpClient client, string key) => (await OlderAsync(client, key, "ping")).StatusCode;

    private static async Task<AssistantKey?> RowAsync(TestHost host, Guid? budgetId = null)
    {
        AssistantKey? row = null;
        var id = budgetId ?? TestHost.DefaultBudgetId;
        await host.WithDbAsync(async db => row = await db.Set<AssistantKey>().AsNoTracking().SingleOrDefaultAsync(k => k.BudgetId == id));
        return row;
    }

    private static bool SavesAKey(DbContext db) => db.ChangeTracker.Entries<AssistantKey>().Any(e => e.State is EntityState.Added or EntityState.Modified);

    private static bool DeletesAKey(DbContext db) => db.ChangeTracker.Entries<AssistantKey>().Any(e => e.State == EntityState.Deleted);

    [Fact]
    public async Task Off_until_a_key_is_made_then_on_shown_once_and_stored_only_as_a_hash()
    {
        using var host = new TestHost();
        var (adminId, admin) = await AdminAsync(host, "maker");
        var off = await ViewAsync(admin);
        Assert.Null(off["keyId"]);
        Assert.False((bool)off["includePayees"]!);
        Assert.Null(off["madeOn"]);
        Assert.Null(off["madeBy"]);
        Assert.Equal("http://localhost/mcp", (string?)off["address"]);
        Assert.Equal("computer", (string?)off["reach"]);

        var made = await MakeAsync(admin, new { includePayees = false, mayChange = false, currentPassword = Password });
        Assert.Equal("no-store", made.Headers.CacheControl?.ToString());
        var body = JsonNode.Parse(await made.Content.ReadAsStringAsync())!;
        var key = (string)body["key"]!;
        Assert.Matches("^assistant_[A-Za-z0-9_-]{43}$", key);
        Assert.StartsWith("maker.", (string)body["assistant"]!["madeBy"]!);
        Assert.Null(body["assistant"]!["lastUsedOn"]);

        Assert.DoesNotContain(key, await admin.GetStringAsync(Root()));
        var row = (await RowAsync(host))!;
        Assert.Equal((AssistantKeyText.Hash(key), adminId), (row.KeyHash, row.CreatedByUserId));
        Assert.DoesNotContain(key[AssistantKeyText.Prefix.Length..], System.Text.Json.JsonSerializer.Serialize(row));

        Assert.Equal(HttpStatusCode.OK, await PingAsync(Outside(host), key));
        Assert.Equal(host.Services.GetRequiredService<TimeProvider>().Today().ToString("yyyy-MM-dd"), (string?)(await ViewAsync(admin))["lastUsedOn"]);
    }

    [Fact]
    public async Task Making_a_key_and_turning_payees_on_need_a_fresh_sign_in_and_taking_away_does_not()
    {
        using var host = new TestHost();
        var (_, admin) = await AdminAsync(host);
        var refused = await MakeAsync(admin, new { includePayees = false, mayChange = false });
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal("password", (string?)JsonNode.Parse(await refused.Content.ReadAsStringAsync())!["freshSignIn"]);
        Assert.Null(await RowAsync(host));

        var (key, id) = await TurnOnAsync(admin);
        Assert.Equal(HttpStatusCode.Forbidden, (await MakeAsync(admin, new { replaces = id })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, await PingAsync(Outside(host), key));
        Assert.Equal(HttpStatusCode.Forbidden, (await PayeesAsync(admin, id, true)).StatusCode);
        Assert.False((await RowAsync(host))!.IncludePayees);

        Assert.True((bool)(await OkAsync(PayeesAsync(admin, id, true, Password)))["includePayees"]!);
        Assert.False((bool)(await OkAsync(PayeesAsync(admin, id, false)))["includePayees"]!);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync(Root())).StatusCode);
        Assert.Null(await RowAsync(host));
        Assert.Equal(HttpStatusCode.Unauthorized, await PingAsync(Outside(host), key));
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync(Root())).StatusCode);
    }

    [Fact]
    public async Task A_new_key_stops_the_old_one_keeps_what_it_may_read_and_starts_unused()
    {
        using var host = new TestHost();
        var (_, admin) = await AdminAsync(host);
        var (old, oldId) = await TurnOnAsync(admin, payees: true);
        await PingAsync(Outside(host), old);
        var (key, id) = await ReplaceAsync(admin, oldId);
        Assert.NotEqual(oldId, id);
        Assert.Equal(HttpStatusCode.Unauthorized, await PingAsync(Outside(host), old));
        var row = (await RowAsync(host))!;
        Assert.True(row.IncludePayees);
        Assert.Null(row.LastUsedOn);
        Assert.Equal(HttpStatusCode.OK, await PingAsync(Outside(host), key));

        // A request already under way on the old key never marks the new one as used.
        var stale = new AssistantKey { BudgetId = TestHost.DefaultBudgetId, KeyHash = AssistantKeyText.Hash(old) };
        await host.WithDbAsync(db => db.Set<AssistantKey>().ExecuteUpdateAsync(s => s.SetProperty(k => k.LastUsedOn, (DateOnly?)null)));
        await LastUsed.WriteAssistantTodayAsync(host.Services, stale, new DateOnly(2026, 12, 1));
        Assert.Null((await RowAsync(host))!.LastUsedOn);
    }

    [Fact]
    public async Task A_stale_page_changes_nothing()
    {
        using var host = new TestHost();
        var (_, a) = await AdminAsync(host, "a");
        var (_, b) = await AdminAsync(host, "b");

        // Shown nothing, but there is a key; shown a key, but it has gone or been replaced.
        var (first, firstId) = await TurnOnAsync(a, payees: true);
        await AssertChangedAsync(await MakeAsync(b, new { includePayees = true, currentPassword = Password }));
        var (second, secondId) = await ReplaceAsync(b, firstId);
        await AssertChangedAsync(await MakeAsync(a, new { replaces = firstId, currentPassword = Password }));
        await AssertChangedAsync(await PayeesAsync(a, firstId, false));
        await AssertChangedAsync(await PayeesAsync(a, null, true, Password));
        Assert.Equal((AssistantKeyText.Hash(second), true), ((await RowAsync(host))!.KeyHash, (await RowAsync(host))!.IncludePayees));

        // Payees turned off elsewhere stay off when a page that still shows them on makes a new key.
        await OkAsync(PayeesAsync(b, secondId, false));
        var (_, thirdId) = await ReplaceAsync(a, secondId);
        Assert.False((await RowAsync(host))!.IncludePayees);
        var both = await MakeAsync(a, new { replaces = thirdId, includePayees = true, currentPassword = Password });
        Assert.Equal(HttpStatusCode.BadRequest, both.StatusCode);
        Assert.Equal(thirdId, (await RowAsync(host))!.KeyId);

        await b.DeleteAsync(Root());
        await AssertChangedAsync(await MakeAsync(a, new { replaces = thirdId, currentPassword = Password }));
        await AssertChangedAsync(await PayeesAsync(a, thirdId, true, Password));
        Assert.Null(await RowAsync(host));
        Assert.Equal(HttpStatusCode.BadRequest, (await MakeAsync(a, new { currentPassword = Password })).StatusCode);
        Assert.NotEqual(first, second);
    }

    [Theory]
    [InlineData("make")]
    [InlineData("replace")]
    [InlineData("payees")]
    public async Task An_administrator_demoted_just_before_the_save_makes_and_widens_nothing(string change)
    {
        using var host = new TestHost();
        HttpResponseMessage? demotion = null;
        HttpClient? demoter = null;
        Guid acting = default;
        var armed = false;
        host.Interceptors.Add(new SaveHook(db => armed && SavesAKey(db), async () => demotion = await demoter!.PatchAsJsonAsync($"/api/users/{acting}", new { isAdmin = false })));
        (_, demoter) = await AdminAsync(host, "stays");
        HttpClient client;
        (acting, client) = await AdminAsync(host, "goes");
        Guid? keyId = change == "make" ? null : (await TurnOnAsync(demoter)).KeyId;
        var before = await RowAsync(host);

        armed = true;
        var answer = change switch
        {
            "make" => await MakeAsync(client, new { includePayees = true, mayChange = false, currentPassword = Password }),
            "replace" => await MakeAsync(client, new { replaces = keyId, currentPassword = Password }),
            _ => await PayeesAsync(client, keyId, true, Password),
        };
        Assert.Equal(HttpStatusCode.OK, demotion!.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, answer.StatusCode);
        Assert.Equal("Administrators changed", (string?)JsonNode.Parse(await answer.Content.ReadAsStringAsync())!["title"]);
        Assert.Equivalent(before, await RowAsync(host));
    }

    [Theory]
    [InlineData("demoted")]
    [InlineData("disabled")]
    public async Task A_key_goes_with_its_makers_admin_rights_and_stays_gone_when_they_come_back(string how)
    {
        using var host = new TestHost();
        var (_, stays) = await AdminAsync(host, "stays");
        var (goesId, goes) = await AdminAsync(host, "goes");
        var (key, _) = await TurnOnAsync(goes);
        object away = how == "demoted" ? new { isAdmin = false } : new { isDisabled = true };
        object back = how == "demoted" ? new { isAdmin = true, currentPassword = Password } : new { isDisabled = false, currentPassword = Password };
        Assert.Equal(HttpStatusCode.OK, (await stays.PatchAsJsonAsync($"/api/users/{goesId}", away)).StatusCode);
        Assert.Null(await RowAsync(host));
        Assert.Equal(HttpStatusCode.Unauthorized, await PingAsync(Outside(host), key));
        Assert.Equal(HttpStatusCode.OK, (await stays.PatchAsJsonAsync($"/api/users/{goesId}", back)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, await PingAsync(Outside(host), key));
        Assert.Null((await ViewAsync(stays))["keyId"]);
    }

    [Fact]
    public async Task A_key_left_behind_by_a_race_is_read_as_none_and_turn_on_replaces_it()
    {
        using var host = new TestHost();
        var (_, admin) = await AdminAsync(host);
        var (dead, deadId) = await TurnOnAsync(admin, payees: true);
        await host.WithDbAsync(db => db.Set<AssistantKey>().ExecuteUpdateAsync(s => s.SetProperty(k => k.CreatorEpoch, k => k.CreatorEpoch + 1)));
        Assert.Equal(HttpStatusCode.Unauthorized, await PingAsync(Outside(host), dead));
        var view = await ViewAsync(admin);
        Assert.Null(view["keyId"]);
        Assert.False((bool)view["includePayees"]!);
        await AssertChangedAsync(await PayeesAsync(admin, deadId, true, Password));
        await AssertChangedAsync(await MakeAsync(admin, new { replaces = deadId, currentPassword = Password }));

        var (key, _) = await TurnOnAsync(admin);
        Assert.Equal(HttpStatusCode.OK, await PingAsync(Outside(host), key));
        Assert.False((await RowAsync(host))!.IncludePayees);
    }

    [Fact]
    public async Task A_key_changed_while_its_maker_is_demoted_goes_and_one_made_by_someone_else_meanwhile_stays()
    {
        foreach (var byAnother in new[] { false, true })
        {
            using var host = new TestHost();
            HttpClient? other = null;
            Guid keyId = default;
            string? kept = null;
            host.Interceptors.Add(new SaveHook(DeletesAKey, async () =>
            {
                if (byAnother) kept = (await ReplaceAsync(other!, keyId)).Key;
                else await OkAsync(PayeesAsync(other!, keyId, false));
            }));
            (_, other) = await AdminAsync(host, "other");
            var (makerId, maker) = await AdminAsync(host, "maker");
            (_, keyId) = await TurnOnAsync(maker, payees: true);

            var demoted = await other.PatchAsJsonAsync($"/api/users/{makerId}", new { isAdmin = false });
            Assert.True(demoted.StatusCode == HttpStatusCode.OK, await demoted.Content.ReadAsStringAsync());
            var row = await RowAsync(host);
            if (byAnother) Assert.Equal(AssistantKeyText.Hash(kept!), row!.KeyHash);
            else Assert.Null(row);
        }
    }

    [Fact]
    public async Task Turning_off_wins_against_a_key_replaced_at_the_same_moment()
    {
        using var host = new TestHost();
        HttpClient? other = null;
        Guid keyId = default;
        string? made = null;
        host.Interceptors.Add(new SaveHook(DeletesAKey, async () => made = (await ReplaceAsync(other!, keyId)).Key));
        (_, other) = await AdminAsync(host, "other");
        var (_, admin) = await AdminAsync(host);
        (_, keyId) = await TurnOnAsync(admin);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync(Root())).StatusCode);
        Assert.Null(await RowAsync(host));
        Assert.Equal(HttpStatusCode.Unauthorized, await PingAsync(Outside(host), made!));
    }

    [Fact]
    public async Task Two_administrators_turning_it_on_or_changing_it_at_once_leave_one_change_and_one_409()
    {
        using var host = new TestHost();
        HttpClient? other = null;
        Func<Task> meanwhile = () => Task.CompletedTask;
        (_, other) = (Guid.Empty, null);
        var first = new SaveHook(SavesAKey, () => meanwhile());
        host.Interceptors.Add(first);
        (_, other) = await AdminAsync(host, "other");
        var (_, admin) = await AdminAsync(host);
        var winner = "";
        meanwhile = async () => winner = (await TurnOnAsync(other)).Key;
        await AssertChangedAsync(await MakeAsync(admin, new { includePayees = true, mayChange = false, currentPassword = Password }));
        Assert.True(first.Ran);
        var row = (await RowAsync(host))!;
        Assert.Equal((AssistantKeyText.Hash(winner), false), (row.KeyHash, row.IncludePayees));
    }

    [Fact]
    public async Task A_new_key_loses_to_payees_turned_off_just_before_its_save()
    {
        using var host = new TestHost();
        HttpClient? other = null;
        Guid keyId = default;
        var armed = false;
        host.Interceptors.Add(new SaveHook(db => armed && SavesAKey(db), async () => await OkAsync(PayeesAsync(other!, keyId, false))));
        (_, other) = await AdminAsync(host, "other");
        var (_, admin) = await AdminAsync(host);
        (_, keyId) = await TurnOnAsync(admin, payees: true);
        armed = true;
        await AssertChangedAsync(await MakeAsync(admin, new { replaces = keyId, currentPassword = Password }));
        var row = (await RowAsync(host))!;
        Assert.Equal((keyId, false), (row.KeyId, row.IncludePayees));
    }

    [Fact]
    public async Task Only_an_administrator_manages_it_and_a_budget_someone_may_not_see_answers_as_one_that_does_not_exist()
    {
        using var host = new TestHost();
        var editor = await BudgetKit.AddUserAsync(host.Services, "editor.only");
        await BudgetKit.GrantAsync(host.Services, editor, TestHost.DefaultBudgetId);
        var member = TestHost.As(host.CreateClient(), editor);
        foreach (var (method, path) in new[] { (HttpMethod.Get, ""), (HttpMethod.Post, "/key"), (HttpMethod.Put, "/payees"), (HttpMethod.Delete, "") })
        {
            HttpRequestMessage Request(Guid budgetId) => new(method, Root(budgetId) + path) { Content = method == HttpMethod.Get ? null : JsonContent.Create(new { includePayees = true }) };
            var refused = await member.SendAsync(Request(TestHost.DefaultBudgetId));
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            Assert.Contains("Only an administrator can manage the AI assistant.", await refused.Content.ReadAsStringAsync());
            var stranger = TestHost.As(host.CreateClient(), await BudgetKit.AddUserAsync(host.Services, $"stranger.{Guid.NewGuid().ToString("N")[..8]}"));
            Assert.Equal(await BudgetKit.RefusalAsync(await stranger.SendAsync(Request(Guid.NewGuid()))),
                await BudgetKit.RefusalAsync(await stranger.SendAsync(Request(TestHost.DefaultBudgetId))));
        }
        Assert.Null(await RowAsync(host));
    }

    [Fact]
    public async Task Deleting_the_budget_takes_its_key_and_leaves_the_others()
    {
        using var host = new TestHost();
        var (_, admin) = await AdminAsync(host);
        var other = await BudgetKit.CreateBudgetAsync(admin, "Goes");
        var (gone, _) = await TurnOnAsync(admin, budgetId: other);
        var (kept, _) = await TurnOnAsync(admin);
        Assert.Equal(HttpStatusCode.OK, await PingAsync(Outside(host), gone));
        var deleted = await admin.SendAsync(new HttpRequestMessage(HttpMethod.Delete, $"/api/budgets/{other}")
        {
            Content = JsonContent.Create(new { confirmName = "Goes", currentPassword = Password }),
        });
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Null(await RowAsync(host, other));
        Assert.Equal(HttpStatusCode.Unauthorized, await PingAsync(Outside(host), gone));
        Assert.Equal(HttpStatusCode.OK, await PingAsync(Outside(host), kept));
    }

    [Fact]
    public async Task Every_key_that_does_not_work_is_the_same_401_and_a_cookie_or_sign_in_is_no_key()
    {
        using var host = new TestHost();
        var (adminId, admin) = await AdminAsync(host);
        var (key, _) = await TurnOnAsync(admin);
        var outside = Outside(host);
        const string ping = """{"jsonrpc":"2.0","id":1,"method":"ping"}""";
        async Task<string> RefusedAsync(params (string, string)[] headers)
        {
            var response = await PostAsync(outside, null, ping, headers);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal("Bearer", response.Headers.WwwAuthenticate.ToString());
            return await BudgetKit.RefusalAsync(response);
        }

        var none = await RefusedAsync();
        Assert.Contains("This address needs a key that works", none);
        Assert.Equal(none, await RefusedAsync(("Authorization", "Bearer " + AssistantKeyText.New())));
        Assert.Equal(none, await RefusedAsync(("Authorization", "Bearer wrong")));
        Assert.Equal(none, await RefusedAsync(("Authorization", key)));
        Assert.Equal(none, await RefusedAsync(("Authorization", "Basic " + key)));
        Assert.Equal(none, await RefusedAsync(("Authorization", $"Bearer {key}, Bearer {key}")));
        Assert.Equal(none, await RefusedAsync(("Authorization", "Bearer " + key + "é")));
        Assert.Equal(none, await RefusedAsync((TestHost.UserHeader, adminId.ToString())));

        // Signed in as an administrator as well, a key still reads only its own budget and gets what any caller gets.
        var signedIn = await OlderAsync(admin, key, "tools/call", new { name = "list_accounts" });
        var plain = await OlderAsync(outside, key, "tools/call", new { name = "list_accounts" });
        Assert.Equal(await plain.Content.ReadAsStringAsync(), await signedIn.Content.ReadAsStringAsync());
        // The scheme's name is read whatever its case.
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(outside, null, ping, ("Authorization", "bearer " + key))).StatusCode);
    }

    [Fact]
    public async Task Nothing_of_the_key_is_ever_logged_and_each_change_and_read_is()
    {
        using var app = new LoggedApp(settings: ("LOG_LEVEL", "debug"));
        _ = app.Client();
        var id = await BudgetKit.AddUserAsync(app.Services, "log.admin", isAdmin: true, password: Password);
        var admin = TestHost.As(app.Client(), id);
        var (key, keyId) = await TurnOnAsync(admin);
        await OkAsync(PayeesAsync(admin, keyId, true, Password));
        var (next, _) = await ReplaceAsync(admin, keyId);
        var outside = app.Client();
        await CallAsync(outside, next, "search_transactions", new { search = "Argument Text" });
        await OlderAsync(outside, next, "tools/call", new { name = "Invented Tool" });
        Assert.Equal(HttpStatusCode.Unauthorized, await PingAsync(outside, key));
        await admin.DeleteAsync(Root());

        var everything = app.Logs.Everything;
        foreach (var secret in new[] { key, next, AssistantKeyText.Hash(key), AssistantKeyText.Hash(next), key[^20..], "Argument Text", "Invented Tool" })
            Assert.DoesNotContain(secret, everything, StringComparison.OrdinalIgnoreCase);
        Assert.Equal([false, true], app.Logs.Where("Assistant key made").Select(r => (bool)r["Replaced"]!));
        Assert.Equal("on", Assert.Single(app.Logs.Where("Assistant payees and notes changed"))["Payees"]);
        Assert.Single(app.Logs.Where("Assistant turned off"));
        Assert.Equal(["search_transactions", "(unknown)"], app.Logs.Where("Assistant read").Select(r => (string)r["Tool"]!));
        Assert.Contains(app.Logs.Where("Request refused"), r => (string?)r["Path"] == "/mcp" && (int?)r["Status"] == 401);
    }

    [Theory]
    [InlineData("http", "127.0.0.1:5080", "computer", AssistantAddress.ComputerWords)]
    [InlineData("http", "[::1]:5080", "computer", AssistantAddress.ComputerWords)]
    [InlineData("https", "budget.localhost", "computer", AssistantAddress.ComputerWords)]
    [InlineData("http", "192.168.1.20:8080", "network", AssistantAddress.NetworkWords)]
    [InlineData("https", "10.1.2.3", "network", AssistantAddress.NetworkWords)]
    [InlineData("http", "server", "network", AssistantAddress.NetworkWords)]
    [InlineData("http", "budget.example.net", "http", AssistantAddress.HttpWords)]
    [InlineData("http", "budget.example.net:443", "http", AssistantAddress.HttpWords)]
    [InlineData("https", "budget.example.net:8443", "http", AssistantAddress.HttpWords)]
    [InlineData("https", "budget.example.net", "internet", AssistantAddress.InternetWords)]
    [InlineData("https", "budget.example.net:443", "internet", AssistantAddress.InternetWords)]
    public void The_address_says_only_what_can_be_told_from_it(string scheme, string host, string reach, string words)
    {
        var http = new DefaultHttpContext();
        (http.Request.Scheme, http.Request.Host, http.Request.PathBase) = (scheme, new HostString(host), "/money");
        var judged = AssistantAddress.ReachOf(http.Request);
        Assert.Equal((reach, words, $"{scheme}://{host}/money/mcp"), (judged.ToString().ToLowerInvariant(), AssistantAddress.Words(judged), AssistantAddress.Of(http.Request)));
    }

    [Fact]
    public async Task A_read_only_request_cannot_save_anything()
    {
        using var host = new TestHost();
        await using var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<CurrentBudget>().SetReadOnly(TestHost.DefaultBudgetId);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(0, await db.SaveChangesAsync()); // nothing to write is nothing refused
        (await db.Set<Budgeting.Api.Budgets.Budget>().SingleAsync()).Name = "Changed";
        Assert.Equal("This request may only read the budget.", (await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync())).Message);
        Assert.Throws<InvalidOperationException>(() => db.SaveChanges());
        db.ChangeTracker.AutoDetectChangesEnabled = false;
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
    }
}
