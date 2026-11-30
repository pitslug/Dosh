using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Budgeting.Api.Auth;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace Budgeting.Api.Tests.Auth;

/// <summary>
/// The last enabled administrator cannot be raced away (docs/SPEC.md 4.1d): changes that could take an administrator away
/// hold the roster row first, so of two that overlap one is refused 409. Each race is interleaved by hand.
/// </summary>
public class AdminRosterTests
{
    private const string Password = "roster-password-1";

    private static async Task<Guid> AddUserAsync(TestHost host, string name, bool admin, bool disabled = false)
    {
        var hash = host.Services.GetRequiredService<PasswordHasher>().Hash(Password);
        Guid id = default;
        await host.WithDbAsync(async db =>
        {
            var user = new User { DisplayName = name, IsAdmin = admin, IsDisabled = disabled, PasswordHash = hash };
            user.SetUsername(name);
            db.Add(user);
            await db.SaveChangesAsync();
            id = user.Id;
        });
        return id;
    }

    private static Task<HttpResponseMessage> PatchAsync(TestHost host, Guid acting, Guid target, object body) =>
        TestHost.As(host.CreateClient(), acting).PatchAsJsonAsync($"/api/users/{target}", body);

    private static async Task<int> EnabledAdminsAsync(TestHost host)
    {
        var count = 0;
        await host.WithDbAsync(async db => count = await db.Set<User>().CountAsync(u => u.IsAdmin && !u.IsDisabled));
        return count;
    }

    private static async Task AssertAdministratorsChangedAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        Assert.Equal("Administrators changed", (string?)body["title"]);
        Assert.Equal("The administrators changed while you were doing that. Nothing was saved; try again.", (string?)body["detail"]);
    }

    /// <summary>A save that changes someone's admin rights or whether they are disabled: the take-away's own save.</summary>
    private static bool TakesAway(DbContext db) =>
        db.ChangeTracker.Entries<User>().Any(e => e.State == EntityState.Modified
            && (e.Property(u => u.IsAdmin).IsModified || e.Property(u => u.IsDisabled).IsModified));

    public static TheoryData<string, string, string> Pairings => new()
    {
        { "demote", "demote", "check" }, { "demote", "demote", "hold" },
        { "disable", "disable", "check" }, { "disable", "disable", "hold" },
        { "demote", "disable", "check" }, { "demote", "disable", "hold" },
    };

    private static object Body(string change) => change == "demote" ? new { isAdmin = false } : new { isDisabled = true };

    [Theory]
    [MemberData(nameof(Pairings))]
    public async Task Two_administrators_taking_each_other_away_at_once_leave_one_administrator_and_one_409(string first, string second, string between)
    {
        await using var host = new TestHost();
        var a = await AddUserAsync(host, "admin.a", admin: true);
        var b = await AddUserAsync(host, "admin.b", admin: true);
        HttpResponseMessage? other = null;
        Func<Task> race = async () => other = await PatchAsync(host, b, a, Body(second));
        if (between == "check") host.Interceptors.Add(new SaveHook(TakesAway, race));
        else host.Interceptors.Add(new BeforeCommandNaming(b, race)); // after the hold, before the target is loaded and checked

        var response = await PatchAsync(host, a, b, Body(first));

        Assert.NotNull(other);
        Assert.Equal(1, await EnabledAdminsAsync(host));
        var outcomes = new[] { response, other! };
        Assert.Single(outcomes, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Single(outcomes, r => r.StatusCode == HttpStatusCode.Conflict);
        if (between == "check") await AssertAdministratorsChangedAsync(response);
    }

    [Fact]
    public async Task A_take_away_held_before_a_member_is_made_administrator_and_the_last_one_is_demoted_is_refused()
    {
        await using var host = new TestHost();
        var a = await AddUserAsync(host, "admin.a", admin: true);
        var t = await AddUserAsync(host, "member.t", admin: false);
        HttpResponseMessage? grant = null, demote = null;
        var hook = new SaveHook(TakesAway, async () =>
        {
            grant = await PatchAsync(host, a, t, new { isAdmin = true, currentPassword = Password });
            demote = await PatchAsync(host, t, a, new { isAdmin = false });
        });
        host.Interceptors.Add(hook);

        var disable = await PatchAsync(host, a, t, new { isDisabled = true });

        Assert.True(hook.Ran);
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (grant!.StatusCode, demote!.StatusCode));
        await AssertAdministratorsChangedAsync(disable);
        Assert.Equal(1, await EnabledAdminsAsync(host));
    }

    [Fact]
    public async Task A_demotion_of_a_disabled_administrator_held_before_they_are_re_enabled_and_the_other_is_demoted_is_refused()
    {
        await using var host = new TestHost();
        var a = await AddUserAsync(host, "admin.a", admin: true);
        var b = await AddUserAsync(host, "admin.b", admin: true, disabled: true);
        HttpResponseMessage? enable = null, demote = null;
        var hook = new SaveHook(TakesAway, async () =>
        {
            enable = await PatchAsync(host, a, b, new { isDisabled = false, currentPassword = Password });
            demote = await PatchAsync(host, b, a, new { isAdmin = false });
        });
        host.Interceptors.Add(hook);

        var demoteB = await PatchAsync(host, a, b, new { isAdmin = false });

        Assert.True(hook.Ran);
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (enable!.StatusCode, demote!.StatusCode));
        await AssertAdministratorsChangedAsync(demoteB);
        Assert.Equal(1, await EnabledAdminsAsync(host));
    }

    [Fact]
    public async Task A_missing_roster_row_refuses_the_change_and_saves_nothing()
    {
        await using var host = new TestHost();
        var a = await AddUserAsync(host, "admin.a", admin: true);
        var b = await AddUserAsync(host, "admin.b", admin: true);
        await host.WithDbAsync(async db =>
        {
            db.Remove(await db.Set<AdminRoster>().SingleAsync());
            await db.SaveChangesAsync();
        });

        var response = await PatchAsync(host, a, b, new { isAdmin = false });

        Assert.False(response.IsSuccessStatusCode);
        Assert.Equal(2, await EnabledAdminsAsync(host));
    }

    [Fact]
    public async Task A_grant_a_rename_or_a_password_does_not_hold_the_roster()
    {
        await using var host = new TestHost();
        var a = await AddUserAsync(host, "admin.a", admin: true);
        var t = await AddUserAsync(host, "member.t", admin: false);

        Assert.Equal(HttpStatusCode.OK, (await PatchAsync(host, a, t, new { displayName = "Renamed" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PatchAsync(host, a, t, new { isAdmin = true, currentPassword = Password })).StatusCode);

        var revision = -1;
        await host.WithDbAsync(async db => revision = await db.Set<AdminRoster>().Select(r => r.Revision).SingleAsync());
        Assert.Equal(0, revision);
    }
}

/// <summary>Runs <c>action</c> once, just before the first query that names <c>value</c> as a parameter.</summary>
internal sealed class BeforeCommandNaming(Guid value, Func<Task> action) : DbCommandInterceptor
{
    private int _done;

    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
        InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        if (_done == 0 && command.Parameters.Cast<DbParameter>().Any(p => string.Equals(p.Value?.ToString(), value.ToString(), StringComparison.OrdinalIgnoreCase))
            && Interlocked.Exchange(ref _done, 1) == 0)
            await action();
        return result;
    }
}
