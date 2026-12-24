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
    private const string Password = "roster-likes-limes-1";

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

    /// <summary>
    /// "check": the other request runs between the first one's last-administrator check and its save; only the roster
    /// catches that. "before-target-read": it runs after the hold and before the target is read; the ordinary
    /// last-administrator check then sees it, so these pass with or without the roster. The order of the hold is pinned
    /// by <see cref="The_hold_comes_before_the_reads_its_decision_rests_on"/>.
    /// </summary>
    public static TheoryData<string, string, string> Pairings => new()
    {
        { "demote", "demote", "check" }, { "demote", "demote", "before-target-read" },
        { "disable", "disable", "check" }, { "disable", "disable", "before-target-read" },
        { "demote", "disable", "check" }, { "demote", "disable", "before-target-read" },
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
        else host.Interceptors.Add(new BeforeCommandNaming(b, race)); // before the target is loaded and checked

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
    public async Task The_hold_comes_before_the_reads_its_decision_rests_on()
    {
        await using var host = new TestHost();
        var a = await AddUserAsync(host, "admin.a", admin: true);
        var b = await AddUserAsync(host, "admin.b", admin: true);
        HttpResponseMessage? other = null;
        // The other request runs straight after the first one's last-administrator query, before its next command.
        var hook = new AfterLastAdminQuery(async () => other = await PatchAsync(host, b, a, new { isAdmin = false }));
        host.Interceptors.Add(hook);

        var response = await PatchAsync(host, a, b, new { isAdmin = false });

        Assert.True(hook.Ran);
        Assert.Equal(HttpStatusCode.OK, other!.StatusCode);
        await AssertAdministratorsChangedAsync(response);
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

/// <summary>
/// A grant (anything that adds a way in) made by an administrator whose own demotion lands at the same time never saves:
/// the grant re-reads the acting user after reading the roster's revision, and saves holding the roster at that revision
/// without raising it (docs/SPEC.md 4.1d). Interleaved by hand.
/// </summary>
public class AdminGrantRaceTests
{
    private const string Password = "roster-likes-limes-1";

    private static async Task<Guid> AddUserAsync(TestHost host, string name, bool admin)
    {
        var hash = host.Services.GetRequiredService<PasswordHasher>().Hash(Password);
        Guid id = default;
        await host.WithDbAsync(async db =>
        {
            var user = new User { DisplayName = name, IsAdmin = admin, PasswordHash = hash };
            user.SetUsername(name);
            db.Add(user);
            await db.SaveChangesAsync();
            id = user.Id;
        });
        return id;
    }

    private static async Task<bool> IsAdminAsync(TestHost host, Guid id)
    {
        var admin = false;
        await host.WithDbAsync(async db => admin = await db.Set<User>().Where(u => u.Id == id).Select(u => u.IsAdmin).SingleAsync());
        return admin;
    }

    private static async Task<bool> UserExistsAsync(TestHost host, string name)
    {
        var exists = false;
        await host.WithDbAsync(async db => exists = await db.Set<User>().AnyAsync(u => u.NormalisedUsername == UsernameRules.Normalise(name)));
        return exists;
    }

    public static TheoryData<string, string> Moments => new()
    {
        // The demotion lands just before the grant reads the roster (only the re-read of the acting user sees it), just
        // after it (before the grant's next command), or just before the grant's save, after its last read, so only the
        // save's condition on the roster can refuse it.
        { "before-roster-read", "patch" }, { "after-roster-read", "patch" }, { "before-save", "patch" },
        { "before-roster-read", "create" }, { "after-roster-read", "create" }, { "before-save", "create" },
    };

    /// <summary>The grant's own save: someone made an administrator, or a user added.</summary>
    private static bool Grants(DbContext db) =>
        db.ChangeTracker.Entries<User>().Any(e => e.State == EntityState.Added
            || (e.State == EntityState.Modified && e.Property(u => u.IsAdmin).IsModified && e.Entity.IsAdmin));

    [Theory]
    [MemberData(nameof(Moments))]
    public async Task A_grant_by_an_administrator_demoted_at_the_same_time_is_refused_and_saves_nothing(string moment, string grant)
    {
        await using var host = new TestHost();
        var a = await AddUserAsync(host, "grant.a", admin: true);
        var b = await AddUserAsync(host, "grant.b", admin: true);
        var t = await AddUserAsync(host, "grant.t", admin: false);
        HttpResponseMessage? demote = null;
        Func<Task> demoteA = async () => demote = await TestHost.As(host.CreateClient(), b).PatchAsJsonAsync($"/api/users/{a}", new { isAdmin = false });
        var aroundRead = moment == "before-save" ? null : new AroundRosterRead(moment == "before-roster-read", demoteA);
        var beforeSave = moment == "before-save" ? new SaveHook(Grants, demoteA) : null;
        host.Interceptors.Add((IInterceptor?)aroundRead ?? beforeSave!);

        var acting = TestHost.As(host.CreateClient(), a);
        var response = grant == "patch"
            ? await acting.PatchAsJsonAsync($"/api/users/{t}", new { isAdmin = true, currentPassword = Password })
            : await acting.PostAsJsonAsync("/api/users", new { username = "grant.new", displayName = "New", password = "new-person-likes-limes", isAdmin = true, currentPassword = Password });

        Assert.True(aroundRead?.Ran ?? beforeSave!.Ran);
        Assert.Equal(HttpStatusCode.OK, demote!.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        Assert.Equal("Administrators changed", (string?)body["title"]);
        Assert.False(await IsAdminAsync(host, t));
        Assert.False(await UserExistsAsync(host, "grant.new"));
    }

    [Fact]
    public async Task Two_grants_at_the_same_time_both_save()
    {
        await using var host = new TestHost();
        var a = await AddUserAsync(host, "grant.a", admin: true);
        var b = await AddUserAsync(host, "grant.b", admin: true);
        var t = await AddUserAsync(host, "grant.t", admin: false);
        var u = await AddUserAsync(host, "grant.u", admin: false);
        HttpResponseMessage? other = null;
        var hook = new AroundRosterRead(before: false,
            async () => other = await TestHost.As(host.CreateClient(), b).PatchAsJsonAsync($"/api/users/{u}", new { isAdmin = true, currentPassword = Password }));
        host.Interceptors.Add(hook);

        var response = await TestHost.As(host.CreateClient(), a).PatchAsJsonAsync($"/api/users/{t}", new { isAdmin = true, currentPassword = Password });

        Assert.True(hook.Ran);
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (response.StatusCode, other!.StatusCode));
        Assert.True(await IsAdminAsync(host, t));
        Assert.True(await IsAdminAsync(host, u));
    }
}

/// <summary>
/// Runs <c>action</c> once around the first query that reads the administrator roster: just before it, or (with
/// <c>before</c> false) just before the next command after it.
/// </summary>
internal sealed class AroundRosterRead(bool before, Func<Task> action) : DbCommandInterceptor
{
    private int _seen;
    private int _done;

    public bool Ran => _done == 1;

    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
        InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        if (_done == 1) return result;
        var readsRoster = command.CommandText.Contains("\"AdminRoster\"", StringComparison.Ordinal) && command.CommandText.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase);
        if (_seen == 0 && readsRoster)
        {
            _seen = 1;
            if (before && Interlocked.Exchange(ref _done, 1) == 0) await action();
        }
        else if (_seen == 1 && !before && Interlocked.Exchange(ref _done, 1) == 0)
        {
            await action();
        }
        return result;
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

/// <summary>
/// Runs <c>action</c> once, just before the next command after the first last-administrator query ("another enabled
/// administrator exists", the query with <c>Id &lt;&gt; target</c>): between that read and whatever the request does next.
/// </summary>
internal sealed class AfterLastAdminQuery(Func<Task> action) : DbCommandInterceptor
{
    private int _seen;
    private int _done;

    public bool Ran => _done == 1;

    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
        InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        if (_seen == 0)
        {
            if (command.CommandText.Contains("\"IsAdmin\"", StringComparison.Ordinal) && command.CommandText.Contains("<>", StringComparison.Ordinal))
                _seen = 1;
        }
        else if (Interlocked.Exchange(ref _done, 1) == 0) await action();
        return result;
    }
}