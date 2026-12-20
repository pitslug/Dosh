using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;

namespace Budgeting.Api.Auth;

/// <summary>The reasons for a round trip to the provider. Carried in the protected sign-in state.</summary>
public enum OidcFlowMode
{
    /// <summary>Sign in: find (or, under the rules, create) the user for the identity.</summary>
    SignIn,

    /// <summary>Connect the signed-in user to an identity. Never looks a user up from the identity.</summary>
    Link,

    /// <summary>Prove a fresh sign-in for a sensitive change, by a user whose only way in is single sign-on.</summary>
    Reauth,

    /// <summary>Accept an invite: create a new user linked to the identity. Never looks a user up or links an existing one.</summary>
    Join,

    /// <summary>Sign in for the phone app (docs/SPEC.md 4.41): as <see cref="SignIn"/>, but the browser gets no cookie and the app gets a code.</summary>
    App,
}

/// <summary>The signed-in user and session stamp of the browser's current session.</summary>
public sealed record SessionUser(Guid UserId, string Stamp);

/// <summary>What a <c>Join</c> round trip carries in its protected state: the invite, and the username and name chosen for the new account.</summary>
public sealed record JoinRequest(Guid InviteId, string TokenHash, string Username, string DisplayName);

/// <summary>
/// What goes into, and comes back out of, the protected state of a round trip. The state is encrypted and signed
/// by the data-protection keys, so nothing in it can be read or changed by the browser.
/// </summary>
public static class OidcFlow
{
    private const string ModeKey = "app.mode";
    private const string VersionKey = "app.settings_version";
    private const string UserKey = "app.user";
    private const string StampKey = "app.stamp";
    private const string InviteKey = "app.invite";
    private const string InviteHashKey = "app.invite_hash";
    private const string UsernameKey = "app.username";
    private const string DisplayNameKey = "app.display_name";
    private const string ChallengeKey = "app.challenge";

    /// <summary>Where a <c>Join</c> round trip returns, whether it succeeds or is refused.</summary>
    public const string JoinPath = "/join";

    public static AuthenticationProperties SignInProperties(string returnUrl, int settingsVersion) =>
        Build(OidcFlowMode.SignIn, returnUrl, settingsVersion, null);

    /// <summary>An <c>App</c> round trip: <c>max_age=0</c>, with the app's challenge in the protected state. It ends at <see cref="AppAddress.SignedIn"/> only.</summary>
    public static AuthenticationProperties AppProperties(int settingsVersion, string challenge)
    {
        var properties = Build(OidcFlowMode.App, "/", settingsVersion, null);
        properties.Items[ChallengeKey] = challenge;
        return properties;
    }

    public static string? ChallengeOf(AuthenticationProperties? properties) =>
        properties?.Items.TryGetValue(ChallengeKey, out var challenge) == true && AppSignInCodes.IsChallenge(challenge) ? challenge : null;

    /// <summary>A <c>Join</c> round trip: <c>max_age=0</c>, returning to <see cref="JoinPath"/>, with the invite and chosen names in the protected state.</summary>
    public static AuthenticationProperties JoinProperties(int settingsVersion, JoinRequest join)
    {
        var properties = Build(OidcFlowMode.Join, JoinPath, settingsVersion, null);
        properties.Items[InviteKey] = join.InviteId.ToString();
        properties.Items[InviteHashKey] = join.TokenHash;
        properties.Items[UsernameKey] = join.Username;
        properties.Items[DisplayNameKey] = join.DisplayName;
        return properties;
    }

    public static JoinRequest? JoinOf(AuthenticationProperties? properties) =>
        properties is not null
        && properties.Items.TryGetValue(InviteKey, out var invite) && Guid.TryParse(invite, out var id)
        && properties.Items.TryGetValue(InviteHashKey, out var hash) && !string.IsNullOrEmpty(hash)
        && properties.Items.TryGetValue(UsernameKey, out var username) && !string.IsNullOrEmpty(username)
        && properties.Items.TryGetValue(DisplayNameKey, out var name) && !string.IsNullOrEmpty(name)
            ? new JoinRequest(id, hash, username, name)
            : null;

    /// <summary>Link and re-authentication ask the provider for a fresh sign-in (<c>max_age=0</c>) and record who started them.</summary>
    public static AuthenticationProperties ForUser(OidcFlowMode mode, string returnUrl, int settingsVersion, SessionUser startedBy) =>
        Build(mode, returnUrl, settingsVersion, startedBy);

    private static AuthenticationProperties Build(OidcFlowMode mode, string returnUrl, int settingsVersion, SessionUser? startedBy)
    {
        var properties = mode == OidcFlowMode.SignIn
            ? new OpenIdConnectChallengeProperties()
            : new OpenIdConnectChallengeProperties { MaxAge = TimeSpan.Zero };
        properties.RedirectUri = ReturnUrl.MakeSafe(returnUrl);
        properties.IsPersistent = true;
        properties.Items[ModeKey] = mode.ToString();
        properties.Items[VersionKey] = settingsVersion.ToString(CultureInfo.InvariantCulture);
        if (startedBy is not null)
        {
            properties.Items[UserKey] = startedBy.UserId.ToString();
            properties.Items[StampKey] = startedBy.Stamp;
        }
        return properties;
    }

    public static OidcFlowMode ModeOf(AuthenticationProperties? properties) =>
        properties?.Items.TryGetValue(ModeKey, out var mode) == true && Enum.TryParse<OidcFlowMode>(mode, out var parsed) ? parsed : OidcFlowMode.SignIn;

    /// <summary>True only if the state was started under the settings version now in force.</summary>
    public static bool IsCurrentVersion(AuthenticationProperties? properties, int currentVersion) =>
        properties?.Items.TryGetValue(VersionKey, out var v) == true
        && int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out var version)
        && version == currentVersion;

    public static SessionUser? StartedBy(AuthenticationProperties? properties) =>
        properties is not null
        && properties.Items.TryGetValue(UserKey, out var user) && Guid.TryParse(user, out var id)
        && properties.Items.TryGetValue(StampKey, out var stamp) && !string.IsNullOrEmpty(stamp)
            ? new SessionUser(id, stamp)
            : null;

    public static SessionUser? FromPrincipal(ClaimsPrincipal? principal) =>
        principal is not null && AuthPrincipal.UserId(principal) is { } id
        && principal.FindFirstValue(AuthPrincipal.SessionStampClaim) is { Length: > 0 } stamp
            ? new SessionUser(id, stamp)
            : null;

    /// <summary>Where to send the browser after a link or re-authentication fails: back where it came from, with a code.</summary>
    public static string ReturnWithError(string? returnUrl, string code)
    {
        var safe = ReturnUrl.MakeSafe(returnUrl);
        if (safe.IndexOf('#') is var hash and >= 0) safe = safe[..hash];
        return safe + (safe.Contains('?') ? "&" : "?") + "error=" + code;
    }
}
