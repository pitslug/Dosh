namespace Budgeting.Api.Auth;

/// <summary>
/// The limit on the issuer test call (<c>POST /auth/settings/test</c>, docs/SPEC.md 4.1d): one counter for the whole
/// instance, <see cref="MaxCalls"/> calls in a fixed <see cref="Window"/>. Its own singleton, sharing nothing with
/// <see cref="LoginThrottle"/> or <see cref="InviteThrottle"/>. A call is reserved before any outbound request and never
/// given back, whatever the result.
/// </summary>
public sealed class ProbeThrottle(TimeProvider time)
{
    public const int MaxCalls = 10;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

    private readonly object _lock = new();
    private DateTimeOffset _windowStart = DateTimeOffset.MinValue;
    private int _calls;

    /// <summary>Reserves one call. False, reserving nothing, when the window's calls are used up.</summary>
    public bool TryReserve()
    {
        lock (_lock)
        {
            var now = time.GetUtcNow();
            if (now - _windowStart >= Window)
            {
                _windowStart = now;
                _calls = 0;
            }
            if (_calls >= MaxCalls) return false;
            _calls++;
            return true;
        }
    }
}
