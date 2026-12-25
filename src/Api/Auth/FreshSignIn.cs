using Budgeting.Api.Logging;

namespace Budgeting.Api.Auth;

/// <summary>
/// What a change asks of someone with two-step sign-in on (docs/SPEC.md 4.45). <see cref="Fresh"/>: the code.
/// <see cref="Both"/>: the password and the code, for exactly three changes: one's own password, turning
/// two-step sign-in off, and new backup codes. For anyone else the two are the same.
/// </summary>
public enum FreshStrength { Fresh, Both }

/// <summary>
/// Proof of a fresh sign-in, required for changes to who the app trusts, so a stolen session cookie alone is not
/// enough. A user with a usable password (one, while password sign-in is on) re-enters it in the same request;
/// it goes through the sign-in throttle (an attempt is reserved before the hash, and a wrong password keeps it, so wrong
/// proofs use up the same attempts as wrong sign-ins) and the hashing gate, so it cannot be used to guess. A wrong proof and
/// a throttled one are each logged with the person's id and the address only. With two-step sign-in on they send a code
/// instead, in the <see cref="CodeHeader"/> header, which only this class reads: a password alone then proves nothing. Anyone
/// else needs a single-sign-on re-authentication in the last five minutes, recorded in the session by the server.
/// Always asked before the request opens a transaction: a code is spent on a connection of its own.
/// </summary>
public sealed class FreshSignIn(PasswordHasher hasher, PasswordHashingGate gate, LoginThrottle throttle, SecondFactorService factors, TimeProvider time)
{
    /// <summary>Returned in the 403 problem body as <c>freshSignIn</c>, so the client knows what to ask for.</summary>
    public const string NeedsPassword = "password";
    public const string NeedsSingleSignOn = "oidc";
    public const string NeedsCode = "code";
    public const string NeedsPasswordAndCode = "password_and_code";

    /// <summary>The request header that carries the code, from the app or a backup one.</summary>
    public const string CodeHeader = "X-Sign-In-Code";

    /// <summary>Returns null when the proof is good, otherwise the response to send.</summary>
    public async Task<IResult?> RequireAsync(HttpContext http, User user, SignInSnapshot settings, FreshStrength strength, string? currentPassword, CancellationToken ct)
    {
        if (settings.PasswordEnabled.Value && user.PasswordHash is not null)
        {
            var address = ClientAddress.Of(http);
            if (!await factors.IsOnAsync(user.Id, ct)) return await JudgePasswordAsync(http, user, address, currentPassword, NeedsPassword, ct);

            var code = http.Request.Headers[CodeHeader].ToString();
            if (strength == FreshStrength.Fresh)
            {
                if (string.IsNullOrWhiteSpace(code)) return Refused(NeedsCode, "Enter the code from your authenticator app to make this change.");
                // By address alone: a wrong code here uses up none of the tries for this person's password.
                if (!throttle.TryBeginAddressAttempt(address)) return Throttled(http, user, address);
                return await JudgeCodeAsync(user, address, code, NeedsCode, ct);
            }

            if (string.IsNullOrWhiteSpace(code) || string.IsNullOrEmpty(currentPassword))
                return Refused(NeedsPasswordAndCode, "Enter your current password and the code from your authenticator app to make this change.");
            // The password first, so a wrong one spends no code.
            return await JudgePasswordAsync(http, user, address, currentPassword, NeedsPasswordAndCode, ct)
                ?? await JudgeCodeAsync(user, address, code, NeedsPasswordAndCode, ct);
        }

        var reauthAt = AuthPrincipal.ReauthAt(http.User);
        var age = time.GetUtcNow() - reauthAt;
        if (reauthAt is null || age > OidcReauthService.MaxAge || age < -TimeSpan.FromMinutes(1))
            return Refused(NeedsSingleSignOn, "Sign in again with single sign-on to make this change.");
        return null;
    }

    private async Task<IResult?> JudgePasswordAsync(HttpContext http, User user, string address, string? currentPassword, string needs, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(currentPassword)) return Refused(needs, "Enter your current password to make this change.");
        if (!throttle.TryBeginAttempt(user.NormalisedUsername, address)) return Throttled(http, user, address);

        var hash = user.PasswordHash!;
        var (ran, matches) = await gate.TryRunAsync(() => currentPassword.Length <= UsernameRules.MaxPasswordLength && hasher.Verify(currentPassword, hash), ct);
        if (!ran)
        {
            throttle.CancelAttempt(user.NormalisedUsername, address);
            return AuthEndpoints.Busy();
        }
        if (!matches)
        {
            AppEvents.FreshSignInRefused(AppEvents.Logger(http, AppEvents.SignInCategory), user.Id, address);
            return Refused(needs, "That is not your current password.");
        }
        throttle.RecordSuccess(user.NormalisedUsername, address);
        return null;
    }

    /// <summary>Spends the code. It stays spent whatever the request then does.</summary>
    private async Task<IResult?> JudgeCodeAsync(User user, string address, string code, string needs, CancellationToken ct) =>
        await factors.SpendAsync(user.Id, code, CodePurpose.FreshSignIn, address, ct) switch
        {
            CodeOutcome.Right => null,
            CodeOutcome.TooMany => SecondFactorProblem.Tries(freshSignIn: needs),
            CodeOutcome.Unreadable => Refused(needs, SecondFactorProblem.UnreadableWords, SecondFactorProblem.UnreadableCode),
            _ => Refused(needs, SecondFactorProblem.WrongWords, SecondFactorProblem.WrongCode),
        };

    private static IResult Throttled(HttpContext http, User user, string address)
    {
        AppEvents.FreshSignInThrottled(AppEvents.Logger(http, AppEvents.SignInCategory), user.Id, address);
        return AuthEndpoints.Problem(StatusCodes.Status429TooManyRequests, "Too many attempts", "Too many sign-in attempts. Wait a few minutes and try again.");
    }

    private static IResult Refused(string needs, string detail, string? code = null)
    {
        var extensions = new Dictionary<string, object?> { ["freshSignIn"] = needs };
        if (code is not null) extensions["code"] = code;
        return Results.Problem(detail: detail, statusCode: StatusCodes.Status403Forbidden, title: "Confirm it is you", extensions: extensions);
    }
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
