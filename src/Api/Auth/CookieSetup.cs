using Budgeting.Api.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;

namespace Budgeting.Api.Auth;

/// <summary>The session cookie (docs/SPEC.md 4.1): HttpOnly, SameSite=Lax, Secure on HTTPS, 30 days sliding.</summary>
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
    }

    private static Task StatusOrRedirect(RedirectContext<CookieAuthenticationOptions> context, int status)
    {
        if (context.Request.Path.StartsWithSegments("/api")) context.Response.StatusCode = status;
        else context.Response.Redirect(context.RedirectUri);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Runs on every request that carries a session. The user row is re-read so that a disabled user, or a session
    /// issued before the user's session stamp last changed (password set or reset, user disabled), is turned away at
    /// once, and a change of admin rights takes effect on the next request.
    /// </summary>
    private static async Task ValidateSessionAsync(CookieValidatePrincipalContext context)
    {
        var userId = context.Principal is null ? null : AuthPrincipal.UserId(context.Principal);
        var stamp = context.Principal?.FindFirst(AuthPrincipal.SessionStampClaim)?.Value;
        var db = context.HttpContext.RequestServices.GetRequiredService<AppDbContext>();
        var user = userId is null ? null : await db.Set<User>().AsNoTracking().SingleOrDefaultAsync(u => u.Id == userId.Value);

        if (user is null || user.IsDisabled || !string.Equals(stamp, user.SessionStamp, StringComparison.Ordinal))
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(AuthNames.CookieScheme);
            return;
        }

        // Keep the server-set re-authentication time: it lives only in this encrypted session.
        context.ReplacePrincipal(AuthPrincipal.Create(user, AuthPrincipal.ReauthAt(context.Principal!)));
    }
}
