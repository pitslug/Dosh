using System.Security.Claims;
using Budgeting.Api.Auth;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Options;

namespace Budgeting.Api.Tests.Auth;

/// <summary>Arrangements for server-side session tests (docs/SPEC.md 4.1d). All values are synthetic.</summary>
internal static class SessionKit
{
    /// <summary>The <c>app_session=...</c> pair a response set, ignoring a clearing one.</summary>
    public static string? CookieFrom(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var values)
            ? values.Where(c => c.StartsWith(CookieSetup.CookieName + "=", StringComparison.Ordinal) && !c.Contains("expires=Thu, 01 Jan 1970", StringComparison.OrdinalIgnoreCase))
                .Select(c => c.Split(';')[0]).LastOrDefault(c => c.Length > CookieSetup.CookieName.Length + 1)
            : null;

    /// <summary>True when the response clears the session cookie.</summary>
    public static bool ClearsCookie(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var values)
        && values.Any(c => c.StartsWith(CookieSetup.CookieName + "=;", StringComparison.Ordinal));

    private static ISecureDataFormat<AuthenticationTicket> Format(AuthApp app) =>
        app.Service<IOptionsMonitor<CookieAuthenticationOptions>>().Get(AuthNames.CookieScheme).TicketDataFormat;

    /// <summary>The principal inside a session cookie, read with the app's own keys.</summary>
    public static ClaimsPrincipal PrincipalOf(AuthApp app, string cookie) =>
        Format(app).Unprotect(cookie[(CookieSetup.CookieName.Length + 1)..])!.Principal;

    public static Guid? SessionIdOf(AuthApp app, string cookie) =>
        Guid.TryParse(PrincipalOf(app, cookie).FindFirstValue(AuthPrincipal.SessionIdClaim), out var id) ? id : null;

    /// <summary>A cookie the app would accept as its own, carrying exactly this principal.</summary>
    public static string Forge(AuthApp app, ClaimsPrincipal principal) =>
        CookieSetup.CookieName + "=" + Format(app).Protect(new AuthenticationTicket(principal, new AuthenticationProperties { IsPersistent = true }, AuthNames.CookieScheme));

    public static Task<HttpResponseMessage> Login(AuthApp app, string username, string password) =>
        AuthTestKit.Login(InviteKit.Bare(app), username, password);

    /// <summary>Signs in on a client that keeps nothing and returns the cookie, as a second device (or a thief) would hold it.</summary>
    public static async Task<string> CookieAsync(AuthApp app, string username, string password)
    {
        var response = await Login(app, username, password);
        Assert.Equal(System.Net.HttpStatusCode.NoContent, response.StatusCode);
        return CookieFrom(response)!;
    }

    public static Task<HttpResponseMessage> Get(AuthApp app, string cookie, string path = "/api/auth/me") =>
        InviteKit.SendWithCookie(app, cookie, HttpMethod.Get, path);

    public static Task<HttpResponseMessage> Post(AuthApp app, string cookie, string path, object? body = null) =>
        InviteKit.SendWithCookie(app, cookie, HttpMethod.Post, path, body);

    public static Task<HttpResponseMessage> Patch(AuthApp app, string cookie, string path, object body) =>
        InviteKit.SendWithCookie(app, cookie, HttpMethod.Patch, path, body);

    public static Task<Guid> UserIdAsync(AuthApp app, string username) =>
        app.Db(db => db.Set<User>().Where(u => u.NormalisedUsername == UsernameRules.Normalise(username)).Select(u => u.Id).SingleAsync());

    public static Task<List<Session>> SessionsOfAsync(AuthApp app, Guid userId) =>
        app.Db(db => db.Set<Session>().AsNoTracking().Where(s => s.UserId == userId).ToListAsync());

    public static Task<List<Guid>> SessionIdsOfAsync(AuthApp app, Guid userId) =>
        app.Db(db => db.Set<Session>().Where(s => s.UserId == userId).Select(s => s.Id).ToListAsync());

    /// <summary>Adds session rows directly, as earlier sign-ins would have left them. Returns their ids in the order given.</summary>
    public static async Task<List<Guid>> AddSessionsAsync(AuthApp app, Guid userId, IEnumerable<DateTimeOffset> createdAt)
    {
        var rows = createdAt.Select(at => new Session { UserId = userId, CreatedAt = at }).ToList();
        await app.Db(async db =>
        {
            db.AddRange(rows);
            await db.SaveChangesAsync();
        });
        return rows.Select(r => r.Id).ToList();
    }

    /// <summary>Cookies of <paramref name="count"/> sessions of the first administrator's, signed in without a sign-in this server saw.</summary>
    public static async Task<List<string>> SignedInBeforeStartAsync(AuthApp app, int count)
    {
        var admin = await app.Db(db => db.Set<User>().AsNoTracking().SingleAsync());
        var ids = await AddSessionsAsync(app, admin.Id, Enumerable.Repeat(DateTimeOffset.UtcNow, count));
        return ids.Select(id => Forge(app, AuthPrincipal.Create(admin, id, null))).ToList();
    }

    public static Task<Guid> AddUserAsync(AuthApp app, string username, string? oidcSubject = null) =>
        app.Db(async db =>
        {
            var user = new User { DisplayName = username, OidcIssuer = oidcSubject is null ? null : StubProvider.Issuer, OidcSubject = oidcSubject };
            user.SetUsername(username);
            db.Add(user);
            await db.SaveChangesAsync();
            return user.Id;
        });
}

/// <summary>
/// Runs <c>action</c> once, at the first save (on any context the app makes) that <c>when</c> picks, before that save
/// writes anything (or after it, with <c>afterSave</c>). Interleaves a second request by hand, with no timing.
/// </summary>
internal sealed class SaveHook(Func<DbContext, bool> when, Func<Task> action, bool afterSave = false) : SaveChangesInterceptor
{
    private int _done;
    private DbContext? _picked;

    public bool Ran => _done == 1;

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        if (_done == 0 && _picked is null && eventData.Context is { } db && when(db))
        {
            if (afterSave) _picked = db; // the entries are accepted by the time the save has finished, so pick it now
            else if (Interlocked.Exchange(ref _done, 1) == 0) await action();
        }
        return result;
    }

    public override async ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        if (afterSave && _picked is not null && ReferenceEquals(eventData.Context, _picked) && Interlocked.Exchange(ref _done, 1) == 0) await action();
        return result;
    }

    /// <summary>A save that deletes session rows.</summary>
    public static bool DeletesSessions(DbContext db) => db.ChangeTracker.Entries<Session>().Any(e => e.State == EntityState.Deleted);

    /// <summary>A save that changes a user row (a stamp, a password, the sign-in time).</summary>
    public static bool ChangesAUser(DbContext db) => db.ChangeTracker.Entries<User>().Any(e => e.State == EntityState.Modified);

    /// <summary>A save that starts a session.</summary>
    public static bool AddsASession(DbContext db) => db.ChangeTracker.Entries<Session>().Any(e => e.State == EntityState.Added);
}

/// <summary>Every save that deletes session rows fails as if each row had been removed by someone else, without naming one.</summary>
internal sealed class EndlessSessionConflict : SaveChangesInterceptor
{
    public int Attempts;

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        if (eventData.Context is { } db && SaveHook.DeletesSessions(db))
        {
            Interlocked.Increment(ref Attempts);
            throw new DbUpdateConcurrencyException("Synthetic conflict.", Array.Empty<Microsoft.EntityFrameworkCore.Update.IUpdateEntry>());
        }
        return ValueTask.FromResult(result);
    }
}
