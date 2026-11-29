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

/// <summary>Builds the signed-in principal from a user row. The session carries the user id, username, session stamp and role only.</summary>
public static class AuthPrincipal
{
    public const string SessionStampClaim = "session_stamp";

    public static ClaimsPrincipal Create(User user)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(ClaimTypes.Name, user.Username),
            new(SessionStampClaim, user.SessionStamp),
        };
        if (user.IsAdmin) claims.Add(new Claim(ClaimTypes.Role, AuthNames.AdminRole));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, AuthNames.CookieScheme));
    }

    public static Guid? UserId(ClaimsPrincipal principal) =>
        Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;
}
