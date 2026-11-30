using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace Budgeting.Api.Auth;

/// <summary>Names shared by the sign-in code and by any feature that needs an admin-only endpoint.</summary>
public static class AuthNames
{
    public const string CookieScheme = CookieAuthenticationDefaults.AuthenticationScheme;
    public const string OidcScheme = "oidc";
    public const string OidcCallbackPath = "/signin-oidc";

    /// <summary>Authorisation policy for admin-only endpoints. Checks the role claim, so it works with any scheme.</summary>
    public const string AdminPolicy = "admin";
    public const string AdminRole = "admin";
}

/// <summary>
/// Builds the signed-in principal from a user row. The session carries the user id, username, session stamp,
/// role and, after a single-sign-on re-authentication, when that happened. The session cookie is encrypted and
/// signed, so none of these can be set by the browser.
/// </summary>
public static class AuthPrincipal
{
    public const string SessionStampClaim = "session_stamp";

    /// <summary>The <see cref="Session.Id"/> of the server-side session this cookie belongs to (docs/SPEC.md 4.1d).</summary>
    public const string SessionIdClaim = "session_id";

    /// <summary>Unix seconds of the last fresh single-sign-on sign-in, from the validated ID token's <c>auth_time</c>. Set only by the server.</summary>
    public const string ReauthAtClaim = "reauth_at";

    /// <summary>
    /// The session principal. <paramref name="sessionId"/> is the server-side session (absent only under the test
    /// sign-in scheme, or for a cookie the app will refuse).
    /// </summary>
    public static ClaimsPrincipal Create(User user, Guid? sessionId = null, DateTimeOffset? reauthAt = null)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(ClaimTypes.Name, user.Username),
            new(SessionStampClaim, user.SessionStamp),
        };
        if (sessionId is { } sid) claims.Add(new Claim(SessionIdClaim, sid.ToString()));
        if (user.IsAdmin) claims.Add(new Claim(ClaimTypes.Role, AuthNames.AdminRole));
        if (reauthAt is { } at) claims.Add(new Claim(ReauthAtClaim, at.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture)));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, AuthNames.CookieScheme));
    }

    public static Guid? UserId(ClaimsPrincipal principal) =>
        Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    /// <summary>The server-side session id, or null when there is none or it is not a <see cref="Guid"/>.</summary>
    public static Guid? SessionId(ClaimsPrincipal? principal) =>
        Guid.TryParse(principal?.FindFirstValue(SessionIdClaim), out var id) ? id : null;

    public static DateTimeOffset? ReauthAt(ClaimsPrincipal principal) =>
        long.TryParse(principal.FindFirstValue(ReauthAtClaim), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var seconds)
            ? DateTimeOffset.FromUnixTimeSeconds(seconds)
            : null;
}
