namespace Budgeting.Api.Auth;

/// <summary>
/// Proof of a fresh sign-in, required for changes to who the app trusts, so a stolen session cookie alone is not
/// enough. A user with a usable password (one, while password sign-in is on) re-enters it in the same request;
/// it goes through the sign-in throttle (an attempt is reserved before the hash, and a wrong password keeps it, so wrong
/// proofs use up the same attempts as wrong sign-ins) and the hashing gate, so it cannot be used to guess. A wrong proof and
/// a throttled one are each logged with the person's id and the address only. Anyone else needs a single-sign-on
/// re-authentication in the last five minutes, recorded in the session by the server.
/// </summary>
public sealed class FreshSignIn(PasswordHasher hasher, PasswordHashingGate gate, LoginThrottle throttle, TimeProvider time)
{
    /// <summary>Returned in the 403 problem body as <c>freshSignIn</c>, so the client knows what to ask for.</summary>
    public const string NeedsPassword = "password";
    public const string NeedsSingleSignOn = "oidc";

    /// <summary>Returns null when the proof is good, otherwise the response to send.</summary>
    public async Task<IResult?> RequireAsync(HttpContext http, User user, SignInSnapshot settings, string? currentPassword, CancellationToken ct)
    {
        if (settings.PasswordEnabled.Value && user.PasswordHash is not null)
        {
            if (string.IsNullOrEmpty(currentPassword))
                return Refused(NeedsPassword, "Enter your current password to make this change.");

            var address = ClientAddress.Of(http);
            var logger = Logging.AppEvents.Logger(http, Logging.AppEvents.SignInCategory);
            if (!throttle.TryBeginAttempt(user.NormalisedUsername, address))
            {
                Logging.AppEvents.FreshSignInThrottled(logger, user.Id, address);
                return AuthEndpoints.Problem(StatusCodes.Status429TooManyRequests, "Too many attempts", "Too many sign-in attempts. Wait a few minutes and try again.");
            }

            var hash = user.PasswordHash;
            var (ran, matches) = await gate.TryRunAsync(() => currentPassword.Length <= UsernameRules.MaxPasswordLength && hasher.Verify(currentPassword, hash), ct);
            if (!ran)
            {
                throttle.CancelAttempt(user.NormalisedUsername, address);
                return AuthEndpoints.Busy();
            }
            if (!matches)
            {
                Logging.AppEvents.FreshSignInRefused(logger, user.Id, address);
                return Refused(NeedsPassword, "That is not your current password.");
            }
            throttle.RecordSuccess(user.NormalisedUsername, address);
            return null;
        }

        var reauthAt = AuthPrincipal.ReauthAt(http.User);
        var age = time.GetUtcNow() - reauthAt;
        if (reauthAt is null || age > OidcReauthService.MaxAge || age < -TimeSpan.FromMinutes(1))
            return Refused(NeedsSingleSignOn, "Sign in again with single sign-on to make this change.");
        return null;
    }

    private static IResult Refused(string needs, string detail) =>
        Results.Problem(detail: detail, statusCode: StatusCodes.Status403Forbidden, title: "Confirm it is you",
            extensions: new Dictionary<string, object?> { ["freshSignIn"] = needs });
}

/// <summary>
/// The client address as a per-address limit keys it, after trusted forwarded headers have been applied: IPv4 as it is
/// (IPv4-mapped IPv6 folded to IPv4), and IPv6 as its /64 (<c>2001:db8:1:2::/64</c>), since one host is usually given a whole
/// /64 and could otherwise step through it to dodge every limit.
/// </summary>
public static class ClientAddress
{
    public static string Of(HttpContext http)
    {
        var address = http.Connection.RemoteIpAddress;
        if (address is null) return "unknown";
        if (address.IsIPv4MappedToIPv6) return address.MapToIPv4().ToString();
        if (address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetworkV6) return address.ToString();
        var bytes = address.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return new System.Net.IPAddress(bytes).ToString() + "/64";
    }
}
