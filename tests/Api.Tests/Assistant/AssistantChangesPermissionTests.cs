using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Budgeting.Api.Assistant;
using Budgeting.Api.Tests.Auth;
using Budgeting.Api.Tests.Logging;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using static Budgeting.Api.Tests.Assistant.AssistantKit;

namespace Budgeting.Api.Tests.Assistant;

/// <summary>Letting the assistant categorise and approve (docs/SPEC.md 4.42, "The permission"): <c>MayChange</c> and its rules.</summary>
public class AssistantChangesPermissionTests
{
    private static Task<HttpResponseMessage> ChangesAsync(HttpClient admin, Guid? keyId, bool mayChange, string? password = null) =>
        admin.PutAsJsonAsync(Root() + "/changes", new { keyId, mayChange, currentPassword = password });

    private static async Task<AssistantKey?> RowAsync(TestHost host)
    {
        AssistantKey? row = null;
        await host.WithDbAsync(async db => row = await db.Set<AssistantKey>().AsNoTracking().SingleOrDefaultAsync(k => k.BudgetId == TestHost.DefaultBudgetId));
        return row;
    }

    private static async Task<Guid> OnWithPayeesAsync(HttpClient admin, bool mayChange)
    {
        var made = await OkAsync(MakeAsync(admin, new { includePayees = true, mayChange, currentPassword = Password }));
        return made["assistant"]!["keyId"]!.GetValue<Guid>();
    }

    private static async Task AssertBadAsync(HttpResponseMessage response) =>
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");

    [Fact]
    public async Task Making_a_key_takes_may_change_exactly_when_it_takes_payees_and_a_new_key_keeps_the_stored_setting()
    {
        using var host = new TestHost();
        var (_, admin) = await AdminAsync(host);

        await AssertBadAsync(await MakeAsync(admin, new { includePayees = false, mayChange = true, currentPassword = Password }));
        await AssertBadAsync(await MakeAsync(admin, new { includePayees = true, currentPassword = Password }));
        Assert.Null(await RowAsync(host));

        var off = await OkAsync(MakeAsync(admin, new { includePayees = false, mayChange = false, currentPassword = Password }));
        Assert.False((bool)off["assistant"]!["mayChange"]!);
        await admin.DeleteAsync(Root());

        var keyId = await OnWithPayeesAsync(admin, mayChange: true);
        Assert.True((bool)(await ViewAsync(admin))["mayChange"]!);
        await AssertBadAsync(await MakeAsync(admin, new { replaces = keyId, mayChange = false, currentPassword = Password }));
        var (_, next) = await ReplaceAsync(admin, keyId);
        var row = (await RowAsync(host))!;
        Assert.Equal((next, true, true), (row.KeyId, row.IncludePayees, row.MayChange));

        Assert.True((bool)(await ViewAsync(admin))["mayChange"]!);
        await admin.DeleteAsync(Root());
        Assert.False((bool)(await ViewAsync(admin))["mayChange"]!);
    }

    [Fact]
    public async Task Turning_it_on_needs_payees_and_a_fresh_sign_in_and_turning_it_off_needs_neither()
    {
        using var host = new TestHost();
        var (_, admin) = await AdminAsync(host);
        var (_, keyId) = await TurnOnAsync(admin, payees: false);

        var refused = await ChangesAsync(admin, keyId, true, Password);
        var body = JsonNode.Parse(await refused.Content.ReadAsStringAsync())!;
        Assert.Equal((HttpStatusCode.Conflict, "assistant_needs_payees"), (refused.StatusCode, (string?)body["code"]));
        Assert.False((await RowAsync(host))!.MayChange);

        await OkAsync(PayeesAsync(admin, keyId, true, Password));
        var unproven = await ChangesAsync(admin, keyId, true);
        Assert.Equal(HttpStatusCode.Forbidden, unproven.StatusCode);
        Assert.Equal("password", (string?)JsonNode.Parse(await unproven.Content.ReadAsStringAsync())!["freshSignIn"]);
        Assert.False((await RowAsync(host))!.MayChange);

        Assert.True((bool)(await OkAsync(ChangesAsync(admin, keyId, true, Password)))["mayChange"]!);
        Assert.True((await RowAsync(host))!.MayChange);
        Assert.False((bool)(await OkAsync(ChangesAsync(admin, keyId, false)))["mayChange"]!);
        Assert.False((await RowAsync(host))!.MayChange);
        // Asking for what is already so changes nothing and asks for nothing.
        Assert.False((bool)(await OkAsync(ChangesAsync(admin, keyId, false)))["mayChange"]!);
        await AssertBadAsync(await admin.PutAsJsonAsync(Root() + "/changes", new { keyId }));
    }

    [Fact]
    public async Task Turning_payees_off_takes_the_permission_away_in_the_same_save()
    {
        using var host = new TestHost();
        var (_, admin) = await AdminAsync(host);
        var keyId = await OnWithPayeesAsync(admin, mayChange: true);

        var view = await OkAsync(PayeesAsync(admin, keyId, false));
        Assert.Equal((false, false), ((bool)view["includePayees"]!, (bool)view["mayChange"]!));
        var row = (await RowAsync(host))!;
        Assert.Equal((false, false), (row.IncludePayees, row.MayChange));
        // Turning payees back on does not bring it back.
        await OkAsync(PayeesAsync(admin, keyId, true, Password));
        Assert.False((await RowAsync(host))!.MayChange);
    }

    [Fact]
    public async Task A_stale_page_changes_nothing_by_naming_a_key_since_replaced_or_turned_off()
    {
        using var host = new TestHost();
        var (_, admin) = await AdminAsync(host);
        var keyId = await OnWithPayeesAsync(admin, mayChange: false);
        var (_, next) = await ReplaceAsync(admin, keyId);

        await AssertChangedAsync(await ChangesAsync(admin, keyId, true, Password));
        await AssertChangedAsync(await ChangesAsync(admin, null, true, Password));
        Assert.False((await RowAsync(host))!.MayChange);
        await OkAsync(ChangesAsync(admin, next, true, Password));
        await AssertChangedAsync(await ChangesAsync(admin, keyId, false));
        Assert.True((await RowAsync(host))!.MayChange);

        await admin.DeleteAsync(Root());
        await AssertChangedAsync(await ChangesAsync(admin, next, false));
    }

    [Fact]
    public async Task An_administrator_demoted_just_before_the_save_cannot_turn_it_on()
    {
        using var host = new TestHost();
        HttpResponseMessage? demotion = null;
        HttpClient? demoter = null;
        Guid acting = default;
        var armed = false;
        host.Interceptors.Add(new SaveHook(db => armed && db.ChangeTracker.Entries<AssistantKey>().Any(e => e.State == EntityState.Modified),
            async () => demotion = await demoter!.PatchAsJsonAsync($"/api/users/{acting}", new { isAdmin = false })));
        (_, demoter) = await AdminAsync(host, "stays");
        HttpClient client;
        (acting, client) = await AdminAsync(host, "goes");
        var keyId = await OnWithPayeesAsync(demoter, mayChange: false);

        armed = true;
        var answer = await ChangesAsync(client, keyId, true, Password);
        Assert.Equal(HttpStatusCode.OK, demotion!.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, answer.StatusCode);
        Assert.Equal("Administrators changed", (string?)JsonNode.Parse(await answer.Content.ReadAsStringAsync())!["title"]);
        Assert.False((await RowAsync(host))!.MayChange);
    }

    [Fact]
    public async Task Each_change_is_logged_with_ids_and_the_word_on_or_off()
    {
        using var app = new LoggedApp();
        _ = app.Client();
        var id = await Budgets.BudgetKit.AddUserAsync(app.Services, "log.changes", isAdmin: true, password: Password);
        var admin = TestHost.As(app.Client(), id);
        var keyId = await OnWithPayeesAsync(admin, mayChange: false);
        await OkAsync(ChangesAsync(admin, keyId, true, Password));
        await OkAsync(ChangesAsync(admin, keyId, false));
        Assert.Equal(["on", "off"], app.Logs.Where("Assistant changes allowed").Select(r => (string)r["Changes"]!));
    }

    [Fact]
    public async Task Turning_it_on_loses_to_payees_turned_off_just_before_its_save()
    {
        using var host = new TestHost();
        HttpClient? other = null;
        Guid keyId = default;
        var armed = false;
        host.Interceptors.Add(new SaveHook(db => armed && db.ChangeTracker.Entries<AssistantKey>().Any(e => e.State == EntityState.Modified),
            async () => await OkAsync(PayeesAsync(other!, keyId, false))));
        (_, other) = await AdminAsync(host, "other");
        var (_, admin) = await AdminAsync(host);
        keyId = await OnWithPayeesAsync(admin, mayChange: false);

        armed = true;
        await AssertChangedAsync(await ChangesAsync(admin, keyId, true, Password));
        var row = (await RowAsync(host))!;
        Assert.Equal((keyId, false, false), (row.KeyId, row.IncludePayees, row.MayChange));
    }

    /// <summary>
    /// The roster check comes before the read of the acting administrator (AdminRosterGuard): a demotion that lands just before
    /// the roster is read must still refuse. Were the two swapped, the acting read would see an administrator, the roster read
    /// would take the demotion's revision, and the save would land.
    /// </summary>
    [Theory]
    [InlineData("changes")]
    [InlineData("payees")]
    public async Task A_demotion_just_before_the_roster_is_read_still_refuses_turning_it_on(string what)
    {
        using var host = new TestHost();
        HttpResponseMessage? demotion = null;
        HttpClient? demoter = null;
        Guid acting = default;
        var before = new BeforeRosterRead(async () => demotion = await demoter!.PatchAsJsonAsync($"/api/users/{acting}", new { isAdmin = false }));
        host.Interceptors.Add(before);
        (_, demoter) = await AdminAsync(host, "stays");
        HttpClient client;
        (acting, client) = await AdminAsync(host, "goes");
        Guid keyId;
        if (what == "changes") keyId = await OnWithPayeesAsync(demoter, mayChange: false);
        else (_, keyId) = await TurnOnAsync(demoter, payees: false);

        before.Armed = true;
        var answer = what == "changes" ? await ChangesAsync(client, keyId, true, Password) : await PayeesAsync(client, keyId, true, Password);
        Assert.Equal(HttpStatusCode.OK, demotion!.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, answer.StatusCode);
        Assert.Equal("Administrators changed", (string?)JsonNode.Parse(await answer.Content.ReadAsStringAsync())!["title"]);
        var row = (await RowAsync(host))!;
        Assert.Equal((false, false), (row.MayChange, what == "payees" && row.IncludePayees));
    }

    /// <summary>
    /// Runs the action once, once armed, just before the next query that reads the administrators' roster. The roster's row id is a
    /// constant in the SQL, so <c>BeforeCommandNaming</c>, which matches a parameter, cannot find it.
    /// </summary>
    private sealed class BeforeRosterRead(Func<Task> action) : DbCommandInterceptor
    {
        private int _done;

        public bool Armed { get; set; }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (Armed && command.CommandText.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase)
                && command.CommandText.Contains("\"AdminRoster\"", StringComparison.Ordinal) && Interlocked.Exchange(ref _done, 1) == 0)
                await action();
            return result;
        }
    }
}
