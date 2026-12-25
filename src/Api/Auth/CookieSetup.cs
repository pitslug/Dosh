using Budgeting.Api.Data;
using Budgeting.Api.Scheduled;
using Budgeting.Api.WebClient;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Auth;

/// <summary>
/// The session cookie (docs/SPEC.md 4.1, 4.1d): HttpOnly, SameSite=Lax, Secure on HTTPS (not forced, a decision), 30 days
/// sliding and never more than <see cref="SessionRules.MaxAge"/> from sign-in. Each cookie names a server-side session row.
/// </summary>
public static class CookieSetup
{
    public const string CookieName = "app_session";
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(30);

    public static void Configure(CookieAuthenticationOptions options)
    {
        options.Cookie.Name = CookieName;
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        options.ExpireTimeSpan = Lifetime;
        options.SlidingExpiration = true;
        options.LoginPath = "/login";
        options.AccessDeniedPath = "/login";

        // An API call never gets redirected to a sign-in page: 401 when not signed in, 403 when not allowed.
        options.Events.OnRedirectToLogin = context => StatusOrRedirect(context, StatusCodes.Status401Unauthorized);
        options.Events.OnRedirectToAccessDenied = context => StatusOrRedirect(context, StatusCodes.Status403Forbidden);
        options.Events.OnValidatePrincipal = ValidateSessionAsync;
        options.Events.OnSignedIn = PruneAfterSignInAsync;
    }

    private static Task StatusOrRedirect(RedirectContext<CookieAuthenticationOptions> context, int status)
    {
        if (context.Request.Path.StartsWithSegments("/api")) context.Response.StatusCode = status;
        else context.Response.Redirect(context.RedirectUri);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Runs on every request that carries a session (docs/SPEC.md 4.1d). The session works only while its
    /// <see cref="Session"/> row exists and belongs to the user, the user is enabled, the ticket's stamp is the user's
    /// current one and the session started less than <see cref="SessionRules.MaxAge"/> ago. A cookie with no session id,
    /// or one that is not a <see cref="Guid"/>, is refused without a query. A change of admin rights takes effect on the
    /// next request.
    /// </summary>
    private static async Task ValidateSessionAsync(CookieValidatePrincipalContext context)
    {
        var principal = context.Principal;
        var userId = principal is null ? null : AuthPrincipal.UserId(principal);
        var sessionId = AuthPrincipal.SessionId(principal);
        var stamp = principal?.FindFirst(AuthPrincipal.SessionStampClaim)?.Value;

        User? user = null;
        if (userId is not null && sessionId is not null)
        {
            var services = context.HttpContext.RequestServices;
            var db = services.GetRequiredService<AppDbContext>();
            var found = await (from s in db.Set<Session>().AsNoTracking()
                               join u in db.Set<User>().AsNoTracking() on s.UserId equals u.Id
                               where s.Id == sessionId.Value
                               select new { s.UserId, s.CreatedAt, User = u }).SingleOrDefaultAsync();
            var now = services.GetRequiredService<TimeProvider>().GetUtcNow();
            if (found is not null && found.UserId == userId.Value && !found.User.IsDisabled
                && string.Equals(stamp, found.User.SessionStamp, StringComparison.Ordinal)
                && !SessionRules.IsExpired(found.CreatedAt, now))
            {
                user = found.User;
                // The day last used, from the row just read: no write on a day already recorded (docs/SPEC.md 4.1d).
                await LastUsed.WriteTodayAsync(services, user.Id, user.LastUsedOn, services.GetRequiredService<TimeProvider>().Today());
            }
        }

        if (user is null)
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(AuthNames.CookieScheme);
            return;
        }

        // The address may have been another program's before (docs/SPEC.md 4.34 "Pages left behind").
        context.HttpContext.RequestServices.GetRequiredService<CacheEmptied>().OnAnswer(context.HttpContext, sessionId!.Value);

        // Keep the session id and the server-set re-authentication time: they live only in this encrypted session.
        context.ReplacePrincipal(AuthPrincipal.Create(user, sessionId, AuthPrincipal.ReauthAt(principal!)));
    }

    /// <summary>After every new or re-issued session: prune old and surplus session rows (docs/SPEC.md 4.1d). Never fails the sign-in.</summary>
    private static async Task PruneAfterSignInAsync(CookieSignedInContext context)
    {
        if (AuthPrincipal.UserId(context.Principal!) is not { } userId || AuthPrincipal.SessionId(context.Principal) is not { } sessionId) return;
        await context.HttpContext.RequestServices.GetRequiredService<SessionStore>().PruneAsync(userId, sessionId);
    }
}
