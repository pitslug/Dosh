namespace Budgeting.Api.Auth;

/// <summary>
/// The rate limit for the three anonymous invite endpoints (docs/SPEC.md 4.1b). A second, private instance of the
/// <see cref="LoginThrottle"/> logic, registered as its own service, so it shares no counter with password sign-in or
/// fresh sign-in: invite traffic can never lock anyone out of signing in. Keyed on the client address only; the
/// username slot of the inner throttle is one fixed value, so no key here can ever collide with a username.
/// An attempt is reserved before any work; an invalid token keeps it. A valid token gives it back on a lookup; an accept
/// gives it back once the account is made or when the password is refused before any hashing, and a single sign-on start only once the round trip starts.
/// </summary>
public sealed class InviteThrottle(TimeProvider time)
{
    /// <summary>Invalid tokens allowed from one address in one window.</summary>
    public const int MaxInvalidPerAddress = LoginThrottle.MaxFailuresPerUsernameAndAddress;

    private const string Key = "";

    private readonly LoginThrottle _inner = new(time);

    /// <summary>Reserves one attempt for this address. False, reserving nothing, when the limit is reached.</summary>
    public bool TryBeginAttempt(string address) => _inner.TryBeginAttempt(Key, address);

    /// <summary>The token was valid (or the attempt was never judged): give the reservation back.</summary>
    public void Release(string address) => _inner.CancelAttempt(Key, address);
}
